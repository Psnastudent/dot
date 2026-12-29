using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

internal sealed record ChromeProfileInfo(string DirectoryName, string DisplayName);

/// <summary>Safe Chrome profile metadata lookup, fuzzy matching, and verified profile-directory launcher.</summary>
internal static class ChromeProfiles
{
    private static readonly Regex SafeProfileDir = new(
        @"^(?:Default|Profile \d{1,4}|Guest Profile)$",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> FillerQueryWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "profile", "profyle", "propile", "propine", "profying", "account", "accounnt", "acount",
        "id", "chrome", "krumm", "krum", "browser", "pair", "user", "open", "my", "the", "in", "on", "with"
    };

    internal static string DefaultLocalStatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Google", "Chrome", "User Data", "Local State");

    internal static IReadOnlyList<ChromeProfileInfo> LoadProfiles(string? localStatePath = null)
    {
        string path = string.IsNullOrWhiteSpace(localStatePath) ? DefaultLocalStatePath : localStatePath;
        if (!File.Exists(path)) return [];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("profile", out var profileObj) ||
                !profileObj.TryGetProperty("info_cache", out var cacheObj) ||
                cacheObj.ValueKind != JsonValueKind.Object)
                return [];

            var list = new List<ChromeProfileInfo>();
            foreach (var prop in cacheObj.EnumerateObject())
            {
                if (!SafeProfileDir.IsMatch(prop.Name) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                string name = "";
                if (prop.Value.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    name = (n.GetString() ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name) && prop.Value.TryGetProperty("gaia_name", out var gn) && gn.ValueKind == JsonValueKind.String)
                    name = (gn.GetString() ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name) && prop.Value.TryGetProperty("user_name", out var un) && un.ValueKind == JsonValueKind.String)
                    name = (un.GetString() ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    list.Add(new ChromeProfileInfo(prop.Name, name));
            }
            return list;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<T> FindMatchingCandidates<T>(
        IEnumerable<T> items,
        Func<T, string> getName,
        string? requestedProfile) where T : class
    {
        string q = (requestedProfile ?? "").Trim();
        if (q.StartsWith("with ", StringComparison.OrdinalIgnoreCase)) q = q[5..].Trim();
        if (q.Length == 0) return [];

        var list = items as IReadOnlyList<T> ?? items.ToArray();
        if (list.Count == 0) return [];

        var scored = new List<(T Item, int Score)>(list.Count);
        int bestScore = 0;

        foreach (var item in list)
        {
            string name = getName(item).Trim();
            if (name.Length == 0) continue;
            int score = ScoreCandidate(name, q);
            if (score < 78) continue;
            scored.Add((item, score));
            if (score > bestScore) bestScore = score;
        }

        if (scored.Count == 0 || bestScore < 78) return [];
        // Keep exact-tier ties together, and near-ties (<10 gap) for partial matches so duplicates never pick arbitrarily.
        int cutoff = bestScore >= 95 ? bestScore : Math.Max(78, bestScore - 9);
        return scored.Where(s => s.Score >= cutoff).Select(s => s.Item).ToArray();
    }

    internal static T? SelectUniqueCandidate<T>(
        IEnumerable<T> items,
        Func<T, string> getName,
        string? requestedProfile) where T : class
    {
        var matches = FindMatchingCandidates(items, getName, requestedProfile);
        return matches.Count == 1 ? matches[0] : null;
    }

    internal static int ScoreCandidate(string candidateName, string query)
    {
        if (candidateName.Equals(query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (query.Length < 3) return 0;
        if (candidateName.Contains(query, StringComparison.OrdinalIgnoreCase)) return 85;

        int direct = Math.Max(UiInspector.FuzzyTokenScore(candidateName, query), SkydivePhonetics.ScoreNameMatch(candidateName, query));
        if (direct >= 88) return direct;

        // Multi-word queries like "Santhosh Kumar" or "Santos Pair": extract substantive tokens and check
        // whether a substantive word strongly matches a single-token or shorter profile display name.
        string[] queryTokens = SkydivePhonetics.Tokenize(query)
            .Where(t => t.Length >= 3 && !FillerQueryWords.Contains(t))
            .ToArray();
        if (queryTokens.Length == 0) return direct;

        int bestSingleToken = direct;
        foreach (string qt in queryTokens)
        {
            int tokenScore = Math.Max(UiInspector.FuzzyTokenScore(candidateName, qt), SkydivePhonetics.ScoreNameMatch(candidateName, qt));
            // Penalize slightly vs exact full-string match so "Sam" alone never beats "Sam B" exact match.
            int adjusted = tokenScore >= 95 ? 88 : tokenScore >= 85 ? 82 : 0;
            if (adjusted > bestSingleToken) bestSingleToken = adjusted;
        }
        return bestSingleToken;
    }

    internal static IReadOnlyList<ChromeProfileInfo> FindMatchingProfiles(string? requestedProfile, string? localStatePath = null) =>
        FindMatchingCandidates(LoadProfiles(localStatePath), p => p.DisplayName, requestedProfile);

    internal static ChromeProfileInfo? ResolveProfile(string? requestedProfile, string? localStatePath = null) =>
        SelectUniqueCandidate(LoadProfiles(localStatePath), p => p.DisplayName, requestedProfile);

    internal static string LaunchProfileDirectory(ChromeProfileInfo profile)
    {
        if (!SafeProfileDir.IsMatch(profile.DirectoryName))
            throw new InvalidOperationException("Unsupported Chrome profile folder.");
        string chrome = DesktopApps.ChromePath;
        if (string.IsNullOrWhiteSpace(chrome) || !File.Exists(chrome))
            throw new AppNotFoundException("Chrome");

        var startInfo = new ProcessStartInfo(chrome) { UseShellExecute = false };
        startInfo.ArgumentList.Add("--profile-directory=" + profile.DirectoryName);
        Process.Start(startInfo)?.Dispose();
        return $"Opened {profile.DisplayName} profile in Chrome.";
    }
}
