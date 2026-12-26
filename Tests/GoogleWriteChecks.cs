using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace Dot.Google;

internal static class GoogleWriteChecks
{
    const string User = "alex@example.test";
    const string Send = "https://www.googleapis.com/auth/gmail.send";
    const string Events = "https://www.googleapis.com/auth/calendar.events.owned";
    const string Read = "https://www.googleapis.com/auth/gmail.readonly";

    static void Check(bool pass, string reason)
    {
        if (!pass) throw new Exception("Google write check failed: " + reason);
    }

    static async Task Rejected(Func<Task> step)
    {
        try { await step(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Google write check expected rejection.");
    }

    static string DecodeMail(JsonElement payload)
    {
        string raw = payload.GetProperty("raw").GetString()!;
        Check(!raw.Any(c => "+/=".Contains(c)), "base64url");
        raw = raw.Replace('-', '+').Replace('_', '/');
        return Encoding.ASCII.GetString(Convert.FromBase64String(raw.PadRight((raw.Length + 3) / 4 * 4, '=')));
    }

    internal static async Task RunAsync()
    {
        var folder = Directory.CreateTempSubdirectory("DotGoogleWrite");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            string loginUrl = "";
            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            var fake = new FakeGoogle();
            using var network = new HttpClient(fake);
            var secrets = new FakeSecretStore();
            GoogleService Open() => new(folder.FullName, network, url => loginUrl = url, secrets);
            var service = Open();
            string path = Path.Combine(folder.FullName, "desktop.json");
            File.WriteAllText(path, """{"installed":{"client_id":"app.apps.googleusercontent.com","client_secret":"fixture"}}""");
            service.ImportClient(path);

            async Task Connect(bool read, bool send, bool events)
            {
                var pending = service.ConnectAsync(read, send, events, ct);
                var query = HttpUtility.ParseQueryString(new Uri(loginUrl).Query);
                string[] scopes = query["scope"]!.Split(' ');
                Check(read == scopes.Contains(Read) && send == scopes.Contains(Send) && events == scopes.Contains(Events),
                    "only selected permissions requested");
                if (!read) Check(scopes.Length == 2 + (send ? 1 : 0) + (events ? 1 : 0) &&
                    scopes.Contains("openid") && scopes.Contains("email"), "identity plus minimum selected write scopes only");
                var redirect = new Uri(query["redirect_uri"]!);
                Check(redirect.IsLoopback && redirect.Host == "127.0.0.1", "local OAuth callback");
                using var response = await browser.GetAsync(redirect + "?code=fixture&state=" + query["state"], ct);
                Check(response.IsSuccessStatusCode && await pending == User, "simulated sign-in");
            }

            string subject = string.Concat(Enumerable.Repeat("Trip ✈️ ", 12)).Trim();
            const string body = "Hello, Alex!\nBcc: should be plain text\nவணக்கம்";
            var mail = GoogleDraft.Mail(User, "one+two@example.test", subject, body);
            var local = new DateTime(2030, 11, 20, 16, 15, 0);
            var calendar = GoogleDraft.Calendar(User, "Team planning", local, 45);
            foreach (string invalid in new[] { "", "person", "x@y.test,b@x.test", "x@y.test\r\nBcc: second@z.test" })
                await Rejected(() => Task.FromResult(GoogleDraft.Mail(User, invalid, subject, body)));
            await Rejected(() => Task.FromResult(GoogleDraft.Mail(User, "a@example.test", "Subject\nCc: hidden", body)));
            await Rejected(() => Task.FromResult(GoogleDraft.Calendar(User, "Test", local, -3)));
            foreach (var guests in new[] { "someone", "guest@example.test, ", "a@example.test, A@example.test" })
                await Rejected(() => Task.FromResult(GoogleDraft.Calendar(User, "Test", local, 15, guests)));
            foreach (var name in new[] { "", "../fixture.txt", @"D:\fixture.txt", "A\r\nBcc: other", "hidden\u202Etxt" })
                await Rejected(() => Task.FromResult(GoogleDraft.Mail(User, User, subject, body, [new(name, [1])])));
            await Rejected(() => Task.FromResult(GoogleDraft.Mail(User, User, subject, body, [new("empty.txt", [])])));
            await Rejected(() => Task.FromResult(GoogleDraft.Mail(User, User, subject, body,
                Enumerable.Repeat(new GoogleAttachment("tiny.txt", [1]), 6).ToArray())));
            await Rejected(() => Task.FromResult(GoogleDraft.Mail(User, User, subject, body,
                Enumerable.Repeat(new GoogleAttachment("large.bin", new byte[1_600_001]), 5).ToArray())));

            // The mock returns surplus grants to simulate previously consented permissions.
            await Connect(true, false, false);
            Check(service.CanRead(User) && !service.CanWrite(User, false) && !service.CanWrite(User, true), "read-only grants");
            int calls = fake.Calls;
            await Rejected(() => service.SubmitAsync(mail, _ => true, ct));
            await Rejected(() => service.SubmitAsync(calendar, _ => true, ct));
            Check(fake.Calls == calls, "read-only cannot submit");
            await Connect(false, true, false);
            service = Open();
            Check(!service.CanRead(User) && service.CanWrite(User, true) && !service.CanWrite(User, false),
                "send-only persisted without other permissions");
            calls = fake.Calls;
            await Rejected(() => service.ReadAsync(User, "briefing", "", ct));
            Check(!await service.SubmitAsync(mail, _ => false, ct), "cancel email");
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    await service.SubmitAsync(mail, _ => { stop.Cancel(); return true; }, stop.Token);
                    throw new Exception("Interrupted approval should abort.");
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
            Check(fake.Calls == calls, "no network or refresh before approval");
            Check(await service.SubmitAsync(mail, preview =>
            {
                Check(preview.Contains(User) && preview.Contains("one+two@example.test") && preview.Contains(subject) && preview.Contains("No attachments") &&
                    preview.EndsWith(body.ReplaceLineEndings("\r\n"), StringComparison.Ordinal), "complete preview");
                return true;
            }, ct), "approved email");
            Check(fake.Writes == 1 && fake.LastUri == "https://gmail.googleapis.com/gmail/v1/users/me/messages/send?fields=id",
                "one Gmail request");
            string mime = DecodeMail(fake.Payload);
            string[] parts = mime.Split("\r\n\r\n", 2);
            Check(parts[0].Contains("\r\nTo: one+two@example.test\r\n") && !parts[0].Contains("Bcc:") &&
                Encoding.UTF8.GetString(Convert.FromBase64String(parts[1])) == body.ReplaceLineEndings("\r\n"), "one recipient and exact UTF-8 body");
            string encoded = parts[0].Split("Subject: ")[1].Split("\r\nMIME-Version")[0];
            Check(string.Concat(encoded.Split("\r\n ").Select(w =>
                Encoding.UTF8.GetString(Convert.FromBase64String(w[10..^2])))) == subject, "multibyte folded subject");

            byte[] bytes = Enumerable.Range(0, 250).Select(i => (byte)i).ToArray();
            var copy = bytes.ToArray();
            var self = GoogleDraft.Mail(User, User, "Dot test", body, [new("notes.txt", bytes), new("படம்.png", [9,8,7])]);
            Array.Clear(bytes);
            calls = fake.Calls;
            Check(!await service.SubmitAsync(self, _ => false, ct) && calls == fake.Calls, "cancelled attachment sends nothing");
            Check(await service.SubmitAsync(self, preview =>
                preview.Contains($"To  {User}") && preview.Contains("notes.txt · 250 bytes") &&
                preview.Contains("படம்.png · 3 bytes") && preview.Contains("Dot test") && preview.Contains("வணக்கம்"), ct),
                "self-test email approval includes every name and byte count");
            string attached = DecodeMail(fake.Payload);
            string boundary = attached.Split("boundary=\"")[1].Split('"')[0];
            string[] segments = attached.Split("--" + boundary);
            static byte[] Body(string segment) => Convert.FromBase64String(segment.Split("\r\n\r\n", 2)[1]);
            Check(fake.Writes == 2 && segments.Length == 5 && segments[0].Contains($"To: {User}\r\n") &&
                segments[0].Contains("multipart/mixed") && segments[4] == "--\r\n", "one MIME envelope for self-test");
            Check(Encoding.UTF8.GetString(Body(segments[1])) == body.ReplaceLineEndings("\r\n") &&
                segments[2].Contains("filename=\"notes.txt\"") && Body(segments[2]).SequenceEqual(copy) &&
                segments[3].Contains("filename*=utf-8''" + Uri.EscapeDataString("படம்.png")) &&
                Body(segments[3]).SequenceEqual(new byte[] { 9,8,7 }), "approved email freezes Unicode filenames and attachment bytes");

            await Connect(false, false, true);
            Check(!service.CanWrite(User, true) && service.CanWrite(User, false), "reconnect drops send permission");
            Check(!await service.SubmitAsync(calendar, _ => false, ct) && fake.Writes == 2, "calendar declined");
            Check(await service.SubmitAsync(calendar, preview => preview.Contains("Team planning") && preview.Contains("45 minutes") &&
                preview.Contains(User) && preview.Contains("UTC+05:30") && preview.Contains("Asia/Kolkata") &&
                preview.Contains("20 Nov 2030") && preview.Contains("16:15") && preview.Contains("No guests"), ct), "calendar approved");
            Check(fake.Writes == 3 && fake.LastUri == "https://www.googleapis.com/calendar/v3/calendars/primary/events?fields=id",
                "one calendar request");
            var payload = fake.Payload;
            var start = DateTimeOffset.Parse(payload.GetProperty("start").GetProperty("dateTime").GetString()!, CultureInfo.InvariantCulture);
            var end = DateTimeOffset.Parse(payload.GetProperty("end").GetProperty("dateTime").GetString()!, CultureInfo.InvariantCulture);
            Check(payload.GetProperty("summary").GetString() == "Team planning" && payload.GetProperty("visibility").GetString() == "private" &&
                !payload.TryGetProperty("attendees", out _) && start.DateTime == local && start.Offset == TimeSpan.FromMinutes(330) &&
                payload.GetProperty("start").GetProperty("timeZone").GetString() == "Asia/Kolkata" &&
                payload.GetProperty("end").GetProperty("timeZone").GetString() == "Asia/Kolkata" &&
                end - start == TimeSpan.FromMinutes(45), "private Asia/Kolkata event times, no guests");
            var invite = GoogleDraft.Calendar(User, "Review", local, 20, "a@example.test, b@example.test");
            calls = fake.Calls;
            Check(!await service.SubmitAsync(invite, _ => false, ct) && calls == fake.Calls, "declined invite sends nothing");
            Check(await service.SubmitAsync(invite, preview => preview.Contains("send invitations") &&
                preview.Contains("a@example.test") && preview.Contains("b@example.test"), ct), "explicit invitation approval");
            Check(fake.Writes == 4 && fake.LastUri.EndsWith("&sendUpdates=all", StringComparison.Ordinal) &&
                fake.Payload.GetProperty("attendees").EnumerateArray().Select(a => a.GetProperty("email").GetString())
                    .SequenceEqual(["a@example.test", "b@example.test"]) &&
                !fake.Payload.GetProperty("guestsCanSeeOtherGuests").GetBoolean() &&
                !fake.Payload.GetProperty("guestsCanInviteOthers").GetBoolean(), "exact guest list and invitations");

            await Connect(true, true, true);
            service = Open();
            fake.Granted = Read;
            await Rejected(() => service.SubmitAsync(mail, _ => true, ct));
            Check(fake.Writes == 4 && !service.CanWrite(User, true) && !service.CanWrite(User, false), "refresh revoked grants respected");
            fake.Granted = Send;
            await Connect(false, true, false);
            fake.RejectWrite = true;
            await Rejected(() => service.SubmitAsync(mail, _ => true, ct));
            Check(fake.Writes == 5, "uncertain result never retried");
            await Rejected(() => service.SubmitAsync(mail, _ => { service.Disconnect(User); return true; }, ct));
            Check(fake.Writes == 5, "disconnect during approval wins");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal sealed class FakeGoogle : HttpMessageHandler
    {
        internal int Calls, Writes;
        internal string ProfileEmail = User;
        internal string Granted = $"{GoogleWriteChecks.Send} {Events} {Read}", LastUri = "";
        internal JsonElement Payload;
        internal bool RejectWrite;

        static HttpResponseMessage Json(object record) => new(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(record)) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var url = request.RequestUri!.AbsoluteUri;
            if (url == "https://oauth2.googleapis.com/token")
                return Json(new { scope = Granted, expires_in = 3600, access_token = "access", refresh_token = "refresh" });
            Check(request.Headers.Authorization?.ToString() == "Bearer access", "authenticated request");
            if (url == "https://openidconnect.googleapis.com/v1/userinfo")
                return Json(new { sub = "demo", email = ProfileEmail, email_verified = true });
            Check(request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "application/json",
                "JSON write");
            Writes++;
            LastUri = url;
            Payload = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsByteArrayAsync(ct));
            return RejectWrite ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json(new { id = "fixture" });
        }
    }
}
