using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media.Imaging;

namespace Dot.Skydive;

internal enum TextInsertMethod
{
    None,
    UIAutomationValue,
    ClipboardPaste,
    UnicodeKeyboard
}

internal sealed record TextInsertResult(
    bool Sent,
    bool Verified,
    bool CanVerify,
    TextInsertMethod Method,
    string AppName,
    string Message,
    string? MismatchDetail = null);

internal sealed record FocusedFieldProbe(
    bool HasElement,
    bool IsPassword,
    bool IsReadOnly,
    bool CanReadText,
    bool SupportsValueSet,
    bool IsMultilineOrDocument,
    nint FocusHwnd,
    string? CurrentText);

/// <summary>
/// Reliable multi-strategy text input service (UIA ValuePattern -> clipboard paste with
/// safe STA clipboard preservation -> VK_PACKET Unicode fallback) with focused-control
/// safety validation, text readback verification, and bounded single-pass recovery.
/// </summary>
internal static class TextInputService
{
    private const int ReadbackCapChars = 4096;
    private const uint WmGetText = 0x000D;
    private const uint WmGetTextLength = 0x000E;
    private const uint WmNull = 0x0000;
    private const uint SmtoAbortIfHung = 0x0002;
    private const int GwlStyle = -16;
    private const int EsPassword = 0x0020;

    // UIA distinguishes fields in applications whose controls share a native window.
    // Retain only an opaque ID while paused, never a copy of the field contents.
    internal static string ReadFieldIdentity(nint window, AutomationElement? element = null)
    {
        const string error = "I couldn't verify the original text field. Focus it and start a new plan.";
        if (!InputDriver.IsForeground(window)) throw new InvalidOperationException(error);
        try
        {
            var field = element ?? AutomationElement.FocusedElement;
            if (field != null && field.Current.HasKeyboardFocus && !field.Current.IsPassword &&
                field.Current.ProcessId == InputDriver.WindowProcessId(window) &&
                field.GetRuntimeId() is { Length: > 0 } id && InputDriver.IsForeground(window))
                return string.Join(".", id);
        }
        catch (ElementNotAvailableException) { }
        catch (COMException) { }
        throw new InvalidOperationException(error);
    }

    internal static void VerifyFieldIdentity(nint window, string expected, AutomationElement? element = null)
    {
        if (ReadFieldIdentity(window, element) != expected)
            throw new InvalidOperationException("The focused field changed. No further text will be entered.");
    }

    internal static TextInsertResult InsertText(string text, nint targetWindow = 0, CancellationToken ct = default,
        string? expectedField = null)
    {
        if (string.IsNullOrEmpty(text))
            return new(false, false, false, TextInsertMethod.None, "", "Nothing to type.");

        ct.ThrowIfCancellationRequested();
        if (ContainsDisallowedControl(text))
            throw new InvalidOperationException("Type one line at a time without control characters.");

        nint hwnd = targetWindow != 0 ? targetWindow : InputDriver.ResolveExternalTargetOrThrow();
        InputDriver.FocusAndVerifyExternalWindow(hwnd);
        Action? checkField = expectedField == null ? null : () => VerifyFieldIdentity(hwnd, expectedField);
        checkField?.Invoke();
        string appName = ReadProcessName(hwnd);
        if (string.IsNullOrWhiteSpace(appName)) appName = "the active window";

        var beforeProbe = ProbeFocusedField(hwnd);
        if (beforeProbe.IsPassword)
            throw new InvalidOperationException("Skydive paused because a password field is focused.");
        if (beforeProbe.HasElement && beforeProbe.IsReadOnly)
            throw new InvalidOperationException($"The focused field in {appName} is read-only.");

        bool prefersClipboard = ShouldPreferClipboard(text, appName, beforeProbe);
        bool didUiaSet = false;
        TextInsertMethod primaryMethod = TextInsertMethod.UnicodeKeyboard;

        // Strategy 1: UIA ValuePattern ONLY when empty single-line field (never overwrites existing content).
        if (!prefersClipboard && beforeProbe.SupportsValueSet &&
            beforeProbe.CanReadText && (beforeProbe.CurrentText?.Length ?? 0) == 0 &&
            !IsTerminalProcess(appName) && !IsChromiumProcess(appName))
        {
            ct.ThrowIfCancellationRequested();
            if (TrySetViaUiaValue(text, hwnd, expectedField))
            {
                primaryMethod = TextInsertMethod.UIAutomationValue;
                didUiaSet = true;
            }
        }

        // Strategy 2: Clipboard-based Ctrl+V for long paragraphs, URLs, Tamil/emojis, or multi-char paste-safe fields.
        if (!didUiaSet && prefersClipboard && !IsTerminalProcess(appName))
        {
            checkField?.Invoke();
            if (TryInsertViaClipboard(hwnd, text, ct, checkField))
            {
                primaryMethod = TextInsertMethod.ClipboardPaste;
            }
            else
            {
                InputDriver.TypeUnicode(text, hwnd, ct, checkField);
                primaryMethod = TextInsertMethod.UnicodeKeyboard;
            }
        }
        else if (!didUiaSet)
        {
            // Strategy 3: Per-character / surrogate-pair synchronized VK_PACKET typing.
            InputDriver.TypeUnicode(text, hwnd, ct, checkField);
            primaryMethod = TextInsertMethod.UnicodeKeyboard;
        }

        Thread.Sleep(primaryMethod == TextInsertMethod.ClipboardPaste ? 65 : 40);
        FlushWindowThreads(hwnd);

        var afterProbe = ProbeFocusedField(hwnd);
        if (afterProbe.IsPassword)
            throw new InvalidOperationException("A password field became active. Stopped typing.");

        if (!beforeProbe.CanReadText && !afterProbe.CanReadText)
        {
            return new(
                Sent: true,
                Verified: false,
                CanVerify: false,
                Method: primaryMethod,
                AppName: appName,
                Message: $"Sent text input to {appName}, but that control does not expose readable text for verification.");
        }

        if (afterProbe.CanReadText && VerifyInsertedText(beforeProbe.CurrentText, afterProbe.CurrentText, text))
        {
            return new(
                Sent: true,
                Verified: true,
                CanVerify: true,
                Method: primaryMethod,
                AppName: appName,
                Message: $"Typed and verified in {appName}.");
        }

        // Give modern Direct2D controls (Win11 Notepad / WebView / Edge) one extra settle window before concluding mismatch.
        Thread.Sleep(60);
        FlushWindowThreads(hwnd);
        afterProbe = ProbeFocusedField(hwnd);
        if (afterProbe.CanReadText && VerifyInsertedText(beforeProbe.CurrentText, afterProbe.CurrentText, text))
        {
            return new(
                Sent: true,
                Verified: true,
                CanVerify: true,
                Method: primaryMethod,
                AppName: appName,
                Message: $"Typed and verified in {appName}.");
        }

        if (expectedField != null)
            throw new InvalidOperationException("Could not verify resumed typing. Check the text before trying again.");
        // Safe recovery once if readable text mismatched or nothing was inserted.
        var recovered = TryRecoverMismatch(hwnd, appName, text, primaryMethod, beforeProbe, afterProbe, ct);
        if (recovered != null)
            return recovered;

        string detail = DescribeMismatch(beforeProbe.CurrentText, afterProbe.CurrentText, text);
        throw new InvalidOperationException($"Text verification failed in {appName}: {detail}");
    }

    private static TextInsertResult? TryRecoverMismatch(
        nint hwnd,
        string appName,
        string text,
        TextInsertMethod initialMethod,
        FocusedFieldProbe beforeProbe,
        FocusedFieldProbe afterProbe,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string prev = NormalizeNewlines(beforeProbe.CurrentText ?? "");
        string curr = NormalizeNewlines(afterProbe.CurrentText ?? "");

        // Case 1: Nothing actually landed cleanly (curr == prev). Try an alternate insertion channel once.
        if (beforeProbe.CanReadText && afterProbe.CanReadText && string.Equals(curr, prev, StringComparison.Ordinal))
        {
            TextInsertMethod alt = TextInsertMethod.None;
            if (initialMethod != TextInsertMethod.ClipboardPaste && !IsTerminalProcess(appName) &&
                TryInsertViaClipboard(hwnd, text, ct))
            {
                alt = TextInsertMethod.ClipboardPaste;
            }
            else if (initialMethod != TextInsertMethod.UnicodeKeyboard)
            {
                InputDriver.TypeUnicode(text, hwnd, ct);
                alt = TextInsertMethod.UnicodeKeyboard;
            }
            else if (beforeProbe.SupportsValueSet && prev.Length == 0 && TrySetViaUiaValue(text))
            {
                alt = TextInsertMethod.UIAutomationValue;
            }

            if (alt != TextInsertMethod.None)
            {
                Thread.Sleep(65);
                FlushWindowThreads(hwnd);
                var recheck = ProbeFocusedField(hwnd);
                if (recheck.CanReadText && VerifyInsertedText(beforeProbe.CurrentText, recheck.CurrentText, text))
                {
                    return new(true, true, true, alt, appName, $"Typed and verified in {appName} (after fallback recovery).");
                }
            }
            return null;
        }

        // Case 2: Only safe partial prefix/mangled suffix got appended onto exact 'prev' -> undo back to 'prev' and retry via Clipboard or UIA.
        if (beforeProbe.CanReadText && afterProbe.CanReadText &&
            curr.Length > prev.Length && curr.StartsWith(prev, StringComparison.Ordinal) &&
            !IsTerminalProcess(appName))
        {
            int garbageLen = curr.Length - prev.Length;
            if (garbageLen <= Math.Max(text.Length * 2, 160))
            {
                for (int i = 0; i < garbageLen; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    InputDriver.PressKeyInWindow(hwnd, InputDriver.VkBack);
                    Thread.Sleep(3);
                }
                Thread.Sleep(45);
                FlushWindowThreads(hwnd);
                var reverted = ProbeFocusedField(hwnd);
                if (reverted.CanReadText && string.Equals(NormalizeNewlines(reverted.CurrentText ?? ""), prev, StringComparison.Ordinal))
                {
                    TextInsertMethod retryMethod = initialMethod != TextInsertMethod.ClipboardPaste && TryInsertViaClipboard(hwnd, text, ct)
                        ? TextInsertMethod.ClipboardPaste
                        : (beforeProbe.SupportsValueSet && prev.Length == 0 && TrySetViaUiaValue(text)
                            ? TextInsertMethod.UIAutomationValue
                            : TextInsertMethod.None);
                    if (retryMethod != TextInsertMethod.None)
                    {
                        Thread.Sleep(65);
                        FlushWindowThreads(hwnd);
                        var finalCheck = ProbeFocusedField(hwnd);
                        if (finalCheck.CanReadText && VerifyInsertedText(reverted.CurrentText, finalCheck.CurrentText, text))
                            return new(true, true, true, retryMethod, appName, $"Typed and verified in {appName} after recovering from mismatch.");
                    }
                }
            }
        }

        return null;
    }

    internal static bool VerifyInsertedText(string? beforeRaw, string? afterRaw, string expectedRaw)
    {
        if (afterRaw == null || string.IsNullOrEmpty(expectedRaw)) return false;
        string expected = NormalizeNewlines(expectedRaw);
        string after = NormalizeNewlines(afterRaw);
        if (expected.Length == 0) return false;

        string? before = beforeRaw != null ? NormalizeNewlines(beforeRaw) : null;
        if (string.IsNullOrEmpty(before))
            return string.Equals(after, expected, StringComparison.Ordinal) ||
                after.Contains(expected, StringComparison.Ordinal);

        // Ensure we didn't match an old copy of 'expected' that already existed before typing started.
        int beforeCount = CountOccurrences(before, expected);
        int afterCount = CountOccurrences(after, expected);
        if (afterCount > beforeCount)
            return true;

        // Long documents exceeding ReadbackCapChars might truncate only the beginning or show trailing end:
        return after.Length >= ReadbackCapChars - 16 && after.Contains(expected, StringComparison.Ordinal);
    }

    internal static string NormalizeNewlines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal static int CountOccurrences(string haystack, string needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return 0;
        int count = 0;
        int index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string DescribeMismatch(string? beforeRaw, string? afterRaw, string expectedRaw)
    {
        string expected = NormalizeNewlines(expectedRaw);
        string after = NormalizeNewlines(afterRaw ?? "");
        string before = NormalizeNewlines(beforeRaw ?? "");
        if (after == before)
            return "no new text appeared in the focused field.";
        string expPreview = expected.Length > 32 ? expected[..32] + "…" : expected;
        return $"expected “{expPreview}”, but readback differed. Please check the active field.";
    }

    internal static bool ShouldPreferClipboard(string text, string appName, FocusedFieldProbe probe)
    {
        if (IsTerminalProcess(appName)) return false;
        if (text.Length >= 24) return true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c > 127 || c is '\n' or '\r' || char.IsSurrogate(c))
                return true;
        }
        // Chrome omnibox autocomplete and URL bars accept atomic Ctrl+V cleanly when text looks URL-like.
        if (IsChromiumProcess(appName) && (text.Contains("://", StringComparison.Ordinal) || text.Contains('?')))
            return true;
        return probe.HasElement && probe.SupportsValueSet && probe.FocusHwnd == 0 && !probe.CanReadText && text.Contains('/');
    }

    private static bool ContainsDisallowedControl(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n' or '\t') continue;
            if (char.IsControl(c)) return true;
        }
        return false;
    }

    private static bool TrySetViaUiaValue(string text, nint window = 0, string? expectedField = null)
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null || focused.Current.IsPassword || !focused.Current.HasKeyboardFocus) return false;
            if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out var pat) && pat is ValuePattern vp && !vp.Current.IsReadOnly)
            {
                if (expectedField != null) VerifyFieldIdentity(window, expectedField, focused);
                vp.SetValue(text);
                return true;
            }
        }
        catch when (expectedField == null) { /* fall back to clipboard / keystrokes */ }
        return false;
    }

    private static bool TryInsertViaClipboard(nint hwnd, string text, CancellationToken ct, Action? checkField = null)
    {
        ClipboardSnapshot? saved = null;
        bool clipReplaced = false;
        try
        {
            var prep = RunSta(() =>
            {
                var snap = CaptureSafeClipboardSnapshot();
                if (!snap.CanRestoreCleanly) return (CanUse: false, Snap: snap);
                SetClipboardTextWithRetry(text);
                return (CanUse: true, Snap: snap);
            }, ct);

            if (!prep.CanUse) return false;
            saved = prep.Snap;
            clipReplaced = true;

            InputDriver.PressVerifiedCombo(hwnd, () =>
            {
                ct.ThrowIfCancellationRequested();
                InputDriver.EnsureSafeTarget(hwnd);
                checkField?.Invoke();
            }, InputDriver.VkControl, (ushort)'V');
            Thread.Sleep(75);
            FlushWindowThreads(hwnd);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch when (checkField == null)
        {
            return false;
        }
        finally
        {
            if (clipReplaced && saved != null)
            {
                try
                {
                    RunSta(() =>
                    {
                        RestoreClipboardSnapshot(saved);
                        return true;
                    }, CancellationToken.None);
                }
                catch { /* best effort restore */ }
            }
        }
    }

    private sealed record ClipboardSnapshot(
        bool CanRestoreCleanly,
        bool WasEmpty,
        string? UnicodeText,
        StringCollection? FileDrops,
        BitmapSource? Image);

    private static ClipboardSnapshot CaptureSafeClipboardSnapshot()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                    return new(true, false, Clipboard.GetText(TextDataFormat.UnicodeText), null, null);
                if (Clipboard.ContainsFileDropList())
                    return new(true, false, null, Clipboard.GetFileDropList(), null);
                if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null) img.Freeze();
                    return new(true, false, null, null, img);
                }
                var obj = Clipboard.GetDataObject();
                string[] formats = obj?.GetFormats() ?? [];
                return formats.Length == 0
                    ? new(true, true, null, null, null)
                    : new(false, false, null, null, null); // Do not overwrite unfamiliar custom/rich OLE formats.
            }
            catch (ExternalException)
            {
                Thread.Sleep(15);
            }
        }
        return new(false, false, null, null, null);
    }

    private static void SetClipboardTextWithRetry(string text)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Clipboard.SetText(text, TextDataFormat.UnicodeText);
                return;
            }
            catch (ExternalException) when (attempt < 3)
            {
                Thread.Sleep(15);
            }
        }
        Clipboard.SetText(text, TextDataFormat.UnicodeText);
    }

    private static void RestoreClipboardSnapshot(ClipboardSnapshot snap)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (snap.WasEmpty) Clipboard.Clear();
                else if (snap.UnicodeText != null) Clipboard.SetText(snap.UnicodeText, TextDataFormat.UnicodeText);
                else if (snap.FileDrops != null) Clipboard.SetFileDropList(snap.FileDrops);
                else if (snap.Image != null) Clipboard.SetImage(snap.Image);
                return;
            }
            catch (ExternalException) when (attempt < 3)
            {
                Thread.Sleep(15);
            }
        }
    }

    private static T RunSta<T>(Func<T> func, CancellationToken ct)
    {
        T result = default!;
        Exception? failure = null;
        using var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { failure = ex; }
            finally { done.Set(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!done.Wait(900, ct))
            throw new TimeoutException("Clipboard helper timed out.");
        if (failure != null) throw failure;
        return result;
    }

    internal static FocusedFieldProbe ProbeFocusedField(nint targetWindow)
    {
        bool hasElement = false;
        bool isPassword = false;
        bool isReadOnly = false;
        bool supportsValueSet = false;
        bool isMultilineOrDoc = false;
        string? text = null;
        bool canRead = false;
        nint focusHwnd = ReadFocusedWin32Hwnd(targetWindow);

        if (focusHwnd != 0 && (GetWindowLongW(focusHwnd, GwlStyle) & EsPassword) != 0)
            return new(false, true, false, false, false, false, focusHwnd, null);

        try
        {
            var el = AutomationElement.FocusedElement;
            if (el != null)
            {
                var info = el.Current;
                hasElement = true;
                isPassword = info.IsPassword;
                if (isPassword)
                    return new(true, true, false, false, false, false, focusHwnd, null);

                string prog = info.ControlType.ProgrammaticName;
                isMultilineOrDoc = prog == "ControlType.Document";
                if (info.NativeWindowHandle != 0 && focusHwnd == 0)
                    focusHwnd = (nint)info.NativeWindowHandle;

                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern vp)
                {
                    isReadOnly = vp.Current.IsReadOnly;
                    supportsValueSet = !isReadOnly;
                    text = vp.Current.Value ?? "";
                    canRead = true;
                }
                else if (el.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
                {
                    text = tp.DocumentRange.GetText(ReadbackCapChars) ?? "";
                    canRead = true;
                }
            }
        }
        catch { /* COM/UIA unavailable during transient focus change */ }

        if (!canRead && focusHwnd != 0)
        {
            string? winText = TryReadWin32WindowText(focusHwnd);
            if (winText != null)
            {
                text = winText;
                canRead = true;
            }
        }

        return new(hasElement, isPassword, isReadOnly, canRead, supportsValueSet, isMultilineOrDoc, focusHwnd, text);
    }

    private static nint ReadFocusedWin32Hwnd(nint rootHwnd)
    {
        if (rootHwnd == 0) return 0;
        uint tid = GetWindowThreadProcessId(rootHwnd, out _);
        if (tid == 0) return 0;
        var gui = new GuiThreadInfo { cbSize = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(tid, ref gui) ? gui.hwndFocus : 0;
    }

    private static string? TryReadWin32WindowText(nint hwnd)
    {
        if (hwnd == 0) return null;
        if (SendMessageTimeoutW(hwnd, WmGetTextLength, 0, 0, SmtoAbortIfHung, 60, out nint lenPtr) == 0)
            return null;
        int len = (int)Math.Min(ReadbackCapChars, Math.Max(0, lenPtr));
        if (len == 0) return "";
        var sb = new StringBuilder(len + 1);
        if (SendMessageTimeoutWStr(hwnd, WmGetText, sb.Capacity, sb, SmtoAbortIfHung, 60, out _) == 0)
            return null;
        return sb.ToString();
    }

    private static void FlushWindowThreads(nint root)
    {
        if (root == 0) return;
        SendMessageTimeoutW(root, WmNull, 0, 0, SmtoAbortIfHung, 25, out _);
        nint focus = ReadFocusedWin32Hwnd(root);
        if (focus != 0 && focus != root)
            SendMessageTimeoutW(focus, WmNull, 0, 0, SmtoAbortIfHung, 25, out _);
    }

    private static string ReadProcessName(nint hwnd)
    {
        try
        {
            if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == 0) return "";
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName ?? "";
        }
        catch { return ""; }
    }

    private static bool IsTerminalProcess(string proc) =>
        proc.ToLowerInvariant() is "cmd" or "powershell" or "pwsh" or "windowsterminal" or "conhost" or "wt";

    private static bool IsChromiumProcess(string proc) =>
        proc.ToLowerInvariant() is "chrome" or "msedge" or "brave" or "arc" or "vivaldi" or "opera";

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int cbSize;
        public uint flags;
        public nint hwndActive;
        public nint hwndFocus;
        public nint hwndCapture;
        public nint hwndMenuOwner;
        public nint hwndMoveSize;
        public nint hwndCaret;
        public Rect rcCaret;
    }

    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo pgui);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutWStr(nint hwnd, uint msg, nint wParam, StringBuilder lParam, uint flags, uint timeout, out nint result);
}
