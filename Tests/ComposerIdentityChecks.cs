using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace Dot.Google;

internal static class ComposerIdentityChecks
{
    internal static void Run() => Task.Run(RunAsync).GetAwaiter().GetResult();

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Composer identity check failed: " + reason);
    }

    static async Task Reject(Task attempt)
    {
        try { await attempt; }
        catch (InvalidOperationException) { return; }
        throw new Exception("Composer accepted an invalid Google identity.");
    }

    static async Task RunAsync()
    {
        var folder = Directory.CreateTempSubdirectory("DotIdentity");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            var fake = new FakeIdentity();
            using var http = new HttpClient(fake);
            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            var secrets = new FakeSecretStore();
            string launched = "";
            var service = new GoogleService(folder.FullName, http, url => launched = url, secrets);
            await Reject(service.VerifyDeviceAsync(null, ct));
            Check(launched == "" && fake.Calls == 0, "missing setup stays local");
            var path = Path.Combine(folder.FullName, "client.json");
            File.WriteAllText(path, """{"installed":{"client_id":"app.apps.googleusercontent.com","client_secret":"fixture"}}""");
            service.ImportClient(path);
            foreach (string hint in new[] { "alice@gmail.com.invalid", "alice@example.test", "not an email" })
                await Reject(service.VerifyDeviceAsync(hint, ct));
            Check(launched == "" && fake.Calls == 0, "reject invalid email before opening a browser");

            using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var pending = service.VerifyDeviceAsync(null, cancel.Token);
                Check(launched.Length > 0, "waiting for browser");
                cancel.Cancel();
                try { await pending; throw new Exception("Expected sign-in cancellation."); }
                catch (OperationCanceledException) { }
                Check(fake.Calls == 0, "no token request on cancellation");
            }

            async Task<string> Login(string? hint = null, bool seed = false)
            {
                launched = "";
                var pending = seed ? service.ConnectAsync(true, true, false, ct) : service.VerifyDeviceAsync(hint, ct);
                var query = HttpUtility.ParseQueryString(new Uri(launched).Query);
                var redirect = new Uri(query["redirect_uri"]!);
                Check(redirect.Scheme == "http" && redirect.Host == "127.0.0.1", "loopback callback only");
                if (!seed)
                {
                    Check(query["scope"] == "openid email" && query["access_type"] == "online", "identity only");
                    Check(query["prompt"] == (hint == null ? "select_account consent" : "consent") &&
                        query["login_hint"] == hint?.Trim(), "account chooser or typed hint");
                    Check(query["code_challenge_method"] == "S256" && query["state"]?.Length >= 43, "PKCE and state");
                    using var invalid = await browser.GetAsync(redirect + "?code=bad&state=wrong", ct);
                    Check(invalid.StatusCode == HttpStatusCode.BadRequest, "wrong state rejected");
                }
                using var callback = await browser.GetAsync(redirect + "?code=fixture&state=" + query["state"], ct);
                Check(callback.IsSuccessStatusCode, "accepted loopback callback");
                return await pending;
            }

            string original = await Login(seed: true);
            var metadata = Path.Combine(folder.FullName, "google.dat");
            var before = File.ReadAllBytes(metadata);
            var credentials = secrets.Values.ToArray();
            secrets.WritesBeforeFailure = 0;
            Check(await Login() == original && await Login("  ALICE@gmail.com ") == original, "verified address");
            await Reject(Login("different@gmail.com"));
            fake.Email = "other@googlemail.com";
            Check(await Login() == fake.Email, "second identity remains separate");
            fake.Verified = false;
            await Reject(Login());
            fake.Verified = "true";
            await Reject(Login());
            fake.Verified = true;
            fake.Email = "wrong@example.test";
            await Reject(Login());
            Check(service.Accounts.SequenceEqual([original]) && service.CanRead(original) && service.CanWrite(original, true) &&
                before.SequenceEqual(File.ReadAllBytes(metadata)) && credentials.SequenceEqual(secrets.Values) &&
                secrets.WritesBeforeFailure == 0, "existing accounts, grants and credentials unchanged");
            launched = "";
            secrets.Values.Clear();
            await Reject(service.VerifyDeviceAsync(null, ct));
            Check(launched == "", "missing client credential blocks sign-in before browser launch");
        }
        finally { folder.Delete(recursive: true); }
    }

    sealed class FakeIdentity : HttpMessageHandler
    {
        internal int Calls;
        internal string Email = "alice@gmail.com";
        internal object Verified = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            object result;
            if (request.RequestUri!.AbsoluteUri == "https://oauth2.googleapis.com/token")
            {
                // Seed service grants, then simulate an online-only token and a response with prior grants.
                if (Calls == 3) result = new { access_token = "test", expires_in = 3600, scope = "openid email" };
                else result = new { access_token = "test", expires_in = 3600, refresh_token = Calls == 1 ? "prior" : "discard",
                    scope = "https://www.googleapis.com/auth/gmail.readonly https://www.googleapis.com/auth/gmail.send" };
            }
            else
            {
                Check(request.RequestUri.AbsoluteUri == "https://openidconnect.googleapis.com/v1/userinfo" &&
                    request.Headers.Authorization?.ToString() == "Bearer test", "only authenticated userinfo allowed");
                result = new { email = Email, email_verified = Verified, sub = "fixture" };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(result)) });
        }
    }
}
