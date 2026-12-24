using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace Dot.Google;

/// <summary>Offline integration checks. Only synthetic data and a temporary IPv4 loopback listener.</summary>
public static class GoogleChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Google check failed: " + message);
    }

    private static async Task RejectedAsync(Func<Task> action, string expected)
    {
        try { await action(); }
        catch (InvalidOperationException ex) when (ex.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new Exception("Expected error containing " + expected);
    }

    private static async Task CancelledAsync(Task pending)
    {
        try { await pending; }
        catch (OperationCanceledException) { return; }
        throw new Exception("Expected Google cancellation.");
    }

    public static async Task RunAsync()
    {
        var dir = Directory.CreateTempSubdirectory("dot-google-check-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            var fake = new FakeGoogle();
            using var http = new HttpClient(fake);
            string launched = "";
            var secrets = new FakeSecretStore();
            var service = new GoogleService(dir.FullName, http, url => launched = url, secrets);
            Check(!service.IsConfigured && service.Accounts.Count == 0, "fresh account state");
            var json = Path.Combine(dir.FullName, "desktop.json");
            File.WriteAllText(json, """{"web":{}}""");
            await RejectedAsync(() => { service.ImportClient(json); return Task.CompletedTask; }, "Desktop");
            const string client = """
                {"installed":{"client_id":"sample.apps.googleusercontent.com","client_secret":"sample-secret",
                "auth_uri":"https://ignored.invalid/","token_uri":"https://ignored.invalid/"}}
                """;
            File.WriteAllText(json, client);
            service.ImportClient(json);
            Check(service.IsConfigured, "desktop client imported");

            foreach (string invalid in new[] { "not an email", "Name <a@example.test>", "a@localhost", "a@example.test\r\nb@example.test" })
                await RejectedAsync(() => service.ConnectAsync(false, false, false, ct, invalid), "email");
            Check(launched == "" && fake.Calls == 0, "invalid address stays on this PC");

            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var waiting = service.ConnectAsync(false, stop.Token);
                Check(launched.Length != 0, "browser requested");
                stop.Cancel();
                await CancelledAsync(waiting);
                launched = "";
                await CancelledAsync(service.ConnectAsync(stop.Token));
                Check(launched == "" && service.Accounts.Count == 0 && fake.Calls == 0,
                    "cancelled sign-in sends no Google requests or new browser launch");
            }

            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            async Task<string> ConnectAsync(string account, bool denied = false, bool readServices = true, string? hint = null)
            {
                launched = "";
                var connecting = service.ConnectAsync(readServices, false, false, ct, hint);
                var url = new Uri(launched);
                Check(url.GetLeftPart(UriPartial.Path) == "https://accounts.google.com/o/oauth2/v2/auth", "fixed OAuth origin");
                var query = HttpUtility.ParseQueryString(url.Query);
                var redirect = new Uri(query["redirect_uri"]!);
                Check(redirect.Scheme == "http" && redirect.Host == "127.0.0.1" && redirect.Port > 0, "loopback only");
                Check(query["code_challenge_method"] == "S256" && query["access_type"] == (readServices ? "offline" : "online"),
                    "PKCE and requested access type");
                bool choose = string.IsNullOrWhiteSpace(hint);
                Check(query["prompt"] == (choose ? "select_account consent" : "consent"), "consent and account choice");
                Check(query["login_hint"] == (choose ? null : hint!.Trim()), "optional email hint survives URL encoding");
                Check(readServices ? query["scope"]!.Contains("gmail.readonly") : query["scope"] == "openid email",
                    "only requested scopes");
                Check(!launched.Contains("sample-secret") && query["state"]?.Length >= 43, "state and secret");
                fake.Challenge = query["code_challenge"]!;
                fake.Redirect = redirect.AbsoluteUri;
                fake.Scopes = query["scope"]!;
                using var stray = await browser.GetAsync(redirect + "?code=ignored&state=wrong", ct);
                Check(stray.StatusCode == HttpStatusCode.BadRequest, "unmatched state rejected");
                string result = denied ? "error=access_denied" : "code=" + account;
                using var callback = await browser.GetAsync(redirect + "?" + result + "&state=" + query["state"], ct);
                Check(callback.IsSuccessStatusCode, "matched redirect");
                return await connecting;
            }

            await RejectedAsync(() => ConnectAsync("alice", true), "declined");
            Check(service.Accounts.Count == 0, "denied consent created no account");
            Check(!service.CanRead("unknown@example.test"), "unknown account cannot read");
            var alice = await ConnectAsync("alice", readServices: false, hint: "  ALICE@example.test ");
            Check(!service.CanRead(alice) && service.Accounts.SequenceEqual([alice]), "login only without offline token");
            int calls = fake.Calls;
            await RejectedAsync(() => service.ReadAsync(alice, "briefing", "", ct), "grant");
            var loginOnly = new GoogleService(dir.FullName, http, _ => throw new Exception("Unexpected browser"), secrets);
            Check(loginOnly.Accounts.SequenceEqual([alice]) && !loginOnly.CanRead(alice), "login-only restore");
            await RejectedAsync(() => loginOnly.ReadAsync(alice, "gmail", "", ct), "grant");
            Check(fake.Calls == calls, "identity-only reads never contact Google");
            await RejectedAsync(() => ConnectAsync("alice", denied: true), "declined");
            Check(!service.CanRead(alice), "declined upgrade preserves identity-only mode");
            Check(await ConnectAsync("alice") == alice && service.CanRead(alice.ToUpperInvariant()), "explicit read upgrade");
            await RejectedAsync(() => ConnectAsync("alice", readServices: false, hint: "other+test@example.test"), "different");
            Check(service.CanRead(alice) && service.Accounts.SequenceEqual([alice]) &&
                secrets.Values.Values.Contains("refresh-alice"), "different Google account cannot replace grants");
            var bob = await ConnectAsync("bob", hint: "   ");
            Check(service.Accounts.SequenceEqual([alice, bob]) && alice != bob, "multiple accounts");
            var protectedData = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir.FullName, "google.dat")));
            Check(!new[] { "sample-secret", "refresh-alice", "access-alice", alice }.Any(protectedData.Contains), "protected credentials");
            File.WriteAllText(json, client.Replace("sample.apps", "changed.apps"));
            await RejectedAsync(() => { service.ImportClient(json); return Task.CompletedTask; }, "Disconnect");

            var overview = await service.ReadAsync(alice, "briefing", "", ct);
            Check(new[] { "Launch", "Planning", "Invoice", "Send notes" }.All(overview.Contains), "four-service briefing");
            Check(fake.RefreshCount == 0, "fresh tokens reused");
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                fake.Pause = true;
                var pending = service.ReadAsync(alice, "gmail", "", stop.Token);
                stop.Cancel();
                await CancelledAsync(pending);
                fake.Pause = false;
                calls = fake.Calls;
                await CancelledAsync(service.ReadAsync(alice, "tasks", "", stop.Token));
                Check(fake.Calls == calls, "cancelled reads never start new requests");
            }
            await RejectedAsync(() => service.ReadAsync(bob, "gmail", "", ct), "grant");
            var partial = await service.ReadAsync(bob, "briefing", "", ct);
            Check(partial.Contains("Invoice") && !partial.Contains("Launch"), "limited consent");
            var reopened = new GoogleService(dir.FullName, http, _ => throw new Exception("Unexpected browser"), secrets);
            Check(reopened.Accounts.Count == 2, "DPAPI restore");
            await reopened.ReadAsync(alice.ToUpperInvariant(), "gmail", "from:a+b@example.test", ct);
            await reopened.ReadAsync(alice, "drive", "Ann's", ct);
            Check(fake.RefreshCount == 1 && fake.MailSearch && fake.DriveSearch, "one refresh and encoded queries");
            reopened.Disconnect(alice);
            await RejectedAsync(() => reopened.ReadAsync(alice, "calendar", "", ct), "Connect");
            Check(new GoogleService(dir.FullName, secrets).Accounts.SequenceEqual([bob]), "local disconnect survives restart");

            service = new GoogleService(dir.FullName, http, url => launched = url, secrets);
            Check(service.CanRead(bob), "partial permission survives restart");
            fake.ReplayGrant = true;
            await ConnectAsync("bob", readServices: false);
            calls = fake.Calls;
            Check(!service.CanRead(bob) && !new GoogleService(dir.FullName, secrets).CanRead(bob), "identity-only sign-in drops previous grants");
            Check(secrets.Values.Values.SequenceEqual(["sample-secret"]), "no refresh credentials after downgrade or disconnect");
            await RejectedAsync(() => service.ReadAsync(bob, "drive", "", ct), "grant");
            Check(fake.Calls == calls, "old read grants cannot be reused");
        }
        finally { dir.Delete(recursive: true); }
    }

    private sealed class FakeGoogle : HttpMessageHandler
    {
        public string Challenge = "", Redirect = "", Scopes = "";
        public int RefreshCount, Calls;
        public bool MailSearch, DriveSearch, Pause, ReplayGrant;

        private static HttpResponseMessage Json(object value) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (Pause) await Task.Delay(Timeout.Infinite, ct);
            var uri = request.RequestUri!;
            var query = HttpUtility.ParseQueryString(uri.Query);
            Check(uri.Scheme == "https" && !uri.Query.Contains("access-"), "HTTPS without token in URL");
            if (request.Method == HttpMethod.Post)
            {
                Check(uri.AbsoluteUri == "https://oauth2.googleapis.com/token", "only OAuth token POST allowed");
                var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(ct));
                if (form["grant_type"] == "refresh_token")
                {
                    Check(form["refresh_token"] == "refresh-alice", "correct account token");
                    RefreshCount++;
                    return Json(new { access_token = "access-alice", expires_in = 3600 });
                }
                var expected = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!)))
                    .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                Check(expected == Challenge && form["redirect_uri"] == Redirect, "verifier and redirect");
                var name = form["code"];
                if (Scopes == "openid email" && !ReplayGrant)
                    return Json(new { access_token = "access-" + name, expires_in = 3600, scope = Scopes });
                string scope = name == "bob" ? "openid email https://www.googleapis.com/auth/drive.metadata.readonly" : Scopes;
                return Json(new { access_token = "access-" + name, refresh_token = "refresh-" + name, expires_in = 3600, scope });
            }
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization?.Scheme == "Bearer", "authenticated GET");
            var user = request.Headers.Authorization!.Parameter!.Split('-')[1];
            switch (uri.Host + uri.AbsolutePath)
            {
                case "openidconnect.googleapis.com/v1/userinfo":
                    return Json(new { sub = user, email = user + "@example.test", email_verified = true });
                case "gmail.googleapis.com/gmail/v1/users/me/messages":
                    MailSearch |= query["q"] == "from:a+b@example.test";
                    return Json(new { messages = new[] { new { id = "item" } } });
                case "gmail.googleapis.com/gmail/v1/users/me/messages/item":
                    Check(query["format"] == "metadata", "headers only");
                    return Json(new { payload = new { headers = new[] { new { name = "Subject", value = "Launch" } } } });
                case "www.googleapis.com/calendar/v3/calendars/primary/events":
                    Check(query["timeMin"] != null && query["timeMax"] != null, "bounded calendar");
                    return Json(new { items = new[] { new { summary = "Planning", start = new { date = "2026-12-14" } } } });
                case "www.googleapis.com/drive/v3/files":
                    DriveSearch |= query["q"]!.EndsWith(@"name contains 'Ann\'s'", StringComparison.Ordinal);
                    return Json(new { files = new[] { new { name = "Invoice" } } });
                case "tasks.googleapis.com/tasks/v1/users/@me/lists":
                    return Json(new { items = new[] { new { id = "a", title = "Work" } } });
                case "tasks.googleapis.com/tasks/v1/lists/a/tasks":
                    Check(query["showCompleted"] == "false", "open tasks only");
                    return Json(new { items = new[] { new { title = "Send notes" } } });
                default: throw new Exception("Unexpected Google route");
            }
        }
    }
}
