using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Dot.Core;
using Microsoft.VisualBasic.Devices;

namespace Dot;

internal static class Workflows
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Status = @"(?:check\s+my\s+pc|show\s+system\s+status)";
    private const string Focus = @"start\s+focus\s+mode";
    private const string Note = @"take\s+a\s+note";
    private const string WindowAction = @"(?:maximi[sz]e|minimi[sz]e|restore)";
    private const string Solo = "(?:" + Status + "|" + Focus + "|" + Note + "|" + WindowAction + ")";
    private static readonly Regex Separator = new(@"(?<![^\s,])(?:and\s+)?then(?=[\s,]|$)", Options);
    private static readonly Regex First = new(@"\b(?:(?<solo>" + Solo + @")|open|launch|start|remind\s+me)\b", Options);

    public static Plan? Parse(string input, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string text = Regex.Replace(input.Trim(),
            @"^(?:(?:hey )?dot[ ,]+)?(?:(?:can|could|would) you )?(?:please )?(?:schedule )?", "", Options);
        var first = First.Match(text);
        // Standalone app launches and ordinary reminders belong to the single-action parser.
        if (!first.Success || (!first.Groups["solo"].Success && !Separator.IsMatch(text))) return null;
        DateTime? next = null;
        string repeat = "once";
        if (first.Index != 0)
        {
            string prefix = text[..first.Index].TrimEnd(' ', ',');
            if (!When.TryParse(prefix, now, out var date, out repeat))
            {
                if (Separator.IsMatch(prefix)) throw new ArgumentException("Start the workflow with a supported local action before “then”.");
                if (Regex.IsMatch(prefix, @"^(?:at|in|on|every|today|tomorrow|next|daily|weekly|weekdays|hourly|\d+)\b", Options))
                    throw new ArgumentException("Use a time before the steps, like “every weekday at 9 am, open Notepad then check my PC”.");
                return null;
            }
            next = date;
            text = text[first.Index..];
        }
        // Validate the whole plan now. Runtime validation resolves the reminders again
        // relative to the actual start, including when a scheduled run happens late.
        Steps(text, next ?? now);
        return new Plan("workflow", text, "", next, repeat);
    }

    public static IReadOnlyList<Plan> Steps(string text, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 900 || text.Any(char.IsControl))
            throw new ArgumentException("Use one line of up to 900 characters for a workflow.");
        string[] parts = Separator.Split(text.Trim());
        if (parts.Length > 6 || (parts.Length == 1 && !Regex.IsMatch(parts[0], "^" + Solo + @"\b", Options)))
            throw new ArgumentException("Use two to six steps joined by “then”, or ask for a note, focus session or PC status.");

        var result = new List<Plan>();
        for (int i = 0; i < parts.Length; i++)
        {
            string raw = parts[i].Trim();
            if (i != parts.Length - 1) raw = raw.TrimEnd(',').TrimEnd();
            string step = raw.TrimEnd('.', '!', '?').TrimEnd();
            if (Regex.IsMatch(step, "^" + Status + "$", Options))
                result.Add(new Plan("status"));
            else if (Regex.IsMatch(step, "^" + Focus + @"\b", Options))
            {
                var duration = Regex.Match(step, "^" + Focus + @"\s+for\s+(.+)$", Options);
                if (!duration.Success || !When.TryParse("in " + duration.Groups[1].Value, now, out var end, out _))
                    throw new ArgumentException("Choose a focus duration, like “start focus mode for 25 minutes”.");
                result.Add(new Plan("open", Requests.NormalizeTargets("Notepad")));
                result.Add(new Plan("reminder", "Take a break", Next: end));
            }
            else if (Regex.IsMatch(step, "^" + Note + @"\b", Options))
            {
                string body = Regex.Replace(raw, "^" + Note + @"\b\s*(?:[:,]\s*)?", "", Options);
                if (string.IsNullOrWhiteSpace(body.Trim('.', '!', '?')))
                    throw new ArgumentException("Say what to save after “take a note”.");
                result.Add(new Plan("note", body));
            }
            else if (Regex.IsMatch(step, "^" + WindowAction + @"\s+", Options))
            {
                var verb = step[..step.IndexOf(' ')].ToLowerInvariant().Replace("ise", "ize");
                var name = Requests.NormalizeTargets(step[(verb.Length + 1)..]);
                if (!DesktopApps.Windows.Contains(name))
                    throw new ArgumentException("Choose one window from " + string.Join(", ", DesktopApps.Windows) + ".");
                result.Add(new Plan(verb, name));
            }
            else if (Regex.IsMatch(step, @"^(?:open|launch|start)\s+", Options))
            {
                var apps = Regex.Replace(step, @"^\w+\s+", "", Options);
                result.Add(new Plan("open", Requests.NormalizeTargets(apps)));
            }
            else if (Regex.IsMatch(step, @"^remind\s+me\b", Options))
            {
                var reminder = Regex.Match(step, @"^remind\s+me\s+to\s+(.+)\s+(in\s+.+)$", Options);
                if (!reminder.Success || string.IsNullOrWhiteSpace(reminder.Groups[1].Value) ||
                    !When.TryParse(reminder.Groups[2].Value, now, out var due, out _))
                    throw new ArgumentException("Give a reminder and a delay, like “remind me to stretch in 25 minutes”.");
                result.Add(new Plan("reminder", reminder.Groups[1].Value.Trim(), Next: due));
            }
            else throw new ArgumentException($"Step {i + 1} needs a local app, a note, a PC check or a reminder.");
            if (result.Count > 6) throw new ArgumentException("Keep workflows to six steps. Focus mode uses two.");
        }
        return result;
    }

    public static string SystemStatus()
    {
        var power = SystemInformation.PowerStatus;
        string battery = power.BatteryChargeStatus switch
        {
            BatteryChargeStatus.NoSystemBattery => "No battery",
            BatteryChargeStatus.Unknown => "Battery unavailable",
            _ => $"Battery {power.BatteryLifePercent:P0}"
        };
        if (power.PowerLineStatus == PowerLineStatus.Online) battery += " · Plugged in";
        const double gib = 1024d * 1024 * 1024;
        var memory = new ComputerInfo();
        string ram = $"{memory.AvailablePhysicalMemory / gib:F1} of {memory.TotalPhysicalMemory / gib:F1} GB RAM available";
        string disk = "D: unavailable";
        try
        {
            var drive = new DriveInfo("D");
            if (drive.IsReady) disk = $"D: {drive.AvailableFreeSpace / gib:F1} GB free";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return $"{DateTime.Now:ddd, d MMM · h:mm tt}\n{battery}\n{ram}\n{disk}";
    }
}
