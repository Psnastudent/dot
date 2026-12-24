using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dot.WebTools;

// A review belongs to one frozen request. The UI compares it with the inputs again
// at confirmation. No local chat, screen, memory, account or key is passed here.
internal abstract record WebAction(string ConfirmText)
{
    internal abstract string Review { get; }

    protected static string Clean(string raw, int limit, string error, bool multiline = false)
    {
        var value = raw.Trim();
        if (value.Length == 0 || value.Length > limit ||
            value.Any(c => (char.IsControl(c) && !(multiline && c is '\r' or '\n' or '\t')) ||
                char.GetUnicodeCategory(c) == UnicodeCategory.Format && c is not '\u200C' and not '\u200D'))
            throw new ArgumentException(error);
        return value;
    }
}

internal sealed record Research : WebAction
{
    internal string Topic { get; }
    internal Research(string topic) : base("Run research") =>
        Topic = Clean(topic, 160, "Enter one public topic of up to 160 characters.");
    internal override string Review => $"Send this topic to Wikipedia (en.wikipedia.org) and Crossref (api.crossref.org) for background and publications?\n\n{Topic}\n\nThe report is assembled on this PC. It stays in Dot until you leave or save a copy.";
}

internal sealed record WhatsApp : WebAction
{
    internal string Number { get; }
    internal string Message { get; }
    internal Uri Address { get; }
    internal WhatsApp(string number, string message) : base("Open draft")
    {
        string digits = Regex.Replace(number.Trim(), @"[ ()-]", "");
        Number = digits.StartsWith('+') ? digits[1..] : digits;
        if (!Regex.IsMatch(Number, @"\A[1-9][0-9]{6,14}\z"))
            throw new ArgumentException("Use a full phone number with country code, e.g. +91 followed by 10 digits.");
        Message = Clean(message, 800, "Enter a message of up to 800 characters.", true);
        Address = new Uri("https://wa.me/" + Number + "?text=" + Uri.EscapeDataString(Message));
        if (Address.AbsoluteUri.Length > 1900)
            throw new ArgumentException("Shorten this message so it fits in a WhatsApp link.");
    }
    internal override string Review => $"Open wa.me in your default browser? WhatsApp and the browser will receive this number and message. They may appear in browser history and screen shares.\n\nTo  +{Number}\n\n{Message}\n\nCheck the recipient and tap Send in WhatsApp yourself.";
}

internal enum Extract { Text, Headings, Links }

internal sealed record BrowserRun : WebAction
{
    internal Uri Start { get; }
    internal string Steps { get; }
    internal Extract Output { get; }
    internal string[] Labels => Steps.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    internal BrowserRun(string address, string steps, Extract output) : base("Run browser")
    {
        string input = Clean(address, 1500, "Enter a public https:// page.");
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || !Allowed(uri))
            throw new ArgumentException("Enter a public https:// page without credentials, fragments or custom ports.");
        Start = uri;
        var labels = steps.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length > 3) throw new ArgumentException("Use up to three links, one per line.");
        Steps = string.Join('\n', labels.Select(t => Clean(t, 120, "Use visible link text up to 120 characters.")));
        Output = Enum.IsDefined(output) ? output : throw new ArgumentException("Choose what to extract.");
    }

    static bool Allowed(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.HostNameType == UriHostNameType.Dns &&
        uri.Host.Contains('.') && !uri.Host.EndsWith('.') && !uri.IsLoopback &&
        !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    internal Uri Resolve(Uri page, string href)
    {
        if (!Uri.TryCreate(page, href, out var next) || !Allowed(next) || next.IdnHost != Start.IdnHost || next == page)
            throw new InvalidOperationException("This link does not lead to a new HTTPS page on the approved site.");
        return next;
    }

    internal override string Review =>
        $"Read public pages on {Start.IdnHost} using an isolated Edge session? Only this site receives page requests.\n\n1. Open {Start.AbsoluteUri}\n" +
        string.Concat(Labels.Select((label, i) => $"{i + 2}. Follow the link “{label}” on the same site\n")) +
        $"{Labels.Length + 2}. Collect {Output.ToString().ToLowerInvariant()} from the final page\n\nPage scripts, forms, downloads and sign-in are off. Avoid private links and links that perform actions.";
}
