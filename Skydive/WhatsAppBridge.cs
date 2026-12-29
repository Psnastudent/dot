using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Dot.Skydive;

internal sealed record WhatsAppRecipient(string DisplayName, string PhoneDigits);

/// <summary>Automates WhatsApp Desktop or WhatsApp Web for hands-free messaging.</summary>
internal static class WhatsAppBridge
{
    internal static WhatsAppRecipient ResolveRecipient(string rawName, IReadOnlyDictionary<string, string>? contacts)
    {
        var matches = FindRecipients(rawName, contacts);
        if (matches.Count != 1) throw new InvalidOperationException("Choose a contact before continuing.");
        return matches[0];
    }

    internal static IReadOnlyList<WhatsAppRecipient> FindRecipients(string rawName, IReadOnlyDictionary<string, string>? contacts)
    {
        string clean = (rawName ?? "").Trim();
        static string Number(string s) => Regex.IsMatch(s, @"^\+?[0-9 ()-]+$") &&
            ExtractDigits(s) is { Length: >= 7 and <= 15 } digits ? digits : "";
        static WhatsAppRecipient Contact(string key, string value)
        {
            string number = Number(value);
            return new(number.Length > 0 ? key : value.Trim(), number);
        }

        string direct = Number(clean);
        if (direct.Length > 0 || clean.Length == 0 || contacts == null)
            return [new(clean, direct)];

        foreach (var (key, val) in contacts)
            if (key.Equals(clean, StringComparison.OrdinalIgnoreCase))
                return val.Contains('@') ? [new(clean, "")] : [Contact(key, val)];

        var matches = new List<WhatsAppRecipient>();
        foreach (var (key, value) in contacts)
        {
            if (clean.Length < 3 || value.Contains('@') || string.IsNullOrWhiteSpace(value)) continue;
            // Every query word must match. Similar spellings are choices, never tie-broken by insertion order.
            if (UiInspector.FuzzyTokenScore(key, clean) >= 80)
                matches.Add(Contact(key, value));
        }
        if (matches.Count == 0 && clean.Length >= 3)
        {
            foreach (var (key, value) in contacts)
            {
                if (value.Contains('@') || string.IsNullOrWhiteSpace(value)) continue;
                if (SkydivePhonetics.ScoreNameMatch(key, clean) >= 75)
                    matches.Add(Contact(key, value));
            }
        }
        if (matches.Count == 0) return [new(clean, "")];
        return matches.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.PhoneDigits, StringComparer.Ordinal)
            .DistinctBy(m => m.PhoneDigits.Length > 0 ? m.PhoneDigits : m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static string? BuildWebSendUrl(string? phoneDigits, string message)
    {
        string digits = ExtractDigits(phoneDigits ?? "");
        if (digits.Length < 7) return null;
        string encoded = Uri.EscapeDataString(message ?? "");
        return $"https://web.whatsapp.com/send?phone={digits}&text={encoded}";
    }

    internal static async Task<string> SendConfirmedAsync(
        WhatsAppRecipient target,
        string message,
        OverlayWindow? overlay,
        CancellationToken ct,
        Action verifyApproval)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(verifyApproval);
        if (string.IsNullOrWhiteSpace(target.DisplayName) || string.IsNullOrWhiteSpace(message))
            throw new InvalidOperationException("Say who should receive the WhatsApp message and what to send.");

        verifyApproval();
        var page = await SelectChatAsync(target, overlay, ct, verifyApproval).ConfigureAwait(false);
        var composer = VerifiedComposer(page, target) ?? throw UnverifiedChat();
        var header = ChatHeader(page, composer, target) ?? throw UnverifiedChat();
        var session = LiveSession(page, ct);
        var editor = ExactElement(session.Root, composer);
        var recipient = ExactElement(session.Root, header);
        // Try ValuePattern first; for ContentEditable React composers on Chrome/Edge, fall back to verified focused insertion without pressing Enter.
        if (!StillMatches(editor, composer) || !StillMatches(recipient, header))
            throw UnverifiedChat();

        bool insertedViaFocus = false;
        if (editor.TryGetCurrentPattern(ValuePattern.Pattern, out var editorPattern) &&
            editorPattern is ValuePattern value)
        {
            if (value.Current.IsReadOnly)
                throw new InvalidOperationException("I couldn't verify an empty WhatsApp message box. Review the chat and any existing draft manually.");
            if (value.Current.Value.Length > 0)
                throw UnverifiedChat();
            EnsureCurrent(session, page, ct);
            verifyApproval();
            ct.ThrowIfCancellationRequested();
            value.SetValue(message);
            await Task.Delay(350, ct).ConfigureAwait(false);
        }
        else if (!page.ProcessName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase))
        {
            EnsureCurrent(session, page, ct);
            verifyApproval();
            ct.ThrowIfCancellationRequested();
            editor.SetFocus();
            await Task.Delay(90, ct).ConfigureAwait(false);
            if (!TryInsertIntoFocusedEditor(session.Root, page.WindowHandle, editor, message, ct))
                throw new InvalidOperationException("I couldn't type into the WhatsApp message box safely. Review and send manually.");
            insertedViaFocus = true;
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException("I couldn't verify an empty WhatsApp message box. Review the chat and any existing draft manually.");
        }

        var ready = await CaptureAsync(page.WindowHandle, ct).ConfigureAwait(false);
        // On Chrome WhatsApp Web, ValuePattern.SetValue may not fire React's input listener to reveal the Send button.
        if (!insertedViaFocus && !page.ProcessName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase) &&
            VerifiedComposer(ready, target) is { } checkComp && SendButton(ready, checkComp) == null)
        {
            EnsureCurrent(session, page, ct);
            verifyApproval();
            editor.SetFocus();
            await Task.Delay(90, ct).ConfigureAwait(false);
            // Clear partial SetValue text if React kept DOM text without updating state, then insert safely via TextInputService
            if (ReadEditorDraftText(editor, out _).Trim() == message)
            {
                InputDriver.PressVerifiedCombo(page.WindowHandle, verifyApproval, InputDriver.VkControl, (ushort)'A');
                InputDriver.PressKeyInWindow(page.WindowHandle, InputDriver.VkBack);
                await Task.Delay(60, ct).ConfigureAwait(false);
            }
            if (TryInsertIntoFocusedEditor(session.Root, page.WindowHandle, editor, message, ct))
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
                ready = await CaptureAsync(page.WindowHandle, ct).ConfigureAwait(false);
            }
        }

        const string review = "I couldn't verify the WhatsApp draft and Send button. Check the recipient and draft in WhatsApp before sending manually.";
        ScreenTarget? active = VerifiedComposer(ready, target);
        ScreenTarget? currentHeader = active != null ? ChatHeader(ready, active, target) : null;
        ScreenTarget? button = active != null ? SendButton(ready, active) : null;
        for (int wait = 0; wait < 4 && (active == null || button == null); wait++)
        {
            await Task.Delay(180, ct).ConfigureAwait(false);
            ready = await CaptureAsync(page.WindowHandle, ct).ConfigureAwait(false);
            active = VerifiedComposer(ready, target);
            currentHeader = active != null ? ChatHeader(ready, active, target) : null;
            button = active != null ? SendButton(ready, active) : null;
        }
        if (!SameConversation(page, ready, target) || active == null || currentHeader == null || button == null)
            throw new InvalidOperationException(review);

        // Resolve the button, editor and recipient inside one fresh document. A new tab or a
        // similarly named conversation must never inherit approval for the staged draft.
        var final = LiveSession(ready, ct);
        if (session.ProcessId != final.ProcessId || session.Address != final.Address ||
            !Automation.Compare(session.Root, final.Root)) throw UnverifiedChat();
        var send = ExactElement(final.Root, button);
        var current = ExactElement(final.Root, active);
        var currentRecipient = ExactElement(final.Root, currentHeader);
        if (!send.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke) ||
            invoke is not InvokePattern press || !Automation.Compare(editor, current) ||
            !Automation.Compare(recipient, currentRecipient))
            throw new InvalidOperationException(review);

        if (!StillMatches(send, button) || !StillMatches(current, active) ||
            !StillMatches(currentRecipient, currentHeader))
            throw new InvalidOperationException(review);
        EnsureCurrent(final, ready, ct);
        string actualDraft = ReadEditorDraftText(current, out bool isReadOnly);
        // UIA reads may block. Recheck the exact draft and approval after them,
        // leaving no waits between the final authorization and invocation.
        if (!MatchesDraft(message, actualDraft, isReadOnly) ||
            !InputDriver.SameWindow(ready.WindowHandle, GetForegroundWindow()))
            throw new InvalidOperationException(review);
        verifyApproval();
        ct.ThrowIfCancellationRequested();
        press.Invoke();
        return $"Pressed Send in WhatsApp for {target.DisplayName}. Check WhatsApp for delivery.";
    }

    internal static async Task<string> OpenChatAsync(
        WhatsAppRecipient target,
        OverlayWindow? overlay,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(target.DisplayName))
            return AppCatalog.FocusAppWindow("WhatsApp") ? "Opened WhatsApp." : AppCatalog.Launch("WhatsApp");

        var page = await SelectChatAsync(target, overlay, ct).ConfigureAwait(false);
        var composer = VerifiedComposer(page, target) ?? throw UnverifiedChat();
        _ = LiveControl(page, composer, ct, target);
        return $"Opened WhatsApp chat with {target.DisplayName}.";
    }

    private static InvalidOperationException UnverifiedChat() =>
        new("I couldn't verify that WhatsApp chat. Open the exact conversation, check the name or number in the header, and continue manually.");

    internal static bool MatchesDraft(string approved, string? actual, bool readOnly) =>
        !readOnly && !string.IsNullOrWhiteSpace(approved) && string.Equals(approved, actual, StringComparison.Ordinal);

    internal static bool SameConversation(ScreenSnapshot original, ScreenSnapshot current, WhatsAppRecipient recipient)
    {
        if (!InputDriver.SameWindow(original.WindowHandle, current.WindowHandle) ||
            original.WindowBounds != current.WindowBounds || original.WindowTitle != current.WindowTitle ||
            !original.ProcessName.Equals(current.ProcessName, StringComparison.OrdinalIgnoreCase) ||
            VerifiedComposer(original, recipient) is not { } before || VerifiedComposer(current, recipient) is not { } after)
            return false;
        return before.RuntimeId.Length > 0 && before.RuntimeId == after.RuntimeId &&
            before.Display == after.Display &&
            before.Label == after.Label && before.Role == after.Role &&
            ChatHeader(original, before, recipient) is { RuntimeId.Length: > 0 } header &&
            header == ChatHeader(current, after, recipient);
    }

    private static bool MatchesRecipient(string label, WhatsAppRecipient target)
    {
        string raw = (label ?? "").Trim();
        if (raw.Length == 0) return false;
        if (target.PhoneDigits.Length > 0)
            return Regex.IsMatch(raw, @"^\+?[0-9 ()-]+$") && ExtractDigits(raw) == target.PhoneDigits;

        string primary = ExtractPrimaryTitle(raw);
        if (primary.Equals(target.DisplayName, StringComparison.OrdinalIgnoreCase))
            return true;

        // Allow space-insensitive comparison (e.g. "Vidhya Dharanesh" vs "VidhyaDharanesh")
        // only when boilerplate was stripped rather than merging extra words like "Sam Work".
        return !raw.Contains(" Work", StringComparison.OrdinalIgnoreCase) &&
               CollapseSpacesAndPunct(primary).Equals(CollapseSpacesAndPunct(target.DisplayName), StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractPrimaryTitle(string raw)
    {
        string line = raw;
        if (raw.Contains('\n') || raw.Contains('\r'))
        {
            var lines = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            line = lines.FirstOrDefault(l => !l.Equals("Pinned", StringComparison.OrdinalIgnoreCase) &&
                                             !l.Equals("Muted", StringComparison.OrdinalIgnoreCase)) ?? raw;
        }
        line = Regex.Replace(line,
            @"(?:,\s*|\s+)(?:click here for contact info|tap here for contact info|profile details|online|typing\.\.\.)[.!?]*$",
            "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
        return line;
    }

    private static string CollapseSpacesAndPunct(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static IEnumerable<ScreenTarget> Controls(ScreenSnapshot page) =>
        page.IsSensitive ? [] : page.Controls.Where(c => c.Source == "UIA" && c.Bounds.Width > 1 &&
            c.Bounds.Height > 1 && page.WindowBounds.Contains(c.Bounds));

    private static ScreenTarget? Only(IEnumerable<ScreenTarget> matches) =>
        matches.Take(2).ToArray() is [var single] ? single : null;

    internal static ScreenTarget? SearchBox(ScreenSnapshot page) =>
        Only(Controls(page).Where(c => c.Role is "Edit" or "Document" &&
            c.Label.ToLowerInvariant() is "search or start a new chat" or "search or start new chat" or
                "search input textbox" or "search chats" or "search" or
                "தேடு" or "தேடுக" or "அரட்டைகளைத் தேடுங்கள்" or "தேடுங்கள் அல்லது புதிய அரட்டையைத் தொடங்குங்கள்"));

    internal static IReadOnlyList<ScreenTarget> FindChatRows(ScreenSnapshot page, WhatsAppRecipient target)
    {
        var search = SearchBox(page);
        var raw = Controls(page).Where(c => MatchesRecipient(c.Label, target) &&
            (c.Role is "ListItem" or "Option" || c.Role is "Button" or "Group" && search != null) &&
            (search == null || c.Bounds.Top >= search.Bounds.Bottom &&
             c.Bounds.Left < search.Bounds.Right && c.Bounds.Right > search.Bounds.Left)).ToArray();
        if (raw.Length <= 1) return raw;

        // Chromium WhatsApp Web can expose nested ListItem/Group/Button wrappers for one single chat card.
        var ordered = raw
            .OrderByDescending(c => c.Role == "ListItem" ? 2 : c.Role == "Button" ? 1 : 0)
            .ThenByDescending(c => c.Bounds.Width * c.Bounds.Height)
            .ToArray();
        var deduped = new List<ScreenTarget>(ordered.Length);
        foreach (var item in ordered)
        {
            bool nestedSameCard = deduped.Any(existing =>
                existing.Bounds.Contains(item.Bounds) ||
                item.Bounds.Contains(existing.Bounds) ||
                (Math.Abs(existing.Bounds.Y - item.Bounds.Y) <= 8 && Math.Abs(existing.Bounds.Left - item.Bounds.Left) <= 40));
            if (!nestedSameCard) deduped.Add(item);
        }
        return [.. deduped];
    }

    internal static ScreenTarget? VerifiedComposer(ScreenSnapshot page, WhatsAppRecipient target)
    {
        var composer = Only(Controls(page).Where(c => c.Role is "Edit" or "Document" &&
            IsComposerLabel(c.Label) &&
            c.Bounds.Top >= page.WindowBounds.Top + page.WindowBounds.Height / 2));
        if (composer == null || FindChatRows(page, target).Count > 1) return null;

        return ChatHeader(page, composer, target) == null ? null : composer;
    }

    private static bool IsComposerLabel(string label)
    {
        string lower = (label ?? "").Trim().ToLowerInvariant();
        if (lower is "type a message" or "message" or "type a message here" or "type message" or
            "செய்தி" or "செய்தியைத் தட்டச்சு செய்யவும்" or "செய்தியை உள்ளிடவும்" or "ஒரு செய்தியைத் தட்டச்சு செய்யவும்")
            return true;
        return lower.StartsWith("type to ", StringComparison.Ordinal) && lower.Length > "type to ".Length;
    }

    // A matching sidebar row, OCR word, search input, or old message is not the active chat header.
    private static ScreenTarget? ChatHeader(ScreenSnapshot page, ScreenTarget composer, WhatsAppRecipient target)
    {
        bool InHeaderArea(ScreenTarget c) =>
            c.Bounds.Top < page.WindowBounds.Top + page.WindowBounds.Height / 3 &&
            c.Bounds.Right > composer.Bounds.Left && c.Bounds.Left < composer.Bounds.Right &&
            MatchesRecipient(c.Label, target);

        return Only(Controls(page).Where(c => c.Role == "Button" && InHeaderArea(c)))
            ?? Only(Controls(page).Where(c => c.Role is "Header" or "Heading" && InHeaderArea(c)))
            ?? Only(Controls(page).Where(c => c.Role == "Text" && InHeaderArea(c)));
    }

    internal static ScreenTarget? SendButton(ScreenSnapshot page, ScreenTarget composer) =>
        Only(Controls(page).Where(c => c.Role == "Button" &&
            c.Label.ToLowerInvariant() is "send" or "அனுப்பு" or "அனுப்பவும்" &&
            c.Bounds.Top < composer.Bounds.Bottom && c.Bounds.Bottom > composer.Bounds.Top &&
            c.Bounds.Left >= composer.Bounds.Right - 8 && c.Bounds.Left <= composer.Bounds.Right + 220));

    internal static bool IsWhatsAppWeb(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.IsDefaultPort && url.UserInfo.Length == 0 && url.Host == "web.whatsapp.com";

    private static async Task<ScreenSnapshot> CaptureAsync(nint hwnd, CancellationToken ct)
    {
        if (GetForegroundWindow() != hwnd) throw UnverifiedChat();
        var page = await Task.Run(() => CaptureWhatsAppUiaSnapshot(hwnd), ct).WaitAsync(TimeSpan.FromMilliseconds(1600), ct).ConfigureAwait(false);
        if (page.IsSensitive)
            throw new InvalidOperationException("WhatsApp window was blocked by screen privacy checks.");
        if (GetForegroundWindow() != hwnd) throw UnverifiedChat();
        return page;
    }

    private static ScreenSnapshot CaptureWhatsAppUiaSnapshot(nint hwnd)
    {
        using var _ = new Dot.Capture.ScreenPicker.PhysicalPixels();
        if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == 0 || pid == (uint)Environment.ProcessId)
            throw UnverifiedChat();
        using var proc = Process.GetProcessById((int)pid);
        string procName = proc.ProcessName;
        string title = UiInspector.ReadWindowTitle(hwnd);
        var winBounds = UiInspector.ReadWindowBounds(hwnd);

        if (!InputDriver.IsWindowSafe(procName, title, () => Dot.Capture.ScreenSafety.IsRegularBrowser(hwnd)))
            return new ScreenSnapshot(hwnd, procName, title, true, winBounds, [], "", [], DateTimeOffset.UtcNow);
        try { if (winBounds.Width > 0 && winBounds.Height > 0) Dot.Capture.ScreenSafety.EnsureAllowed(winBounds); }
        catch (InvalidOperationException)
        {
            return new ScreenSnapshot(hwnd, procName, title, true, winBounds, [], "", [], DateTimeOffset.UtcNow);
        }

        AutomationElement root = AutomationElement.FromHandle(hwnd);
        AutomationElement crawlRoot = root;
        if (!procName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase))
        {
            crawlRoot = ResolveVerifiedWhatsAppDocument(hwnd, root) ?? root;
        }

        var controls = CrawlWhatsAppControls(crawlRoot);
        if (controls.Count == 0 && !procName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase))
        {
            WakeBrowserWebViewOnce(hwnd);
            crawlRoot = ResolveVerifiedWhatsAppDocument(hwnd, root) ?? root;
            controls = CrawlWhatsAppControls(crawlRoot);
        }
        return new ScreenSnapshot(hwnd, procName, title, false, winBounds, controls, "", [], DateTimeOffset.UtcNow);
    }

    private static IReadOnlyList<ScreenTarget> CrawlWhatsAppControls(AutomationElement root)
    {
        var list = new List<ScreenTarget>(96);
        try
        {
            var cond = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Header),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
            var displays = new Dictionary<nint, TargetDisplay>();
            var found = root.FindAll(TreeScope.Descendants, cond);
            foreach (AutomationElement el in found)
            {
                try
                {
                    var info = el.Current;
                    if (info.IsOffscreen || info.IsPassword) continue;
                    var rect = info.BoundingRectangle;
                    string name = (info.Name ?? "").Trim();
                    if (rect.IsEmpty || rect.Width < 4 || rect.Height < 4 || name.Length is 0 or > 260) continue;
                    var bounds = new System.Drawing.Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                    string role = info.ControlType.ProgrammaticName.Replace("ControlType.", "");
                    bool blocked = !info.IsEnabled || ActionPolicy.UnsafeDescriptor(info.AutomationId) ||
                                   ActionPolicy.UnsafeDescriptor(info.HelpText);
                    list.Add(new ScreenTarget(name, role, bounds, "UIA", string.Join(".", el.GetRuntimeId()), blocked)
                    {
                        Display = UiInspector.DisplayFor(bounds, displays)
                    });
                    if (list.Count >= 350) break;
                }
                catch { /* transient DOM change */ }
            }
        }
        catch { /* inaccessible tree */ }
        return list;
    }

    private static AutomationElement? ResolveVerifiedWhatsAppDocument(nint hwnd, AutomationElement root)
    {
        var docs = root.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        AutomationElement? waDoc = null;
        foreach (AutomationElement d in docs)
        {
            string url = "";
            if (d.TryGetCurrentPattern(ValuePattern.Pattern, out var pat) && pat is ValuePattern vp)
                url = (vp.Current.Value ?? "").Trim();
            if (string.IsNullOrEmpty(url) || url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!IsWhatsAppWeb(url))
                return null;
            if (waDoc != null && !Automation.Compare(waDoc, d))
                return null;
            waDoc = d;
        }
        return waDoc;
    }

    private static void WakeBrowserWebViewOnce(nint hwnd)
    {
        const uint wmGetObject = 0x003D;
        const uint smtoAbortIfHung = 0x0002;
        const nint objIdClient = -4;
        SendMessageTimeoutW(hwnd, wmGetObject, 0, objIdClient, smtoAbortIfHung, 40, out _);
        EnumChildWindows(hwnd, (child, _) =>
        {
            var sb = new System.Text.StringBuilder(128);
            if (GetClassNameW(child, sb, sb.Capacity) > 0 &&
                sb.ToString().Contains("RenderWidgetHost", StringComparison.OrdinalIgnoreCase))
                SendMessageTimeoutW(child, wmGetObject, 0, objIdClient, smtoAbortIfHung, 45, out _);
            return true;
        }, 0);
    }

    private static string ReadEditorDraftText(AutomationElement editor, out bool isReadOnly)
    {
        isReadOnly = false;
        if (editor.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern vp)
        {
            isReadOnly = vp.Current.IsReadOnly;
            return vp.Current.Value ?? "";
        }
        if (editor.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
        {
            string text = tp.DocumentRange.GetText(-1) ?? "";
            return text.TrimEnd('\r', '\n');
        }
        isReadOnly = true;
        return "";
    }

    private static bool TryInsertIntoFocusedEditor(AutomationElement sessionRoot, nint hwnd, AutomationElement expectedEditor, string text, CancellationToken ct)
    {
        var focused = AutomationElement.FocusedElement;
        if (focused == null || !InputDriver.SameWindow(hwnd, GetForegroundWindow()))
            return false;
        bool sameOrChild = Automation.Compare(expectedEditor, focused);
        if (!sameOrChild)
        {
            var p = TreeWalker.ControlViewWalker.GetParent(focused);
            if (p != null) sameOrChild = Automation.Compare(expectedEditor, p);
        }
        if (!sameOrChild) return false;
        var res = TextInputService.InsertText(text, hwnd, ct);
        return res.Sent;
    }

    private sealed record Session(uint ProcessId, AutomationElement Root, string? Address);

    private static Session LiveSession(ScreenSnapshot page, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (page.IsSensitive || !InputDriver.SameWindow(page.WindowHandle, GetForegroundWindow()) ||
            GetWindowThreadProcessId(page.WindowHandle, out uint pid) == 0 ||
            InputDriver.IsSelfOrEmptyTarget(page.WindowHandle, (int)pid)) throw UnverifiedChat();
        using var process = Process.GetProcessById((int)pid);
        if (!page.ProcessName.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase)) throw UnverifiedChat();
        InputDriver.EnsureSafeTarget(page.WindowHandle);
        var root = AutomationElement.FromHandle(page.WindowHandle);
        string? address = null;
        // A window title alone cannot authenticate a web page. Scope all lookups to the visible document.
        if (!page.ProcessName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase))
        {
            if (page.ProcessName.ToLowerInvariant() is not ("chrome" or "msedge" or "firefox" or "brave"))
                throw UnverifiedChat();
            root = ResolveVerifiedWhatsAppDocument(page.WindowHandle, root) ?? throw UnverifiedChat();
            if (!root.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
                pattern is not ValuePattern location || !IsWhatsAppWeb(address = location.Current.Value))
                throw UnverifiedChat();
        }
        return new Session(pid, root, address);
    }

    private static void EnsureCurrent(Session session, ScreenSnapshot page, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (session.Root.Current.IsOffscreen || session.Address != null &&
            (!session.Root.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
             pattern is not ValuePattern location || location.Current.Value != session.Address))
            throw UnverifiedChat();
        if (UiInspector.ReadWindowBounds(page.WindowHandle) != page.WindowBounds ||
            UiInspector.ReadWindowTitle(page.WindowHandle) != page.WindowTitle ||
            GetWindowThreadProcessId(page.WindowHandle, out uint pid) == 0 || pid != session.ProcessId ||
            !InputDriver.SameWindow(page.WindowHandle, GetForegroundWindow())) throw UnverifiedChat();
        ct.ThrowIfCancellationRequested();
    }

    private static AutomationElement LiveControl(
        ScreenSnapshot page, ScreenTarget target, CancellationToken ct, WhatsAppRecipient? recipient = null)
    {
        var session = LiveSession(page, ct);
        var selected = ExactElement(session.Root, target);
        if (recipient != null)
        {
            var header = ChatHeader(page, target, recipient) ?? throw UnverifiedChat();
            _ = ExactElement(session.Root, header);
        }
        EnsureCurrent(session, page, ct);
        return selected;
    }

    private static bool StillMatches(AutomationElement element, ScreenTarget target)
    {
        if (target.RuntimeId.Length == 0 || string.Join(".", element.GetRuntimeId()) != target.RuntimeId ||
            !UiInspector.SameDisplay(target))
            return false;
        var info = element.Current;
        var rect = info.BoundingRectangle;
        return info.IsEnabled && !info.IsOffscreen && !info.IsPassword && !rect.IsEmpty &&
            info.Name == target.Label && info.ControlType.ProgrammaticName == "ControlType." + target.Role &&
            (int)rect.X == target.Bounds.X && (int)rect.Y == target.Bounds.Y &&
            (int)rect.Width == target.Bounds.Width && (int)rect.Height == target.Bounds.Height;
    }

    private static AutomationElement ExactElement(AutomationElement root, ScreenTarget target)
    {
        var matches = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, target.Label));
        AutomationElement? selected = null;
        foreach (AutomationElement element in matches)
        {
            if (!StillMatches(element, target)) continue;
            if (selected != null) throw UnverifiedChat();
            selected = element;
        }
        return selected ?? throw UnverifiedChat();
    }

    private static async Task<ScreenSnapshot> SelectChatAsync(
        WhatsAppRecipient target, OverlayWindow? overlay, CancellationToken ct, Action? verifyApproval = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!AppCatalog.FocusAppWindow("WhatsApp") && !TryFocusExistingBrowserWhatsAppTab())
            AppCatalog.Launch("WhatsApp");
        nint hwnd = await WaitForWhatsAppWindowAsync(ct).ConfigureAwait(false);
        var page = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
        for (int w = 0; w < 6 && SearchBox(page) == null && VerifiedComposer(page, target) == null; w++)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            page = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
        }
        if (VerifiedComposer(page, target) != null) return page;

        var results = FindChatRows(page, target);
        if (results.Count == 0)
        {
            if (SearchBox(page) is not { } search) throw UnverifiedChat();
            var searchSession = LiveSession(page, ct);
            var input = ExactElement(searchSession.Root, search);
            string query = target.PhoneDigits.Length > 0 ? "+" + target.PhoneDigits : target.DisplayName;
            if (input.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
                pattern is ValuePattern value)
            {
                if (value.Current.IsReadOnly)
                    throw new InvalidOperationException("Clear the existing WhatsApp search and try again.");
                if (value.Current.Value.Length > 0 && value.Current.Value != query)
                    throw new InvalidOperationException("Clear the existing WhatsApp search and try again.");
                if (!StillMatches(input, search)) throw UnverifiedChat();
                EnsureCurrent(searchSession, page, ct);
                verifyApproval?.Invoke();
                ct.ThrowIfCancellationRequested();
                value.SetValue(query);
            }
            else if (!page.ProcessName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase))
            {
                EnsureCurrent(searchSession, page, ct);
                verifyApproval?.Invoke();
                input.SetFocus();
                await Task.Delay(80, ct).ConfigureAwait(false);
                if (!TryInsertIntoFocusedEditor(searchSession.Root, hwnd, input, query, ct))
                    throw UnverifiedChat();
            }
            else
            {
                throw UnverifiedChat();
            }

            await Task.Delay(700, ct).ConfigureAwait(false);
            page = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
            results = FindChatRows(page, target);
            if (results.Count == 0 && !page.ProcessName.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase) &&
                SearchBox(page) is { } retrySearch)
            {
                var retrySess = LiveSession(page, ct);
                var retryInput = ExactElement(retrySess.Root, retrySearch);
                if (ReadEditorDraftText(retryInput, out _).Length == 0)
                {
                    retryInput.SetFocus();
                    await Task.Delay(80, ct).ConfigureAwait(false);
                    TryInsertIntoFocusedEditor(retrySess.Root, hwnd, retryInput, query, ct);
                }
            }
            for (int w = 0; w < 4 && results.Count == 0; w++)
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
                page = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
                results = FindChatRows(page, target);
            }
        }

        if (results.Count > 1)
            throw new InvalidOperationException("More than one WhatsApp chat matches. Choose the right chat manually or use a full phone number.");
        if (results is not [var row]) throw UnverifiedChat();

        var chatSession = LiveSession(page, ct);
        var contact = ExactElement(chatSession.Root, row);
        _ = overlay?.Dispatcher.BeginInvoke(() =>
        {
            if (!ct.IsCancellationRequested) overlay.ShowTarget(row.Bounds, target.DisplayName);
        });
        if (contact.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            if (!StillMatches(contact, row)) throw UnverifiedChat();
            EnsureCurrent(chatSession, page, ct);
            verifyApproval?.Invoke();
            ct.ThrowIfCancellationRequested();
            ((InvokePattern)invoke).Invoke();
        }
        else if (contact.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
        {
            if (!StillMatches(contact, row)) throw UnverifiedChat();
            EnsureCurrent(chatSession, page, ct);
            verifyApproval?.Invoke();
            ct.ThrowIfCancellationRequested();
            ((SelectionItemPattern)selection).Select();
        }
        else
        {
            if (!StillMatches(contact, row)) throw UnverifiedChat();
            EnsureCurrent(chatSession, page, ct);
            verifyApproval?.Invoke();
            ct.ThrowIfCancellationRequested();
            InputDriver.ClickAt(
                row.Bounds.X + row.Bounds.Width / 2,
                row.Bounds.Y + row.Bounds.Height / 2,
                hwnd, false, false, null, ct);
        }

        await Task.Delay(500, ct).ConfigureAwait(false);
        var chat = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
        if (VerifiedComposer(chat, target) == null) throw UnverifiedChat();
        return chat;
    }

    private static bool TryFocusExistingBrowserWhatsAppTab()
    {
        foreach (string browser in new[] { "Chrome", "Microsoft Edge", "Firefox", "Brave" })
        {
            foreach (var win in AppCatalog.FindMatchingWindows(browser))
            {
                try
                {
                    InputDriver.EnsureSafeTarget(win.Handle);
                    if (BrowserControlService.TrySwitchNamedTab(win.Handle, "WhatsApp") != null)
                        return AppCatalog.FocusWindowHandle(win.Handle);
                }
                catch { /* ignore protected window or missing tab */ }
            }
        }
        return false;
    }

    private static async Task<nint> WaitForWhatsAppWindowAsync(CancellationToken ct)
    {
        for (int attempt = 0; attempt < 24; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (AppCatalog.FocusAppWindow("WhatsApp") || (attempt % 4 == 2 && TryFocusExistingBrowserWhatsAppTab()))
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
                nint fg = GetForegroundWindow();
                if (fg != 0)
                {
                    InputDriver.EnsureSafeTarget(fg);
                    string title = UiInspector.ReadWindowTitle(fg);
                    if (title.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase))
                        return fg;
                }
            }
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Could not open or focus WhatsApp. Open WhatsApp Desktop or web.whatsapp.com and try again.");
    }

    private static string ExtractDigits(string input) =>
        new(input.Where(char.IsDigit).ToArray());

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
