using System;
using System.Drawing;
using Dot.Skydive;

internal static class WhatsAppTargetChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("WhatsApp target check failed: " + label);
        }

        var display = new TargetDisplay(1, "fixture", new(0, 0, 1600, 900), 120, 120);
        ScreenTarget Item(string label, string role, int x, int y, int width = 180) =>
            new ScreenTarget(label, role, new Rectangle(x, y, width, 36), "UIA", $"fixture.{x}.{y}") { Display = display };
        static ScreenSnapshot Page(params ScreenTarget[] controls) =>
            new(1, "WhatsApp", "WhatsApp", false, new Rectangle(0, 0, 1000, 800), controls, "", []);

        var name = new WhatsAppRecipient("Sam", "");
        var phone = new WhatsAppRecipient("Sam", "919876543210");
        var row = Item("Sam", "ListItem", 35, 210);
        var second = Item("Sam", "ListItem", 35, 260);
        var number = Item("+91 98765-43210", "ListItem", 35, 260);
        var search = Item("Search or start a new chat", "Edit", 35, 92);
        var header = Item("Sam", "Button", 430, 95);
        var box = Item("Type a message", "Edit", 430, 730, 440);
        var send = Item("Send", "Button", 882, 730, 50);

        Check(WhatsAppBridge.FindChatRows(Page(search, row, header, box), name) is [var match] && match == row,
            "exact chat row only, not chat header");
        Check(WhatsAppBridge.FindChatRows(Page(search, row, second), name).Count == 2, "duplicate names stay ambiguous");
        Check(WhatsAppBridge.FindChatRows(Page(search, row with { Label = "Sam Work" },
            row with { Role = "Edit" }, row with { Source = "OCR" }), name).Count == 0, "no fuzzy match or echoed search text");
        Check(WhatsAppBridge.FindChatRows(Page(search, row, number), phone) is [var byPhone] && byPhone == number,
            "approved number overrides matching display name");
        Check(WhatsAppBridge.FindChatRows(Page(search, number with { Label = "Ref 919876543210" }), phone).Count == 0,
            "digits embedded in arbitrary text do not verify a phone");
        Check(WhatsAppBridge.SearchBox(Page(search, box)) == search &&
            WhatsAppBridge.SearchBox(Page(search, search)) == null, "require one search editor");

        var chat = Page(search, row, header, box, send);
        Check(WhatsAppBridge.VerifiedComposer(chat, name) == box, "verified open conversation");
        Check(WhatsAppBridge.VerifiedComposer(chat, phone) == null, "name alone cannot verify an approved number");
        Check(WhatsAppBridge.VerifiedComposer(Page(header with { Label = number.Label }, box), phone) == box,
            "formatted phone header verifies number");
        Check(WhatsAppBridge.VerifiedComposer(Page(row, box), name) == null, "sidebar match does not prove active chat");
        Check(WhatsAppBridge.VerifiedComposer(Page(header with { Bounds = row.Bounds }, box), name) == null,
            "sidebar button does not prove active chat");
        Check(WhatsAppBridge.VerifiedComposer(Page(header, header, box), name) == null,
            "ambiguous header does not prove active chat");
        Check(WhatsAppBridge.VerifiedComposer(Page(header, box, box), name) == null, "multiple composers are unsafe");
        Check(WhatsAppBridge.VerifiedComposer(chat with { IsSensitive = true }, name) == null, "sensitive window blocked");
        Check(WhatsAppBridge.SendButton(chat, box) == send, "unique send button by composer");
        Check(WhatsAppBridge.SendButton(Page(send with { Label = "Send feedback" }), box) == null &&
            WhatsAppBridge.SendButton(Page(send with { Bounds = header.Bounds }), box) == null &&
            WhatsAppBridge.SendButton(Page(send, send), box) == null, "reject unrelated or ambiguous send buttons");
        Check(WhatsAppBridge.IsWhatsAppWeb("https://web.whatsapp.com/") &&
            !WhatsAppBridge.IsWhatsAppWeb("https://web.whatsapp.com.example.invalid/") &&
            !WhatsAppBridge.IsWhatsAppWeb("http://web.whatsapp.com/") &&
            !WhatsAppBridge.IsWhatsAppWeb("https://web.whatsapp.com@example.invalid/"), "verify Web origin");

        var tamil = new WhatsAppRecipient("நிலா", "");
        var tamilSearch = search with { Label = "அரட்டைகளைத் தேடுங்கள்" };
        var tamilRow = row with { Label = tamil.DisplayName };
        var tamilHeader = header with { Label = tamil.DisplayName };
        var tamilBox = box with { Label = "செய்தியைத் தட்டச்சு செய்யவும்" };
        var tamilSend = send with { Label = "அனுப்பு" };
        var before = Page(tamilSearch, tamilRow, tamilHeader, tamilBox);
        var ready = Page(tamilSearch, tamilRow, tamilHeader, tamilBox, tamilSend);
        Check(WhatsAppBridge.SearchBox(before) == tamilSearch &&
            WhatsAppBridge.FindChatRows(before, tamil) is [var selected] && selected == tamilRow &&
            WhatsAppBridge.VerifiedComposer(before, tamil) == tamilBox &&
            WhatsAppBridge.SameConversation(before, ready, tamil), "stable Tamil chat and editor identity");
        Check(WhatsAppBridge.SendButton(ready, tamilBox) == tamilSend &&
            ActionPolicy.IsDangerousControlLabel(tamilSend.Label), "Tamil Send belongs only to the reviewed send path");
        foreach (var wrong in new[]
        {
            tamilSend with { Label = "" }, tamilSend with { Label = "➤" },
            tamilSend with { Label = "அனுப்பு கருத்து" }, tamilSend with { Source = "OCR" },
            tamilSend with { Role = "Edit" }
        })
            Check(WhatsAppBridge.SendButton(Page(tamilHeader, tamilBox, wrong), tamilBox) == null,
                "unsafe Tamil, icon, role or OCR button rejected");

        foreach (var changed in new[]
        {
            ready with { WindowHandle = 2 }, ready with { ProcessName = "other" },
            ready with { WindowTitle = "other" }, ready with { IsSensitive = true },
            ready with { WindowBounds = new Rectangle(1, 1, 999, 799) },
            Page(tamilHeader with { Label = "நிலா வேலை" }, tamilBox),
            Page(tamilHeader with { RuntimeId = "replacement" }, tamilBox),
            Page(tamilHeader with { Display = display with { Monitor = 2 } }, tamilBox),
            Page(tamilHeader, tamilBox with { RuntimeId = "new" }),
            Page(tamilHeader, tamilBox with { Display = display with { DpiX = 144, DpiY = 144 } }),
            Page(tamilHeader, tamilBox with { Display = null }),
            Page(tamilHeader, tamilBox with { Role = "Document" }),
            Page(tamilHeader, tamilBox with { Label = "செய்தி" }),
            Page(tamilHeader, tamilBox, tamilRow, second with { Label = tamil.DisplayName })
        })
            Check(!WhatsAppBridge.SameConversation(before, changed, tamil), "changed conversation requires review");

        const string message = "வணக்கம்\nMeet at 5";
        Check(WhatsAppBridge.MatchesDraft(message, message, false), "exact bilingual draft");
        foreach (var altered in new string?[] { null, "", message + " ", message.ToLowerInvariant(),
            message.Replace("\n", "\r\n"), message + "\u200B", "வணக்கம்\nMeet at 6" })
            Check(!WhatsAppBridge.MatchesDraft(message, altered, false), "draft text changed");
        Check(!WhatsAppBridge.MatchesDraft(message, message, true) &&
            !WhatsAppBridge.MatchesDraft(" ", " ", false), "no read-only or empty draft");

        var sendAction = new SkydiveAction(SkydiveIntent.WhatsAppSend,
            Recipient: tamil.DisplayName, Destination: tamil, Body: message);
        var approval = ApprovalStamp.Create(sendAction);
        ActionPolicy.ValidateApproval(sendAction, approval);
        foreach (var changed in new[] { sendAction with { Body = message + " " },
            sendAction with { Destination = tamil with { PhoneDigits = "15550199" } },
            sendAction with { Recipient = "நிலா வேலை" } })
        {
            bool denied = false;
            try { ActionPolicy.ValidateApproval(changed, approval); }
            catch (InvalidOperationException) { denied = true; }
            Check(denied, "changed bilingual payload or destination cannot inherit approval");
        }
        Console.WriteLine("PASS synthetic WhatsApp Tamil labels, display and chat identity, exact draft and approval");

        // WhatsApp Web (Chrome) UIA patterns: spaced contact titles, Type to <Name>, Heading headers, nested card rows
        var webRecipient = new WhatsAppRecipient("VidhyaDharanesh", "");
        var webSearch = Item("Search input textbox", "Edit", 35, 92);
        var webOuterCard = Item("Vidhya Dharanesh\nToday", "Group", 34, 208, 220);
        var webInnerRow = Item("Vidhya Dharanesh\nToday", "ListItem", 36, 210, 216);
        var webHeader = Item("Vidhya Dharanesh\nclick here for contact info", "Heading", 430, 95);
        var webComposer = Item("Type to VidhyaDharanesh", "Edit", 430, 730, 440);
        var webPage = Page(webSearch, webOuterCard, webInnerRow, webHeader, webComposer, send);

        Check(WhatsAppBridge.SearchBox(webPage) == webSearch, "WhatsApp Web search input textbox matched");
        Check(WhatsAppBridge.FindChatRows(webPage, webRecipient).Count == 1,
            "WhatsApp Web nested outer/inner chat row deduplicates and matches spaced name");
        Check(WhatsAppBridge.VerifiedComposer(webPage, webRecipient) == webComposer,
            "WhatsApp Web 'Type to <Name>' composer verifies recipient");
        Check(WhatsAppBridge.VerifiedComposer(
            Page(webSearch, webHeader with { Role = "Header" }, webComposer), webRecipient) == webComposer,
            "WhatsApp Web Header role verifies recipient");
        Check(WhatsAppBridge.SameConversation(webPage,
            Page(webSearch, webOuterCard, webInnerRow, webHeader, webComposer, send),
            webRecipient),
            "WhatsApp Web conversation stays verified across identical WebView snapshots");
        Check(!WhatsAppBridge.SameConversation(webPage,
            Page(webSearch, webHeader with { Role = "Text", Label = "Vidhya Dharanesh" }, webComposer),
            webRecipient),
            "WhatsApp Web rejects mutated header Role or Label between checks");
        Check(!WhatsAppBridge.SameConversation(webPage,
            Page(webSearch, header with { Label = "VidhyaOther" }, box with { Label = "Type to VidhyaOther" }),
            webRecipient),
            "WhatsApp Web rejects switched contact despite similar prefix");
        Check(WhatsAppBridge.FindChatRows(Page(row with { Label = "Sam Work" }), name).Count == 0,
            "prefix-only different name still rejected");

        Console.WriteLine("PASS synthetic WhatsApp Web Chrome UIA search, dedup rows, header and composer checks");
    }
}
