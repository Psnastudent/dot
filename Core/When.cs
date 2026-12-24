using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Dot.Core;

/// <summary>Accept only complete, supported time expressions. Do not guess at extra text.</summary>
public static class When
{
    private const string Weekday = @"(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday)";
    private const string Day = @"(?<day>today|tomorrow|[0-9]{4}-[0-9]{2}-[0-9]{2}|" +
        @"(?:every |next )?" + Weekday + @"|daily|every day|weekdays|every weekday|weekly|every week)";
    private const string Time = @"(?:at )?(?<clock>noon|midnight|[0-9]{1,2}(?::[0-9]{2})?(?: ?[ap]\.?m\.?)?)";
    private static readonly Regex Calendar = new(
        @"\A(?:(?:on )?" + Day + "(?: " + Time + ")?|" + Time + "(?: (?:on )?" + Day + @")?)\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex Relative = new(
        @"\Ain (?:(?<n>[0-9]+) ?(?<unit>s|secs?|seconds?|m|mins?|minutes?|h|hrs?|hours?|days?|weeks?)|" +
        @"a (?<unit>second|minute|day|week)|an (?<unit>hour))\z",
        RegexOptions.NonBacktracking);

    public static bool TryParse(string input, DateTime now, out DateTime next, out string repeat)
    {
        next = default;
        repeat = "once";
        if (string.IsNullOrWhiteSpace(input) || input.Length > 120) return false;
        string text = Regex.Replace(input.Trim().ToLowerInvariant(), @"\s+", " ");
        now = DateTime.SpecifyKind(now, DateTimeKind.Unspecified);
        try
        {
            if (text is "hourly" or "every hour")
            {
                next = now.AddHours(1);
                repeat = "hourly";
                return true;
            }
            Match duration = Relative.Match(text);
            if (duration.Success)
            {
                var raw = duration.Groups["n"].Value;
                int n = 1;
                if (raw.Length > 0 && (!int.TryParse(raw, out n) || n <= 0)) return false;
                next = duration.Groups["unit"].Value[0] switch
                {
                    's' => now.AddSeconds(n),
                    'm' => now.AddMinutes(n),
                    'h' => now.AddHours(n),
                    'd' => now.AddDays(n),
                    _ => now.AddDays(n * 7.0)
                };
                return true;
            }

            Match calendar = Calendar.Match(text);
            if (!calendar.Success) return false;
            string day = calendar.Groups["day"].Value;
            string clock = calendar.Groups["clock"].Value;
            repeat = day switch
            {
                "daily" or "every day" => "daily",
                "weekdays" or "every weekday" => "weekdays",
                "weekly" or "every week" => "weekly",
                _ when day.StartsWith("every ", StringComparison.Ordinal) => "weekly",
                _ => "once"
            };
            var time = now.TimeOfDay;
            if (clock.Length == 0 ? repeat == "once" : !TryClock(clock, out time)) return false;
            next = now.Date + time;
            if (day == "today") return next > now;
            if (day == "tomorrow") { next = next.AddDays(1); return true; }
            if (day.Length > 0 && char.IsDigit(day[0]))
            {
                if (!DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date)) return false;
                next = date + time;
                return next > now;
            }
            string weekday = day[(day.LastIndexOf(' ') + 1)..];
            if (Enum.TryParse<DayOfWeek>(weekday, ignoreCase: true, out var target))
            {
                int delta = ((int)target - (int)now.DayOfWeek + 7) % 7;
                if (delta == 0 && (next <= now || day.StartsWith("next ", StringComparison.Ordinal))) delta = 7;
                next = next.AddDays(delta);
                return true;
            }
            if (next <= now) next = next.AddDays(repeat == "weekly" ? 7 : 1);
            if (repeat == "weekdays") next = ScheduleStore.SkipWeekend(next);
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private static bool TryClock(string clock, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        if (clock == "midnight") return true;
        if (clock == "noon") { time = TimeSpan.FromHours(12); return true; }
        clock = clock.Replace(" ", "").Replace(".", "");
        bool meridiem = clock.EndsWith('m');
        string[] parts = (meridiem ? clock[..^2] : clock).Split(':');
        int hour = int.Parse(parts[0], CultureInfo.InvariantCulture);
        int minute = parts.Length == 2 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
        if (hour > 23 || minute > 59 || (meridiem && (hour < 1 || hour > 12))) return false;
        if (meridiem) hour = (hour % 12) + (clock[^2] == 'p' ? 12 : 0);
        time = new TimeSpan(hour, minute, 0);
        return true;
    }
}
