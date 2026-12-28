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
        if (!editor.TryGetCurrentPattern(ValuePattern.Pattern, out var editorPattern) ||
            editorPattern is not ValuePattern value || value.Current.IsReadOnly)
            throw new InvalidOperationException("I couldn't verify an empty WhatsApp message box. Review the chat and any existing draft manually.");

        // Set a specific accessible editor. Never paste, inject Enter, or put a private draft in a URL.
        if (!StillMatches(editor, composer) || !StillMatches(recipient, header) || value.Current.Value.Length > 0)
            throw UnverifiedChat();
        EnsureCurrent(session, page, ct);
        verifyApproval();
        ct.ThrowIfCancellationRequested();
        value.SetValue(message);
        await Task.Delay(350, ct).ConfigureAwait(false);

        var ready = await CaptureAsync(page.WindowHandle, ct).ConfigureAwait(false);
        const string review = "I couldn't verify the WhatsApp draft and Send button. Check the recipient and draft in WhatsApp before sending manually.";
        if (!SameConversation(page, ready, target) || VerifiedComposer(ready, target) is not { } active ||
            ChatHeader(ready, active, target) is not { } currentHeader || SendButton(ready, active) is not { } button)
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
            !Automation.Compare(recipient, currentRecipient) ||
            !current.TryGetCurrentPattern(ValuePattern.Pattern, out var currentPattern) ||
            currentPattern is not ValuePattern draft)
            throw new InvalidOperationException(review);

        if (!StillMatches(send, button) || !StillMatches(current, active) ||
            !StillMatches(currentRecipient, currentHeader))
            throw new InvalidOperationException(review);
        EnsureCurrent(final, ready, ct);
        // UIA reads may block. Recheck the exact draft and approval after them,
        // leaving no waits between the final authorization and invocation.
        if (!MatchesDraft(message, draft.Current.Value, draft.Current.IsReadOnly) ||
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
        string name = label.Trim();
        return target.PhoneDigits.Length > 0
            ? Regex.IsMatch(name, @"^\+?[0-9 ()-]+$") && ExtractDigits(name) == target.PhoneDigits
            : name.Length > 0 && name.Equals(target.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<ScreenTarget> Controls(ScreenSnapshot page) =>
        page.IsSensitive ? [] : page.Controls.Where(c => c.Source == "UIA" && c.Bounds.Width > 1 &&
            c.Bounds.Height > 1 && page.WindowBounds.Contains(c.Bounds));

    private static ScreenTarget? Only(IEnumerable<ScreenTarget> matches) =>
        matches.Take(2).ToArray() is [var single] ? single : null;

    internal static ScreenTarget? SearchBox(ScreenSnapshot page) =>
        Only(Controls(page).Where(c => c.Role is "Edit" or "Document" &&
            c.Label.ToLowerInvariant() is "search or start a new chat" or "search chats" or "search" or
                "தேடு" or "தேடுக" or "அரட்டைகளைத் தேடுங்கள்" or "தேடுங்கள் அல்லது புதிய அரட்டையைத் தொடங்குங்கள்"));

    internal static IReadOnlyList<ScreenTarget> FindChatRows(ScreenSnapshot page, WhatsAppRecipient target)
    {
        var search = SearchBox(page);
        return Controls(page).Where(c => MatchesRecipient(c.Label, target) &&
            (c.Role == "ListItem" || c.Role == "Button" && search != null) &&
            (search == null || c.Bounds.Top >= search.Bounds.Bottom &&
             c.Bounds.Left < search.Bounds.Right && c.Bounds.Right > search.Bounds.Left)).ToArray();
    }

    internal static ScreenTarget? VerifiedComposer(ScreenSnapshot page, WhatsAppRecipient target)
    {
        var composer = Only(Controls(page).Where(c => c.Role is "Edit" or "Document" &&
            c.Label.ToLowerInvariant() is "type a message" or "message" or "type a message here" or
                "செய்தி" or "செய்தியைத் தட்டச்சு செய்யவும்" or "செய்தியை உள்ளிடவும்" or "ஒரு செய்தியைத் தட்டச்சு செய்யவும்" &&
            c.Bounds.Top >= page.WindowBounds.Top + page.WindowBounds.Height / 2));
        if (composer == null || FindChatRows(page, target).Count > 1) return null;

        return ChatHeader(page, composer, target) == null ? null : composer;
    }

    // A matching sidebar row, OCR word, search input, or old message is not the active chat header.
    private static ScreenTarget? ChatHeader(ScreenSnapshot page, ScreenTarget composer, WhatsAppRecipient target) =>
        Only(Controls(page).Where(c => c.Role == "Button" &&
            c.Bounds.Top < page.WindowBounds.Top + page.WindowBounds.Height / 3 &&
            c.Bounds.Right > composer.Bounds.Left && c.Bounds.Left < composer.Bounds.Right &&
            MatchesRecipient(c.Label, target)));

    internal static ScreenTarget? SendButton(ScreenSnapshot page, ScreenTarget composer) =>
        Only(Controls(page).Where(c => c.Role == "Button" &&
            c.Label.ToLowerInvariant() is "send" or "அனுப்பு" or "அனுப்பவும்" &&
            c.Bounds.Top < composer.Bounds.Bottom && c.Bounds.Bottom > composer.Bounds.Top &&
            c.Bounds.Left >= composer.Bounds.Right - 5 && c.Bounds.Left <= composer.Bounds.Right + 160));

    internal static bool IsWhatsAppWeb(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.IsDefaultPort && url.UserInfo.Length == 0 && url.Host == "web.whatsapp.com";

    private static async Task<ScreenSnapshot> CaptureAsync(nint hwnd, CancellationToken ct)
    {
        if (GetForegroundWindow() != hwnd) throw UnverifiedChat();
        var page = await UiInspector.CaptureAsync(hwnd, ct).ConfigureAwait(false);
        if (page.IsSensitive)
            throw new InvalidOperationException("WhatsApp window was blocked by screen privacy checks.");
        if (GetForegroundWindow() != hwnd) throw UnverifiedChat();
        return page;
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
            var documents = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            if (documents.Count != 1) throw UnverifiedChat();
            root = documents[0];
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
        if (!AppCatalog.FocusAppWindow("WhatsApp")) AppCatalog.Launch("WhatsApp");
        nint hwnd = await WaitForWhatsAppWindowAsync(ct).ConfigureAwait(false);
        var page = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
        if (VerifiedComposer(page, target) != null) return page;

        var results = FindChatRows(page, target);
        if (results.Count == 0)
        {
            if (SearchBox(page) is not { } search) throw UnverifiedChat();
            var searchSession = LiveSession(page, ct);
            var input = ExactElement(searchSession.Root, search);
            if (!input.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
                pattern is not ValuePattern value || value.Current.IsReadOnly)
                throw UnverifiedChat();
            string query = target.PhoneDigits.Length > 0 ? "+" + target.PhoneDigits : target.DisplayName;
            if (value.Current.Value.Length > 0 && value.Current.Value != query)
                throw new InvalidOperationException("Clear the existing WhatsApp search and try again.");
            if (!StillMatches(input, search)) throw UnverifiedChat();
            EnsureCurrent(searchSession, page, ct);
            verifyApproval?.Invoke();
            ct.ThrowIfCancellationRequested();
            value.SetValue(query);
            await Task.Delay(900, ct).ConfigureAwait(false);
            page = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
            results = FindChatRows(page, target);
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
        else throw UnverifiedChat();

        await Task.Delay(500, ct).ConfigureAwait(false);
        var chat = await CaptureAsync(hwnd, ct).ConfigureAwait(false);
        if (VerifiedComposer(chat, target) == null) throw UnverifiedChat();
        return chat;
    }

    private static async Task<nint> WaitForWhatsAppWindowAsync(CancellationToken ct)
    {
        for (int attempt = 0; attempt < 12; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (AppCatalog.FocusAppWindow("WhatsApp"))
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

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
