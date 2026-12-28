using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dot.Google;

namespace Dot.Skydive;

internal sealed record SkydiveGoogleStatus(
    bool IsConfigured,
    IReadOnlyList<string> Accounts,
    bool CanReadAny,
    bool CanSendAny,
    bool CanCreateEventsAny,
    string PreferredAccount);

/// <summary>Integrates Dot's Google OAuth setup, Gmail send/read, and Calendar directly into Skydive.</summary>
internal static class SkydiveGoogleBridge
{
    internal static SkydiveGoogleStatus GetStatus(GoogleService google, string preferredAccount = "*")
    {
        var accounts = google.Accounts;
        bool canRead = accounts.Any(google.CanRead);
        bool canSend = accounts.Any(a => google.CanWrite(a, mail: true));
        bool canEvents = accounts.Any(a => google.CanWrite(a, mail: false));
        string effective = string.IsNullOrWhiteSpace(preferredAccount) ? "*" : preferredAccount;
        return new SkydiveGoogleStatus(google.IsConfigured, accounts, canRead, canSend, canEvents, effective);
    }

    internal static string? FindAccount(GoogleService google, string? preferred, Func<string, bool> capability)
    {
        var accounts = google.Accounts;
        if (!string.IsNullOrWhiteSpace(preferred) && preferred != "*" &&
            accounts.Any(a => a.Equals(preferred, StringComparison.OrdinalIgnoreCase)) &&
            capability(preferred))
        {
            return accounts.First(a => a.Equals(preferred, StringComparison.OrdinalIgnoreCase));
        }
        return accounts.FirstOrDefault(capability);
    }

    internal static async Task<bool> SendEmailAsync(
        GoogleService google,
        string? preferredAccount,
        string to,
        string subject,
        string body,
        CancellationToken ct,
        Action? verifyApproval = null)
    {
        string sender = FindAccount(google, preferredAccount, a => google.CanWrite(a, mail: true))
            ?? throw new InvalidOperationException("Sign in with Google inside Skydive with Gmail send access first.");
        if (!string.IsNullOrEmpty(preferredAccount) && preferredAccount != "*" && sender != preferredAccount)
            throw new InvalidOperationException("The approved Gmail sender changed. Review a new draft.");
        string cleanSubject = string.IsNullOrWhiteSpace(subject) ? "Quick note" : subject.Trim();
        var draft = GoogleDraft.Mail(sender, to, cleanSubject, body);
        verifyApproval?.Invoke();
        return await google.SubmitAsync(draft, _ => true, ct, verifyApproval).ConfigureAwait(false);
    }

    internal static async Task<string> ReadAsync(
        GoogleService google,
        string? preferredAccount,
        string action,
        string query,
        CancellationToken ct)
    {
        string account = FindAccount(google, preferredAccount, google.CanRead)
            ?? throw new InvalidOperationException("Sign in with Google inside Skydive with read access first.");
        return await google.ReadAsync(account, action, query, ct).ConfigureAwait(false);
    }

    internal static string BuildGmailWebComposeUrl(string to, string subject, string body)
    {
        string r = Uri.EscapeDataString((to ?? "").Trim());
        string s = Uri.EscapeDataString((subject ?? "").Trim());
        string b = Uri.EscapeDataString(body ?? "");
        return $"https://mail.google.com/mail/?view=cm&fs=1&to={r}&su={s}&body={b}";
    }
}
