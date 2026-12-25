using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Google;

public sealed partial class GoogleService
{
    // Session identity only. ConnectAsync would replace an existing account's service grants.
    internal async Task<string> VerifyDeviceAsync(string? emailHint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hint = GoogleSignIn.EmailHint(emailHint);
        if (hint != null) RequireGmailAddress(hint);
        Client client;
        lock (_gate) client = _vault?.Client ?? throw new InvalidOperationException("Import a Google Desktop app JSON first.");
        if (string.IsNullOrWhiteSpace(_secrets.Read(client.SecretId)))
            throw new InvalidOperationException("The stored Google client is missing. Import your Desktop client JSON again.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        try
        {
            var grant = await GoogleSignIn.AuthorizeAsync(client.Id, "", hint, _openBrowser, timeout.Token);
            var token = await ExchangeAsync(client, new()
            {
                ["grant_type"] = "authorization_code", ["code"] = grant.Code,
                ["code_verifier"] = grant.Verifier, ["redirect_uri"] = grant.Redirect
            }, null, timeout.Token, requireOffline: false);
            var profile = await GetAsync("https://openidconnect.googleapis.com/v1/userinfo", token.Access, timeout.Token);
            string email = Field(profile, "email");
            if (string.IsNullOrWhiteSpace(Field(profile, "sub")) ||
                !profile.TryGetProperty("email_verified", out var verified) || verified.ValueKind != JsonValueKind.True)
                throw new InvalidOperationException("Google could not verify your email. Sign in with a Gmail account.");
            RequireGmailAddress(email);
            if (hint != null && !email.Equals(hint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Google verified a different email. Use your primary Gmail address or choose an account.");
            lock (_gate)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (_vault?.Client != client) throw new InvalidOperationException("The OAuth client changed. Sign in again.");
                return email;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Google sign-in timed out. Sign in again.");
        }
    }

    private static void RequireGmailAddress(string email)
    {
        int at = email.IndexOf('@');
        if (at is > 0 and <= 64 &&
            (email[(at + 1)..].Equals("gmail.com", StringComparison.OrdinalIgnoreCase) ||
             email[(at + 1)..].Equals("googlemail.com", StringComparison.OrdinalIgnoreCase)))
        {
            var name = email[..at];
            if (name[0] != '.' && name[^1] != '.' && !name.Contains("..") &&
                name.All(c => char.IsAsciiLetterOrDigit(c) || c == '.')) return;
        }
        throw new InvalidOperationException("Use your primary @gmail.com or @googlemail.com address.");
    }
}
