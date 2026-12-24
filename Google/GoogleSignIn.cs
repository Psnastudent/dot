using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace Dot.Google;

internal static class GoogleSignIn
{
    internal sealed record Grant(string Code, string Verifier, string Redirect);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static string? EmailHint(string? input) =>
        string.IsNullOrWhiteSpace(input) ? null : GoogleDraft.Address(input);

    internal static async Task<Grant> AuthorizeAsync(string client, string scopes, string? emailHint, Action<string> launch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        listener.Start();
        string host = listener.LocalEndpoint.ToString()!;
        string redirect = $"http://{host}/";
        string state = Base64Url(RandomNumberGenerator.GetBytes(32));
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = client,
            ["redirect_uri"] = redirect,
            ["response_type"] = "code",
            ["access_type"] = scopes.Length == 0 ? "online" : "offline",
            ["scope"] = scopes.Length == 0 ? "openid email" : "openid email " + scopes,
            ["prompt"] = emailHint == null ? "select_account consent" : "consent",
            ["state"] = state,
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256"
        };
        if (emailHint != null) fields["login_hint"] = emailHint;
        var query = string.Join('&', fields.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
        ct.ThrowIfCancellationRequested();
        try { launch("https://accounts.google.com/o/oauth2/v2/auth?" + query); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException("Couldn't open the default browser. Check browser settings and try again.");
        }

        while (true)
        {
            using var browser = await listener.AcceptTcpClientAsync(ct);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
            request.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var stream = browser.GetStream();
                var target = await ReadTargetAsync(stream, host, request.Token);
                var args = HttpUtility.ParseQueryString(target);
                bool valid = args["state"] == state;
                string response = valid ? "200 OK" : "400 Bad Request";
                string message = valid ? "Return to Dot to finish signing in. You can close this tab." : "Unrecognized request.";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {response}\r\nContent-Type: text/plain; charset=utf-8\r\n" +
                    "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n" +
                    $"Connection: close\r\nContent-Length: {message.Length}\r\n\r\n{message}"), request.Token);
                if (!valid) continue;
                if (args["error"] != null || args["code"] is not { Length: > 0 } code)
                    throw new InvalidOperationException("Google sign-in was declined or cancelled. No account was added.");
                return new Grant(code, verifier, redirect);
            }
            // Ignore stray favicon requests, browser preconnections and closed tabs.
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (System.IO.IOException) { }
        }
    }

    private static async Task<string> ReadTargetAsync(NetworkStream stream, string host, CancellationToken ct)
    {
        byte[] buffer = new byte[32768];
        int count = 0;
        while (count < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(count), ct);
            if (read == 0) break;
            count += read;
            int end = buffer.AsSpan(0, count).IndexOf("\r\n\r\n"u8);
            if (end < 0) continue;
            var headers = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
            var line = headers[0].Split(' ');
            if (line is ["GET", var target, "HTTP/1.1"] && target.StartsWith("/?", StringComparison.Ordinal)
                && headers.Skip(1).Any(h => h.Equals("Host: " + host, StringComparison.OrdinalIgnoreCase)))
                return target[2..];
            break;
        }
        return "";
    }
}
