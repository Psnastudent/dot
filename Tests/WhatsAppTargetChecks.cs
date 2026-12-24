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

        static ScreenTarget Item(string label, string role, int x, int y, int width = 180) =>
            new(label, role, new Rectangle(x, y, width, 36), "UIA");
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
    }
}
