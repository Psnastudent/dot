using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.WebTools;

internal static class ResearchReport
{
    // The overview quotes retrieved material. No untrusted text becomes instructions,
    // HTML, an arbitrary Markdown link, a filename or part of a second provider's query.
    internal static async Task<string> CreateAsync(Research plan, PublicWeb web, CancellationToken ct)
    {
        string query = Uri.EscapeDataString(plan.Topic);
        var wiki = Background();
        var works = Publications();
        await Task.WhenAll(wiki, works).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (wiki.Result.Count == 0 && works.Result.Count == 0)
            throw new InvalidOperationException("No sources returned. Check your connection or try a simpler topic.");

        var report = new StringBuilder().AppendLine("# " + Plain(plan.Topic)).AppendLine()
            .AppendLine($"Research brief · {DateTime.Now:dd MMM yyyy}").AppendLine()
            .AppendLine("## Background").AppendLine();
        if (wiki.Result.Count == 0) report.AppendLine("Wikipedia returned no usable entries.");
        else
        {
            foreach (var item in wiki.Result) report.AppendLine(item).AppendLine();
            report.AppendLine("Shortened excerpts by Wikipedia contributors · [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/)");
        }
        report.AppendLine().AppendLine("## Related publications").AppendLine();
        if (works.Result.Count == 0) report.AppendLine("Crossref returned no usable entries.");
        else
        {
            foreach (var item in works.Result) report.AppendLine(item);
            report.AppendLine().AppendLine("Metadata from Crossref. Full papers were not reviewed.");
        }
        return report.AppendLine().AppendLine("Check the linked sources for context and accuracy.").ToString();

        async Task<JsonDocument?> Fetch(string url)
        {
            try { return JsonDocument.Parse(await web.GetAsync(new Uri(url), false, ct).ConfigureAwait(false)); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException or JsonException) { return null; }
        }

        async Task<List<string>> Background()
        {
            var entries = new List<string>();
            using var data = await Fetch("https://en.wikipedia.org/w/rest.php/v1/search/page?q=" + query + "&limit=4").ConfigureAwait(false);
            foreach (var page in Items(data, "pages").Take(4))
            {
                if (!Get(page, "id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out long pageId) || pageId <= 0) continue;
                string name = Plain(Field(page, "title"));
                string text = Plain(Field(page, "excerpt"));
                if (name.Length == 0 || text.Length == 0 || name.EndsWith("(disambiguation)", StringComparison.OrdinalIgnoreCase)) continue;
                string key = Field(page, "key");
                if (entries.Count == 0 && key.Length is > 0 and <= 300 && key != "." && key != "..")
                {
                    using var summary = await Fetch("https://en.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(key)).ConfigureAwait(false);
                    if (summary != null && Plain(Field(summary.RootElement, "extract")) is { Length: > 0 } extract) text = extract;
                }
                string quote = string.Join(' ', text.Split(' ').Take(24));
                if (quote.Length > 400) quote = quote[..400];
                if (quote != text || !".!?".Contains(quote[^1])) quote += "…";
                entries.Add($"### [{name}](https://en.wikipedia.org/?curid={pageId})\n\n> {quote}");
                if (entries.Count == 3) break;
            }
            return entries;
        }

        async Task<List<string>> Publications()
        {
            var entries = new List<string>();
            using var data = await Fetch("https://api.crossref.org/works?rows=3&select=title,DOI,published&query.title=" + query).ConfigureAwait(false);
            foreach (var item in Items(data, "message", "items").Take(3))
            {
                string doi = Field(item, "DOI");
                if (!Regex.IsMatch(doi, @"\A10\.[0-9]{4,9}/[^\s]{1,255}\z")) continue;
                var first = ArrayValue(item, "title").FirstOrDefault();
                if (first.ValueKind != JsonValueKind.String || Plain(first.GetString()!) is not { Length: > 0 } title) continue;
                string suffix = "";
                if (Get(item, "published", out var published) && ArrayValue(published, "date-parts").FirstOrDefault() is { ValueKind: JsonValueKind.Array } parts &&
                    parts.GetArrayLength() != 0 && parts[0].ValueKind == JsonValueKind.Number && parts[0].TryGetInt32(out int year) && year > 0)
                    suffix = $" ({year})";
                entries.Add($"- [{title}](https://doi.org/{doi[..doi.IndexOf('/')]}/{Uri.EscapeDataString(doi[(doi.IndexOf('/') + 1)..])}){suffix}");
            }
            return entries;
        }
    }

    static bool Get(JsonElement element, string field, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out value);
    }

    static IEnumerable<JsonElement> Items(JsonDocument? data, params string[] names)
    {
        if (data == null) return [];
        var node = data.RootElement;
        foreach (var name in names) if (!Get(node, name, out node)) return [];
        return node.ValueKind == JsonValueKind.Array ? node.EnumerateArray() : [];
    }

    static IEnumerable<JsonElement> ArrayValue(JsonElement row, string field) =>
        Get(row, field, out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];
    static string Field(JsonElement row, string key) =>
        Get(row, key, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString()! : "";
    static string Plain(string value)
    {
        string text = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]{0,300}>", "")), @"[\s\p{C}]+", " ").Trim();
        return Regex.Replace(text.Length <= 600 ? text : text[..600], @"[\\\[\]<>*`_~|]", @"\$0");
    }

    internal static string Save(string directory, string report)
    {
        string folder = WebFolders.Get(directory, "Reports");
        string path = Path.Combine(folder, $"Research-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.md");
        using var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None), Encoding.UTF8);
        output.Write(report);
        return path;
    }
}

internal static class WebFolders
{
    internal static string Get(string directory, string child)
    {
        string path = Path.GetFullPath(Path.Combine(directory, child));
        if (!path.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use a local Dot data folder on D:.");
        for (var parent = new DirectoryInfo(path); parent != null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("The private data folder must not use links.");
        return Directory.CreateDirectory(path).FullName;
    }
}
