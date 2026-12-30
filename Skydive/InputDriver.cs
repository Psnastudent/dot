using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Dot.Capture;

namespace Dot.Skydive;

/// <summary>Safe Win32 mouse/keyboard automation with foreground tracking and ScreenSafety enforcement.</summary>
internal static class InputDriver
{
    internal const ushort VkBack = 0x08;
    internal const ushort VkTab = 0x09;
    internal const ushort VkReturn = 0x0D;
    internal const ushort VkShift = 0x10;
    internal const ushort VkControl = 0x11;
    internal const ushort VkMenu = 0x12; // Alt
    internal const ushort VkEscape = 0x1B;
    internal const ushort VkLeft = 0x25;
    internal const ushort VkUp = 0x26;
    internal const ushort VkRight = 0x27;
    internal const ushort VkDown = 0x28;
    internal const ushort VkDelete = 0x2E;
    internal const ushort VkLWin = 0x5B;
    internal const ushort VkVolumeMute = 0xAD;
    internal const ushort VkVolumeDown = 0xAE;
    internal const ushort VkVolumeUp = 0xAF;
    internal const ushort VkMediaNextTrack = 0xB0;
    internal const ushort VkMediaPrevTrack = 0xB1;
    internal const ushort VkMediaStop = 0xB2;
    internal const ushort VkMediaPlayPause = 0xB3;

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFExtendedKey = 0x0001;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;
    private const uint MouseEventFMove = 0x0001;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFRightDown = 0x0008;
    private const uint MouseEventFRightUp = 0x0010;
    private const uint MouseEventFWheel = 0x0800;
    private const uint MouseEventFHWheel = 0x1000;
    private const uint MouseEventFVirtualDesk = 0x4000;
    private const uint MouseEventFAbsolute = 0x8000;
    private const int SwMinimize = 6;
    private const int SwMaximize = 3;
    private const int SwRestore = 9;

    private static nint lastExternalWindow;

    internal static uint WindowProcessId(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    internal static void CaptureForegroundIfExternal()
    {
        nint fg = GetForegroundWindow();
        if (fg == 0) return;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid != 0 && pid != (uint)Environment.ProcessId)
            Volatile.Write(ref lastExternalWindow, fg);
    }

    internal static void SetLastExternal(nint hwnd)
    {
        if (hwnd == 0) return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != 0 && pid != (uint)Environment.ProcessId)
            Volatile.Write(ref lastExternalWindow, hwnd);
    }

    internal static void ClearLastExternalIf(nint hwnd)
    {
        if (hwnd != 0) Interlocked.CompareExchange(ref lastExternalWindow, 0, hwnd);
    }

    internal static bool IsGlobalMediaKey(string target) =>
        target is "volume_up" or "volume_down" or "volume_mute"
            or "media_play" or "media_pause" or "media_play_pause"
            or "media_stop" or "media_next" or "media_prev";

    internal static bool IsShellDesktopClass(string className) =>
        className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland";

    internal static nint FindTopExternalWindow()
    {
        nint found = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* cloaked */, out int cloaked, 4) == 0 && cloaked != 0) return true;

            var cls = new System.Text.StringBuilder(128);
            GetClassNameW(hwnd, cls, cls.Capacity);
            if (IsShellDesktopClass(cls.ToString())) return true;

            string title = UiInspector.ReadWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            var rect = UiInspector.ReadWindowBounds(hwnd);
            if (rect.Width < 100 || rect.Height < 100) return true;

            found = hwnd;
            return false;
        }, 0);
        return found;
    }

    internal static nint ResolveTargetWindow()
    {
        CaptureForegroundIfExternal();
        nint fg = Volatile.Read(ref lastExternalWindow);
        if (fg != 0 && IsWindow(fg) && IsWindowVisible(fg) && !IsIconic(fg))
            return fg;

        nint top = FindTopExternalWindow();
        if (top != 0) Volatile.Write(ref lastExternalWindow, top);
        return top;
    }

    // A watch must never fall back to the command driver's remembered target.
    // When the user types in Dot, follow the visible application just below it.
    internal static nint WatchWindow()
    {
        nint current = GetForegroundWindow();
        if (current == 0 || GetWindowThreadProcessId(current, out uint pid) == 0 || pid == 0) return 0;
        if (pid == (uint)Environment.ProcessId) return FindTopExternalWindow();
        if (!IsWindowVisible(current) || IsIconic(current)) return 0;
        var cls = new System.Text.StringBuilder(128);
        if (GetClassNameW(current, cls, cls.Capacity) == 0 || IsShellDesktopClass(cls.ToString())) return 0;
        return current;
    }

    internal static bool IsSelfOrEmptyTarget(nint hwnd, int pid) =>
        hwnd == 0 || pid == 0 || pid == Environment.ProcessId;

    internal static nint ResolveExternalTargetOrThrow()
    {
        nint target = ResolveTargetWindow();
        if (target == 0)
            throw new InvalidOperationException("Focus an external app or text box before asking Skydive to act on it.");
        GetWindowThreadProcessId(target, out uint pid);
        if (IsSelfOrEmptyTarget(target, (int)pid))
            throw new InvalidOperationException("Focus an external app window first; Skydive will not type into Dot.");
        return target;
    }

    internal static bool IsWindowSafe(string processName, string title) =>
        IsWindowSafe(processName, title, () => true);

    internal static bool IsWindowSafe(string processName, string title, Func<bool> verifyBrowser) =>
        ScreenSafety.Allowed(processName, title, verifyBrowser) &&
        !LocalOcr.Sensitive(title);

    internal static void EnsureSafeTarget(nint hwnd)
    {
        if (hwnd == 0) return;
        using var _ = new Dot.Capture.ScreenPicker.PhysicalPixels();
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return;

        string procName = "";
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
        }
        catch { /* ignore */ }

        string title = UiInspector.ReadWindowTitle(hwnd);
        if (!IsWindowSafe(procName, title, () => ScreenSafety.IsRegularBrowser(hwnd)))
            throw new InvalidOperationException("Skydive paused because a private, banking, or password window is focused.");

        var bounds = UiInspector.ReadWindowBounds(hwnd);
        if (bounds.Width > 0 && bounds.Height > 0)
            ScreenSafety.EnsureAllowed(bounds);
    }

    internal static bool FocusWindow(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return false;
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE
        if (GetForegroundWindow() == hwnd) return true;
        if (SetForegroundWindow(hwnd)) return true;

        // If foreground is currently another thread (e.g. Dot HUD or background worker), attach briefly to focus reliably.
        nint fg = GetForegroundWindow();
        uint fgThread = fg != 0 ? GetWindowThreadProcessId(fg, out _) : 0;
        uint curThread = GetCurrentThreadId();
        bool attached = false;
        try
        {
            if (fgThread != 0 && fgThread != curThread)
                attached = AttachThreadInput(curThread, fgThread, true);
            BringWindowToTop(hwnd);
            return SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(curThread, fgThread, false);
        }
    }

    internal static bool SameWindow(nint expected, nint actual) => expected != 0 && expected == actual;
    internal static bool IsForeground(nint hwnd) => SameWindow(hwnd, GetForegroundWindow());

    internal static void FocusAndVerifyExternalWindow(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd))
            throw new InvalidOperationException("The target window is no longer open.");

        EnsureSafeTarget(hwnd);
        FocusWindow(hwnd);
        Thread.Sleep(55);
        nint fg = GetForegroundWindow();
        GetWindowThreadProcessId(fg, out uint fgPid);
        if (!SameWindow(hwnd, fg))
            throw new InvalidOperationException("The active window changed. Focus the intended app and try again.");
        if (fgPid == (uint)Environment.ProcessId || fg == 0)
            throw new InvalidOperationException("Focus an external app window before sending keyboard input.");
        EnsureSafeTarget(fg);
    }

    internal static InputPacket[] BuildUnicodePackets(string text)
    {
        var batches = BuildUnicodeBatches(text);
        if (batches.Length == 0) return [];
        var list = new List<InputPacket>(batches.Length * 2);
        foreach (var stroke in batches)
            list.AddRange(stroke);
        return [.. list];
    }

    internal static InputPacket[][] BuildUnicodeBatches(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var batches = new List<InputPacket[]>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                batches.Add([KeyPacket(VkReturn, keyUp: false), KeyPacket(VkReturn, keyUp: true)]);
                continue;
            }
            if (c == '\n')
            {
                batches.Add([KeyPacket(VkReturn, keyUp: false), KeyPacket(VkReturn, keyUp: true)]);
                continue;
            }
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                char low = text[++i];
                batches.Add([
                    UnicodePacket(c, keyUp: false),
                    UnicodePacket(low, keyUp: false),
                    UnicodePacket(c, keyUp: true),
                    UnicodePacket(low, keyUp: true)
                ]);
                continue;
            }
            batches.Add([UnicodePacket(c, keyUp: false), UnicodePacket(c, keyUp: true)]);
        }
        return [.. batches];
    }

    private static InputPacket UnicodePacket(char c, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                Scan = c,
                Flags = keyUp ? KeyEventFUnicode | KeyEventFKeyUp : KeyEventFUnicode
            }
        }
    };

    internal static void TypeUnicode(string text, nint targetWindow = 0, CancellationToken ct = default,
        Action? checkField = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        ct.ThrowIfCancellationRequested();
        if (text.Any(char.IsControl))
            throw new InvalidOperationException("Type one line at a time. Use the app directly to submit.");
        nint target = targetWindow != 0 ? targetWindow : ResolveExternalTargetOrThrow();
        FocusAndVerifyExternalWindow(target);

        // Dispatch one character (or UTF-16 surrogate pair) per SendInput call and flush each distinct
        // UI thread inside the target window (e.g. Win11 Notepad's RichEditD2DPT thread) so queued
        // VK_PACKET characters never overwrite each other to the final character.
        var syncWindows = CollectSyncWindows(target);
        var batches = BuildUnicodeBatches(text);
        for (int i = 0; i < batches.Length; i++)
        {
            var stroke = batches[i];
            ct.ThrowIfCancellationRequested();
            checkField?.Invoke();
            if (!SameWindow(target, GetForegroundWindow()) ||
                SendInput((uint)stroke.Length, stroke, Marshal.SizeOf<InputPacket>()) != stroke.Length)
                throw new InvalidOperationException("Typing stopped. Check the focused window and the text entered so far.");
            if (i + 1 < batches.Length)
            {
                foreach (nint syncHwnd in syncWindows)
                    SendMessageTimeoutW(syncHwnd, 0x0000 /* WM_NULL */, 0, 0, 0x0002 /* SMTO_ABORTIFHUNG */, 20, out _);
                Thread.Sleep(5);
            }
        }
    }

    private static nint[] CollectSyncWindows(nint root)
    {
        var list = new List<nint>(4) { root };
        var seenThreads = new HashSet<uint>();
        uint rootTid = GetWindowThreadProcessId(root, out _);
        if (rootTid != 0) seenThreads.Add(rootTid);
        EnumChildWindows(root, (child, _) =>
        {
            if (list.Count >= 4) return false;
            uint tid = GetWindowThreadProcessId(child, out uint _);
            if (tid != 0 && seenThreads.Add(tid))
                list.Add(child);
            return true;
        }, 0);
        return [.. list];
    }

    internal static InputPacket BuildExtendedKeyPacket(ushort vk, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                Vk = vk,
                Flags = KeyEventFExtendedKey | (keyUp ? KeyEventFKeyUp : 0)
            }
        }
    };

    internal static void SendGlobalKey(ushort virtualKey)
    {
        var packets = new[] { BuildExtendedKeyPacket(virtualKey, keyUp: false), BuildExtendedKeyPacket(virtualKey, keyUp: true) };
        SendInput(2, packets, Marshal.SizeOf<InputPacket>());
    }

    internal static void PressKeyInWindow(nint expected, ushort key)
    {
        var keys = new[] { KeyPacket(key, false), KeyPacket(key, true) };
        if (!SameWindow(expected, GetForegroundWindow()) || SendInput(2, keys, Marshal.SizeOf<InputPacket>()) != 2)
            throw new InvalidOperationException("The target changed or Windows blocked the key. Check the app.");
    }

    // A generic Return on a focused button or chat composer bypasses every
    // send/close preview. Only an identified local text editor may receive it.
    internal static bool AllowsEditorKey(string action, string process, string role, bool password)
    {
        if (password || role is not ("ControlType.Edit" or "ControlType.Document")) return false;
        return action is not ("enter" or "newline") ||
            process.ToLowerInvariant() is "notepad" or "notepad++" or "wordpad" or "winword";
    }

    internal static void VerifyEditor(nint hwnd, string action)
    {
        const string reason = "I couldn't verify a safe text editor. Use the app directly for this key.";
        if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == 0 || GetForegroundWindow() != hwnd)
            throw new InvalidOperationException(reason);
        using var process = Process.GetProcessById((int)pid);
        var element = System.Windows.Automation.AutomationElement.FocusedElement;
        if (element == null || !element.Current.HasKeyboardFocus || element.Current.IsOffscreen ||
            !element.Current.IsEnabled || !AllowsEditorKey(action, process.ProcessName,
                element.Current.ControlType.ProgrammaticName, element.Current.IsPassword) ||
            GetForegroundWindow() != hwnd)
            throw new InvalidOperationException(reason);
    }

    internal static void PressVerifiedCombo(nint target, Action? recheck, params ushort[] virtualKeys)
    {
        if (virtualKeys.Length == 0) return;
        FocusAndVerifyExternalWindow(target);

        var packets = new InputPacket[virtualKeys.Length * 2];
        for (int i = 0; i < virtualKeys.Length; i++)
            packets[i] = KeyPacket(virtualKeys[i], keyUp: false);
        for (int i = 0; i < virtualKeys.Length; i++)
            packets[virtualKeys.Length + i] = KeyPacket(virtualKeys[virtualKeys.Length - 1 - i], keyUp: true);

        recheck?.Invoke();
        if (!SameWindow(target, GetForegroundWindow()) ||
            SendInput((uint)packets.Length, packets, Marshal.SizeOf<InputPacket>()) != packets.Length)
            throw new InvalidOperationException("Windows blocked the shortcut or focus moved. If targeting an admin window, act directly.");
    }

    internal static bool TryGetCursorPos(out Point pt)
    {
        using var _ = new Dot.Capture.ScreenPicker.PhysicalPixels();
        return GetCursorPos(out pt);
    }

    internal static bool IsPointOnDotWindow(int x, int y)
    {
        using var _ = new Dot.Capture.ScreenPicker.PhysicalPixels();
        nint hit = WindowFromPoint(new Point(x, y));
        if (hit == 0) return false;
        GetWindowThreadProcessId(hit, out uint hitPid);
        return hitPid == (uint)Environment.ProcessId;
    }

    internal static void ClickAt(int x, int y, nint expectedWindow = 0, bool doubleClick = false, bool rightClick = false,
        ScreenTarget? expectedControl = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var pixels = new Dot.Capture.ScreenPicker.PhysicalPixels();
        if (expectedControl != null)
        {
            // Never steal focus back after the user switched away during a preview or a delay.
            if (!SameWindow(expectedWindow, GetForegroundWindow()) || !expectedControl.Bounds.Contains(x, y))
                throw new InvalidOperationException("The intended window or control changed. Click stopped.");
        }
        else if (expectedWindow != 0)
            FocusAndVerifyExternalWindow(expectedWindow);

        nint hit = WindowFromPoint(new Point(x, y));
        nint root = GetAncestor(hit, 2 /* GA_ROOT */);
        if (root == 0 || expectedWindow != 0 && !SameWindow(expectedWindow, root))
            throw new InvalidOperationException("The target is covered or moved. Check the window and try again.");
        GetWindowThreadProcessId(hit, out uint hitPid);
        GetWindowThreadProcessId(root, out uint rootPid);
        if (IsSelfOrEmptyTarget(hit, (int)hitPid) || IsSelfOrEmptyTarget(root, (int)rootPid))
            throw new InvalidOperationException("Move or hide Dot's panel so it does not cover the target you want to click.");
        var bounds = UiInspector.ReadWindowBounds(root);
        if (!bounds.Contains(x, y))
            throw new InvalidOperationException("The pointer is outside the target window. Click stopped.");
        EnsureSafeTarget(root);

        ScreenSafety.EnsureAllowed(new Rectangle(x - 2, y - 2, 4, 4));
        cancellationToken.ThrowIfCancellationRequested();
        if (!SameWindow(root, GetForegroundWindow()))
            throw new InvalidOperationException("The active window changed. Click stopped.");

        // Smooth visible pointer glide (inspired by BUADive cursor overlay) with instant user-takeover abort.
        if (GetCursorPos(out var startPt))
        {
            double dx = x - startPt.X;
            double dy = y - startPt.Y;
            if (dx * dx + dy * dy > 24 * 24)
            {
                const int steps = 5;
                int prevX = startPt.X, prevY = startPt.Y;
                int mismatchCount = 0;
                for (int s = 1; s < steps; s++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!SameWindow(root, GetForegroundWindow()))
                        throw new InvalidOperationException("The active window changed. Click stopped.");
                    double t = (double)s / steps;
                    double eased = 1.0 - (1.0 - t) * (1.0 - t);
                    int ix = startPt.X + (int)Math.Round(dx * eased);
                    int iy = startPt.Y + (int)Math.Round(dy * eased);
                    if (!SetCursorPos(ix, iy)) break;
                    Thread.Sleep(10);
                    if (GetCursorPos(out var curPt) &&
                        (Math.Abs(curPt.X - ix) > 64 || Math.Abs(curPt.Y - iy) > 64) &&
                        (Math.Abs(curPt.X - prevX) > 64 || Math.Abs(curPt.Y - prevY) > 64))
                    {
                        if (++mismatchCount >= 2)
                            throw new InvalidOperationException("Paused because your pointer moved (user takeover).");
                    }
                    else
                    {
                        mismatchCount = 0;
                    }
                    prevX = ix;
                    prevY = iy;
                }
            }
        }

        if (!SetCursorPos(x, y)) throw new InvalidOperationException("Windows could not position the pointer.");
        Thread.Sleep(25);

        void CheckPointer()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedControl != null &&
                (!UiInspector.VerifyTargetStillPresent(root, expectedControl, out var live) || live != expectedControl.Bounds))
                throw new InvalidOperationException("The control changed or moved. Click stopped.");
            GetWindowThreadProcessId(root, out uint livePid);
            if (livePid != rootPid || UiInspector.ReadWindowBounds(root) != bounds ||
                !GetCursorPos(out var point) || point.X != x || point.Y != y ||
                !SameWindow(hit, WindowFromPoint(point)) || !SameWindow(root, GetAncestor(hit, 2)) ||
                !SameWindow(root, GetForegroundWindow()))
                throw new InvalidOperationException("The pointer or target moved. Click stopped.");
            cancellationToken.ThrowIfCancellationRequested();
        }

        uint down = rightClick ? MouseEventFRightDown : MouseEventFLeftDown;
        uint up = rightClick ? MouseEventFRightUp : MouseEventFLeftUp;
        var click = new[]
        {
            new InputPacket { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Flags = down } } },
            new InputPacket { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Flags = up } } }
        };
        CheckPointer();
        if (SendInput(2, click, Marshal.SizeOf<InputPacket>()) != 2)
            throw new InvalidOperationException("Windows blocked the click.");
        if (doubleClick && !rightClick)
        {
            Thread.Sleep(45);
            CheckPointer();
            if (SendInput(2, click, Marshal.SizeOf<InputPacket>()) != 2)
                throw new InvalidOperationException("Windows blocked the second click.");
        }
    }

    internal static void DragStroke(nint expectedWindow, Rectangle safeClipBounds, IReadOnlyList<Point> points, CancellationToken ct = default)
    {
        if (points == null || points.Count < 2) return;
        ct.ThrowIfCancellationRequested();
        using var _ = new Dot.Capture.ScreenPicker.PhysicalPixels();
        FocusAndVerifyExternalWindow(expectedWindow);
        if (safeClipBounds.Width < 20 || safeClipBounds.Height < 20)
            throw new InvalidOperationException("The drawing canvas area is too small.");
        ScreenSafety.EnsureAllowed(safeClipBounds);

        Point Clamp(Point p) => new(
            Math.Clamp(p.X, safeClipBounds.Left, safeClipBounds.Right - 1),
            Math.Clamp(p.Y, safeClipBounds.Top, safeClipBounds.Bottom - 1));

        Point start = Clamp(points[0]);
        SendMouseMoveAbsolute(start.X, start.Y);
        Thread.Sleep(18);
        if (!SameWindow(expectedWindow, GetForegroundWindow()))
            throw new InvalidOperationException("The active window changed before drawing.");
        if (IsPointOnDotWindow(start.X, start.Y))
            throw new InvalidOperationException("Move or hide Dot's panel so it does not cover the canvas.");

        var leftDownPacket = new[] { new InputPacket { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Flags = MouseEventFLeftDown } } } };
        var leftUpPacket = new[] { new InputPacket { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Flags = MouseEventFLeftUp } } } };

        static void PaceMs(double ms, CancellationToken token)
        {
            long target = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * ms / 1000.0);
            while (System.Diagnostics.Stopwatch.GetTimestamp() < target)
            {
                token.ThrowIfCancellationRequested();
                Thread.SpinWait(200);
                Thread.Yield();
            }
        }

        bool buttonHeld = false;
        try
        {
            if (SendInput(1, leftDownPacket, Marshal.SizeOf<InputPacket>()) != 1)
                throw new InvalidOperationException("Windows blocked mouse drawing input.");
            buttonHeld = true;
            PaceMs(6, ct);

            int mismatchCount = 0;
            Point prev = start;
            for (int i = 1; i < points.Count; i++)
            {
                Point next = Clamp(points[i]);
                double dx = next.X - prev.X;
                double dy = next.Y - prev.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                int segSteps = Math.Max(1, (int)Math.Ceiling(dist / 26.0));
                for (int s = 1; s <= segSteps; s++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SameWindow(expectedWindow, GetForegroundWindow()))
                        throw new InvalidOperationException("The active window changed. Drawing stopped.");
                    int ix = prev.X + (int)Math.Round(dx * s / segSteps);
                    int iy = prev.Y + (int)Math.Round(dy * s / segSteps);
                    SendMouseMoveAbsolute(ix, iy);
                    PaceMs(1.8, ct);
                    if (GetCursorPos(out var curPt) &&
                        (Math.Abs(curPt.X - ix) > 64 || Math.Abs(curPt.Y - iy) > 64) &&
                        (Math.Abs(curPt.X - prev.X) > 64 || Math.Abs(curPt.Y - prev.Y) > 64))
                    {
                        if (++mismatchCount >= 3)
                            throw new InvalidOperationException("Paused because your pointer moved (user takeover).");
                    }
                    else
                    {
                        mismatchCount = 0;
                    }
                }
                prev = next;
            }
            PaceMs(4, ct);
        }
        finally
        {
            if (buttonHeld)
                SendInput(1, leftUpPacket, Marshal.SizeOf<InputPacket>());
        }
        PaceMs(5, ct);
    }

    private static void SendMouseMoveAbsolute(int x, int y)
    {
        int vx = GetSystemMetrics(76 /* SM_XVIRTUALSCREEN */);
        int vy = GetSystemMetrics(77 /* SM_YVIRTUALSCREEN */);
        int vw = Math.Max(1, GetSystemMetrics(78 /* SM_CXVIRTUALSCREEN */));
        int vh = Math.Max(1, GetSystemMetrics(79 /* SM_CYVIRTUALSCREEN */));
        int ax = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        int ay = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        var move = new[]
        {
            new InputPacket
            {
                Type = InputMouse,
                Data = new InputUnion
                {
                    Mouse = new MouseInput
                    {
                        Dx = Math.Clamp(ax, 0, 65535),
                        Dy = Math.Clamp(ay, 0, 65535),
                        Flags = MouseEventFMove | MouseEventFAbsolute | MouseEventFVirtualDesk
                    }
                }
            }
        };
        if (SendInput(1, move, Marshal.SizeOf<InputPacket>()) != 1)
            SetCursorPos(x, y);
    }

    internal static void Scroll(int wheelDelta, CancellationToken ct = default, nint expectedWindow = 0)
    {
        ScrollAxis(MouseEventFWheel, wheelDelta, ct, expectedWindow);
    }

    internal static void ScrollHorizontal(int wheelDelta, CancellationToken ct = default, nint expectedWindow = 0)
    {
        ScrollAxis(MouseEventFHWheel, wheelDelta, ct, expectedWindow);
    }

    private static void ScrollAxis(uint mouseFlag, int wheelDelta, CancellationToken ct, nint expectedWindow)
    {
        nint target = expectedWindow != 0 ? expectedWindow : ResolveExternalTargetOrThrow();
        FocusAndVerifyExternalWindow(target);

        var packet = new[]
        {
            new InputPacket
            {
                Type = InputMouse,
                Data = new InputUnion { Mouse = new MouseInput { MouseData = unchecked((uint)wheelDelta), Flags = mouseFlag } }
            }
        };
        ct.ThrowIfCancellationRequested();
        if (!SameWindow(target, GetForegroundWindow()) ||
            SendInput(1, packet, Marshal.SizeOf<InputPacket>()) != 1)
            throw new InvalidOperationException("Windows blocked scrolling or focus moved. If targeting an admin window, scroll directly.");
    }

    internal static bool ApplyWindowCommand(nint hwnd, string mode)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
        EnsureSafeTarget(hwnd);
        return mode switch
        {
            "minimize" => ShowWindow(hwnd, SwMinimize),
            "maximize" => ShowWindow(hwnd, SwMaximize),
            "restore" => ShowWindow(hwnd, SwRestore),
            "snap_left" or "snap_right" => SnapToWorkAreaHalf(hwnd, left: mode == "snap_left"),
            _ => false
        };
    }

    private static bool SnapToWorkAreaHalf(nint hwnd, bool left)
    {
        using var _ = new ScreenPicker.PhysicalPixels();
        ShowWindow(hwnd, SwRestore);
        var bounds = UiInspector.ReadWindowBounds(hwnd);
        int cx = bounds.Width > 0 ? bounds.X + bounds.Width / 2 : 0;
        int cy = bounds.Height > 0 ? bounds.Y + bounds.Height / 2 : 0;
        var work = ScreenPicker.MonitorWorkAreaForPoint(cx, cy);
        if (work.Width < 200 || work.Height < 200) return false;
        int halfW = work.Width / 2;
        int x = left ? work.X : work.X + halfW;
        return MoveWindow(hwnd, x, work.Y, halfW, work.Height, repaint: true);
    }

    private static void AddVirtualKey(List<InputPacket> list, ushort vk)
    {
        list.Add(KeyPacket(vk, keyUp: false));
        list.Add(KeyPacket(vk, keyUp: true));
    }

    private static InputPacket KeyPacket(ushort vk, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion { Keyboard = new KeyboardInput { Vk = vk, Flags = keyUp ? KeyEventFKeyUp : 0 } }
    };

    [StructLayout(LayoutKind.Sequential)]
    internal struct InputPacket
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HardwareInput
    {
        public uint Msg;
        public ushort ParamL;
        public ushort ParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputs, InputPacket[] packets, int size);

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, System.Text.StringBuilder text, int maxCount);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int cbSize);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")] private static extern bool MoveWindow(nint hwnd, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
}
