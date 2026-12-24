using System;
using System.Globalization;
using System.Linq;
using System.Speech.Recognition;
using System.Text.RegularExpressions;

namespace Dot;

internal readonly record struct VoiceInput(string Text, float Confidence, string? Alternative = null, bool Review = false)
{
    internal static VoiceInput Resolve(string windows, float score, string offline, float weakestWord,
        string[]? alternatives = null)
    {
        windows = windows.Trim();
        offline = offline.Trim();
        if (windows.Length == 0)
        {
            if (offline.Length == 0) throw new TimeoutException();
            return new(offline, weakestWord, Review: true);
        }
        static string Key(string text) => text.TrimEnd(' ', '.', '?', '!').ToLowerInvariant();
        string? primaryApp = VoiceApps.Match(windows);
        string? otherApp = VoiceApps.Match(offline);
        bool checkedTwice = offline.Length != 0;
        if (primaryApp != null)
        {
            if (checkedTwice && primaryApp != otherApp)
                return new(windows, score, offline, Review: true);
            return new(windows, score, Review: checkedTwice && weakestWord < .60f);
        }
        // A second reading can suggest a correction, never authorize a launch.
        if (otherApp != null) return new(offline, weakestWord, windows, Review: true);
        if (!checkedTwice && Regex.IsMatch(windows, @"^(open|start|launch) +[a-z ]{2,30}[.!?]?$", RegexOptions.IgnoreCase))
        {
            string? candidate = alternatives?.FirstOrDefault(s => VoiceApps.Match(s) != null);
            if (candidate != null) return new(candidate, 0, windows, Review: true);
        }
        if (!checkedTwice || Key(offline) == Key(windows)) return new(windows, score);
        // Scores belong to different recognizers, so use independent cutoffs.
        return score < .65f && weakestWord >= .80f ? new(offline, weakestWord, windows) : new(windows, score, offline);
    }
}

internal static class VoiceApps
{
    // Only whole, immediate, single-app requests qualify. Never parse model output here.
    internal static string? Match(string text)
    {
        if (text.Length > 120 || text.Any(char.IsControl)) return null;
        var command = Regex.Match(text.Trim(),
            @"^(?:(?:hey +)?dot[, ]+)?(?:(?:can|could|would) +you +)?(?:please +)?(?:open|launch|start) +(?<name>[a-z ]+?)(?:,? +please)?[.!?]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return command.Success ? Requests.KnownTarget(Regex.Replace(command.Groups["name"].Value, " +", " ")) : null;
    }

    // Give Windows a small set of app names alongside its normal free-form dictation.
    internal static Grammar Grammar(CultureInfo culture)
    {
        var targets = Requests.AppNames.Concat(["Google Chrome", "Chrome browser", "Google Chrome browser",
            "Visual Studio Code", "Windows settings", "Microsoft Word", "Microsoft Excel", "MS Paint", "calc", "explorer"]);
        var builder = new GrammarBuilder { Culture = culture };
        builder.Append(new GrammarBuilder("please") { Culture = culture }, 0, 1);
        builder.Append(new Choices("open", "launch", "start"));
        builder.Append(new Choices(targets.ToArray()));
        return new Grammar(builder) { Name = "Local app commands" };
    }
}
