using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Google;

internal sealed record GoogleAttachment(string Name, byte[] Bytes);

/// <summary>Freeze the preview and matching payload together, before opening the approval prompt.</summary>
internal sealed class GoogleDraft
{
    internal const int MaxAttachments = 5, MaxAttachmentBytes = 8_000_000;
    const string IndiaZone = "Asia/Kolkata";
    private static TimeZoneInfo India => TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
    internal static DateTime IndiaNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, India);
    internal string Email { get; }
    internal bool IsMail { get; }
    internal bool InviteGuests { get; }
    internal string Preview { get; }
    private readonly byte[] _payload;

    private GoogleDraft(string email, bool mail, string preview, object payload, bool inviteGuests = false)
    {
        Email = email;
        IsMail = mail;
        Preview = preview;
        InviteGuests = inviteGuests;
        _payload = JsonSerializer.SerializeToUtf8Bytes(payload);
    }

    internal HttpContent Content() => new ByteArrayContent(_payload)
        { Headers = { ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" } } };

    internal static string Address(string input)
    {
        string address = input.Trim();
        if (address.Length is < 3 or > 254 || address.Any(c => c <= ' ' || c >= 127 || ",;<>".Contains(c)) ||
            !MailAddress.TryCreate(address, out var parsed) || parsed.Address != address ||
            Uri.CheckHostName(parsed.Host) != UriHostNameType.Dns || !parsed.Host.Contains('.'))
            throw new InvalidOperationException("Enter one email address, such as name@example.com.");
        return address;
    }

    private static string Heading(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 200 || text.Any(char.IsControl))
            throw new InvalidOperationException("Enter a title or subject on one line, up to 200 characters.");
        return text.Trim();
    }

    private static string EncodeSubject(string subject)
    {
        // Fold long RFC 2047 encoded words without splitting a UTF-8 character.
        var words = new List<string>();
        byte[] bytes = Encoding.UTF8.GetBytes(subject);
        for (int start = 0; start < bytes.Length;)
        {
            int end = Math.Min(start + 42, bytes.Length);
            while (end < bytes.Length && (bytes[end] & 0xc0) == 0x80) end--;
            words.Add("=?utf-8?B?" + Convert.ToBase64String(bytes, start, end - start) + "?=");
            start = end;
        }
        return string.Join("\r\n ", words);
    }

    private static void WritePart(TextWriter writer, byte[] bytes)
    {
        // 57 input bytes encode to one 76-character MIME line. Avoid large intermediate file strings.
        Span<char> line = stackalloc char[76];
        for (int i = 0; i < bytes.Length; i += 57)
        {
            Convert.TryToBase64Chars(bytes.AsSpan(i, Math.Min(57, bytes.Length - i)), line, out int count);
            writer.WriteLine(line[..count]);
        }
    }

    private static string FileParameter(string name)
    {
        if (name.All(char.IsAscii)) return $"filename=\"{name}\"";
        // RFC 2231 supports UTF-8 names without including raw Unicode in a MIME header.
        string value = "utf-8''" + Uri.EscapeDataString(name);
        if (value.Length <= 900) return "filename*=" + value;
        var parts = new List<string>();
        for (int start = 0; start < value.Length;)
        {
            int end = Math.Min(start + 60, value.Length);
            while (value[end - 1] == '%' || value[end - 2] == '%') end--;
            parts.Add($"filename*{parts.Count}*={value[start..end]}");
            start = end;
        }
        return string.Join(";\r\n ", parts);
    }

    internal static GoogleDraft Mail(string account, string recipient, string subject, string body,
        IReadOnlyList<GoogleAttachment>? attachments = null)
    {
        string email = Address(account), to = Address(recipient);
        subject = Heading(subject);
        if (string.IsNullOrWhiteSpace(body) || body.Length > 20000)
            throw new InvalidOperationException("Write a message of up to 20,000 characters.");
        var files = attachments?.ToArray() ?? [];
        if (files.Length > MaxAttachments || files.Sum(f => f.Bytes.LongLength) > MaxAttachmentBytes)
            throw new InvalidOperationException("Choose up to 5 attachments totalling 8 MB or less.");
        foreach (var file in files)
        {
            if (file.Bytes.Length == 0 || string.IsNullOrWhiteSpace(file.Name) || file.Name.Length > 255 ||
                file.Name.EndsWith('.') || file.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                file.Name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
                throw new InvalidOperationException("Choose a nonempty attachment with a valid filename.");
        }
        body = body.ReplaceLineEndings("\r\n");
        string date = DateTime.UtcNow.ToString("ddd, dd MMM yyyy HH:mm:ss '+0000'", CultureInfo.InvariantCulture);
        string boundary = "Dot-" + Guid.NewGuid().ToString("N");
        using var mime = new MemoryStream(4096 + files.Sum(f => f.Bytes.Length) * 14 / 10);
        using (var writer = new StreamWriter(mime, Encoding.ASCII, 4096, leaveOpen: true) { NewLine = "\r\n" })
        {
            writer.Write($"Date: {date}\r\nFrom: {email}\r\nTo: {to}\r\nSubject: {EncodeSubject(subject)}\r\nMIME-Version: 1.0\r\n");
            if (files.Length != 0)
                writer.Write($"Content-Type: multipart/mixed; boundary=\"{boundary}\"\r\n\r\n--{boundary}\r\n");
            writer.Write("Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n");
            WritePart(writer, Encoding.UTF8.GetBytes(body));
            foreach (var file in files)
            {
                writer.Write($"--{boundary}\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment;\r\n " +
                    FileParameter(file.Name) + "\r\nContent-Transfer-Encoding: base64\r\n\r\n");
                WritePart(writer, file.Bytes);
            }
            if (files.Length != 0) writer.WriteLine($"--{boundary}--");
        }
        string raw = Base64Url.EncodeToString(mime.GetBuffer().AsSpan(0, (int)mime.Length));
        string list = files.Length == 0 ? "No attachments" : "Attachments\n" +
            string.Join("\n", files.Select(f => $"• {f.Name} · {f.Bytes.Length:N0} bytes"));
        return new GoogleDraft(email, true, $"From  {email}\nTo  {to}\nSubject  {subject}\n{list}\n\n{body}", new { raw });
    }

    internal static GoogleDraft Calendar(string account, string title, DateTime localStart, int minutes, string guests = "")
    {
        string email = Address(account);
        title = Heading(title);
        localStart = DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified);
        if (minutes is < 1 or > 1440)
            throw new InvalidOperationException("Choose a duration of 1 to 1,440 minutes.");
        if (localStart.Year is < 1900 or > 9998)
            throw new InvalidOperationException("Choose a valid calendar date.");
        string[] invitees = string.IsNullOrWhiteSpace(guests) ? [] : guests.Split(',').Select(Address).ToArray();
        if (invitees.Distinct(StringComparer.OrdinalIgnoreCase).Count() != invitees.Length)
            throw new InvalidOperationException("Enter each guest email address only once.");
        var start = new DateTimeOffset(localStart.AddTicks(-(localStart.Ticks % TimeSpan.TicksPerSecond)),
            India.GetUtcOffset(localStart));
        var end = TimeZoneInfo.ConvertTime(start.AddMinutes(minutes), India);
        static string Stamp(DateTimeOffset instant) => instant.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        static string Label(DateTimeOffset instant) => instant.ToString("ddd, dd MMM yyyy · HH:mm:ss 'UTC'zzz", CultureInfo.InvariantCulture);
        string preview = $"Primary calendar  {email}\nTitle  {title}\n\n{IndiaZone}\nStart  {Label(start)}\nEnd  {Label(end)}\n" +
            $"{minutes} minutes · Private\n\n";
        var payload = new Dictionary<string, object>
        {
            ["summary"] = title, ["visibility"] = "private",
            ["start"] = new { dateTime = Stamp(start), timeZone = IndiaZone },
            ["end"] = new { dateTime = Stamp(end), timeZone = IndiaZone }
        };
        if (invitees.Length == 0) preview += "No guests";
        else
        {
            preview += "Google will send invitations to these guests\n" + string.Join("\n", invitees);
            payload["attendees"] = invitees.Select(address => new { email = address }).ToArray();
            payload["guestsCanInviteOthers"] = false;
            payload["guestsCanSeeOtherGuests"] = false;
        }
        return new GoogleDraft(email, false, preview, payload, invitees.Length != 0);
    }
}

public sealed partial class GoogleService
{
    private const string MailSendScope = "https://www.googleapis.com/auth/gmail.send";
    private const string EventCreateScope = "https://www.googleapis.com/auth/calendar.events.owned";

    internal bool CanWrite(string email, bool mail)
    {
        lock (_gate) return Find(email) is { WriteConsent: true, Refresh.Length: > 0 } account &&
            account.Scopes.Contains(mail ? MailSendScope : EventCreateScope);
    }

    internal string AccessLabel(string email)
    {
        var labels = new List<string>();
        if (CanRead(email)) labels.Add("Read access");
        if (CanWrite(email, true)) labels.Add("Send email");
        if (CanWrite(email, false)) labels.Add("Create events");
        return labels.Count == 0 ? "Sign-in only" : string.Join(" · ", labels);
    }

    // The write path is separate from reads, routines, chat and model output.
    // No token renewal or API request happens before approval. Never retry a write.
    internal async Task<bool> SubmitAsync(GoogleDraft draft, Func<string, bool> approve, CancellationToken ct,
        Action? verifyBeforeSend = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!CanWrite(draft.Email, draft.IsMail))
            throw new InvalidOperationException("Sign in again and grant access to this service.");
        if (!approve(draft.Preview)) return false;
        ct.ThrowIfCancellationRequested();
        string required = draft.IsMail ? MailSendScope : EventCreateScope;
        var token = await GetTokenAsync(draft.Email, required, ct);
        string endpoint = draft.IsMail
            ? "https://gmail.googleapis.com/gmail/v1/users/me/messages/send?fields=id"
            : "https://www.googleapis.com/calendar/v3/calendars/primary/events?fields=id" +
              (draft.InviteGuests ? "&sendUpdates=all" : "");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = draft.Content()
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Access);
        lock (_gate)
        {
            if (!token.Scopes.Contains(required) || !_cache.TryGetValue(draft.Email, out var current) || current != token)
                throw new InvalidOperationException("This Google permission changed. Sign in again to grant access.");
        }
        verifyBeforeSend?.Invoke();
        ct.ThrowIfCancellationRequested();
        var response = await SendAsync(request, ct);
        if (Field(response, "id").Length == 0)
            throw new InvalidOperationException("Google did not confirm the request.");
        return true;
    }
}
