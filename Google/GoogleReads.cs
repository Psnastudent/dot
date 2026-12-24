using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Google;

public sealed partial class GoogleService
{
    private static readonly Dictionary<string, string> Scopes = new()
    {
        ["calendar"] = "https://www.googleapis.com/auth/calendar.events.owned.readonly",
        ["gmail"] = "https://www.googleapis.com/auth/gmail.readonly",
        ["drive"] = "https://www.googleapis.com/auth/drive.metadata.readonly",
        ["tasks"] = "https://www.googleapis.com/auth/tasks.readonly"
    };

    public async Task<string> ReadAsync(string email, string action, string query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (action != "briefing" && !Scopes.ContainsKey(action))
            throw new InvalidOperationException("Unknown Google action.");
        var token = await GetTokenAsync(email, action == "briefing" ? null : Scopes[action], ct);
        bool granted(string key) => token.Scopes.Contains(Scopes[key]);
        if (action != "briefing")
        {
            if (!granted(action))
                throw new InvalidOperationException("Reconnect your Google account and grant access to this service.");
            return await SectionAsync(action, query.Trim(), token.Access, 5, ct);
        }

        async Task<(string Text, bool Success)> BriefAsync(string service)
        {
            try { return (await SectionAsync(service, "", token.Access, 3, ct), true); }
            catch (InvalidOperationException ex) { return ($"{service} · {ex.Message}", false); }
        }
        var sections = await Task.WhenAll(Scopes.Keys.Where(granted).Select(BriefAsync));
        if (sections.Length == 0) throw new InvalidOperationException("Reconnect to grant Google access.");
        var text = string.Join("\n\n", sections.Select(s => s.Text));
        if (!sections.Any(s => s.Success)) throw new InvalidOperationException(text);
        return text;
    }

    private Task<string> SectionAsync(string service, string query, string access, int limit, CancellationToken ct) =>
        service switch
        {
            "gmail" => MailAsync(query, access, limit, ct),
            "calendar" => CalendarAsync(access, limit, ct),
            "drive" => DriveAsync(query, access, limit, ct),
            "tasks" => TasksAsync(access, limit, ct),
            _ => throw new InvalidOperationException("Unknown Google action.")
        };

    private async Task<string> MailAsync(string query, string access, int limit, CancellationToken ct)
    {
        const string endpoint = "https://gmail.googleapis.com/gmail/v1/users/me/messages";
        var search = query.Length == 0 ? "in:inbox is:unread" : query;
        var messages = await GetAsync($"{endpoint}?maxResults={limit}&fields=messages(id)&q={Uri.EscapeDataString(search)}", access, ct);

        async Task<string> DescribeAsync(JsonElement item)
        {
            string id = Uri.EscapeDataString(Field(item, "id"));
            var msg = await GetAsync($"{endpoint}/{id}?format=metadata&metadataHeaders=From&metadataHeaders=Subject&fields=payload(headers)", access, ct);
            var headers = ArrayOf(msg.GetProperty("payload"), "headers");
            string header(string key) => Field(headers.FirstOrDefault(h =>
                Field(h, "name").Equals(key, StringComparison.OrdinalIgnoreCase)), "value");
            return $"{Clean(header("From"), "Unknown sender", 56)} · {Clean(header("Subject"), "(no subject)")}";
        }
        var lines = await Task.WhenAll(ArrayOf(messages, "messages").Take(limit).Select(DescribeAsync));
        return Section(query.Length == 0 ? "Unread inbox" : "Gmail matches", lines, "No matching messages.");
    }

    private async Task<string> CalendarAsync(string access, int limit, CancellationToken ct)
    {
        const string endpoint = "https://www.googleapis.com/calendar/v3/calendars/primary/events";
        var now = DateTime.Now;
        static string Stamp(DateTime value) => Uri.EscapeDataString(value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        var calendar = await GetAsync($"{endpoint}?singleEvents=true&orderBy=startTime&maxResults={limit}" +
            $"&timeMin={Stamp(now)}&timeMax={Stamp(now.Date.AddDays(1))}&fields=items(start,summary)", access, ct);
        var lines = ArrayOf(calendar, "items").Select(item =>
        {
            string stamp = Field(item.GetProperty("start"), "dateTime");
            string time = DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                ? dt.LocalDateTime.ToString("t") : "All day";
            return $"{time} · {Clean(Field(item, "summary"), "(busy)")}";
        });
        return Section("Today’s calendar", lines, "No more events today.");
    }

    private async Task<string> DriveAsync(string query, string access, int limit, CancellationToken ct)
    {
        var filter = "trashed = false and mimeType != 'application/vnd.google-apps.folder'";
        if (query.Length > 0)
            filter += " and name contains '" + query.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
        var result = await GetAsync("https://www.googleapis.com/drive/v3/files?fields=files(name)" +
            $"&pageSize={limit}&orderBy=modifiedTime%20desc&q={Uri.EscapeDataString(filter)}", access, ct);
        var names = ArrayOf(result, "files").Select(item => Clean(Field(item, "name"), "(unnamed)"));
        return Section(query.Length == 0 ? "Recently changed in Drive" : "Drive · filename prefix", names, "No matching files.");
    }

    private async Task<string> TasksAsync(string access, int limit, CancellationToken ct)
    {
        const string endpoint = "https://tasks.googleapis.com/tasks/v1";
        var lists = await GetAsync($"{endpoint}/users/@me/lists?maxResults=5&fields=items(id,title),nextPageToken", access, ct);
        async Task<IEnumerable<string>> OpenAsync(JsonElement list)
        {
            string id = Uri.EscapeDataString(Field(list, "id"));
            var result = await GetAsync($"{endpoint}/lists/{id}/tasks?showCompleted=false&maxResults={limit}&fields=items(title)", access, ct);
            var title = Clean(Field(list, "title"), "Tasks", 40);
            return ArrayOf(result, "items").Select(item => title + " · " + Clean(Field(item, "title"), "(no title)"));
        }
        var groups = await Task.WhenAll(ArrayOf(lists, "items").Take(5).Select(OpenAsync));
        string heading = lists.TryGetProperty("nextPageToken", out _) ? "Open tasks in the first 5 lists" : "Open tasks";
        return Section(heading, groups.SelectMany(g => g).Take(limit), "No open tasks here.");
    }

    private static IEnumerable<JsonElement> ArrayOf(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string Clean(string text, string fallback, int length = 120)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length == 0) return fallback;
        if (line.Length <= length) return line;
        return line[..(char.IsHighSurrogate(line[length - 1]) ? length - 1 : length)] + "…";
    }

    private static string Section(string title, IEnumerable<string> items, string empty)
    {
        var text = string.Join("\n", items.Select(item => "• " + item));
        return title + "\n" + (text.Length > 0 ? text : empty);
    }
}
