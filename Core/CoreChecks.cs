using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Dot.Core;

public static class CoreChecks
{
    public static void Run()
    {
        var friday = new DateTime(2026, 12, 11, 14, 25, 12);
        var monday = new DateTime(2026, 12, 14, 9, 0, 0);
        void CheckTime(string text, DateTime expected, string frequency = "once")
        {
            Check(When.TryParse(text, friday, out var next, out var repeat)
                && next == expected && repeat == frequency, $"Parsing '{text}' gave {next:O} {repeat}");
        }
        CheckTime("in 10 minutes", friday.AddMinutes(10));
        CheckTime("in an hour", friday.AddHours(1));
        CheckTime("in a day", friday.AddDays(1));
        CheckTime("in 5m", friday.AddMinutes(5));
        CheckTime("hourly", friday.AddHours(1), "hourly");
        CheckTime("at 2:25 pm", friday.Date.AddDays(1).AddHours(14).AddMinutes(25));
        CheckTime("today 17:30", friday.Date.AddHours(17).AddMinutes(30));
        CheckTime("Tomorrow   at 9am", friday.Date.AddDays(1).AddHours(9));
        CheckTime("12 AM tomorrow", friday.Date.AddDays(1));
        CheckTime("tomorrow at 12 pm", friday.Date.AddDays(1).AddHours(12));
        CheckTime("every weekday at 8", monday.AddHours(-1), "weekdays");
        CheckTime("9 AM on weekdays", monday, "weekdays");
        CheckTime("every Monday at 9 am", monday, "weekly");
        CheckTime("on monday at 9", monday);
        CheckTime("every friday at noon", friday.Date.AddDays(7).AddHours(12), "weekly");
        CheckTime("every day at 6 pm", friday.Date.AddHours(18), "daily");
        CheckTime("weekly", friday.AddDays(7), "weekly");
        CheckTime("2026-12-31 17:00", new DateTime(2026, 12, 31, 17, 0, 0));
        foreach (string invalid in new[] { "", "today", "today 9", "yesterday at 5 pm",
            "every 9 hours", "2026-02-30 11:00", "2025-05-12 23:59", "every banana at 8",
            "9 am and 8 pm", "noon pm", "0am", "13 pm", "24:00", "20:60", "9:7", "in 0 days",
            "in -1 hours", "in am", "in an hours", "in 900000000 weeks", "every monday at 9 pm tomorrow" })
            Check(!When.TryParse(invalid, friday, out _, out _), $"Unexpectedly accepted {invalid}");

        var directory = Directory.CreateTempSubdirectory("DotCoreChecks");
        try
        {
            string path = Path.Combine(directory.FullName, "schedules.dat");
            var store = new ScheduleStore(directory.FullName);
            var once = store.Add("reminder", "Private reminder", "", friday, "once");
            var paused = store.Add("reminder", "Test pause", "", friday, "once");
            store.SetEnabled(paused.Id, false);
            store.Add("briefing", "", "test@example.org", friday, "weekdays");
            store.Add("reminder", "hour", "", friday, "hourly");
            store.Add("reminder", "day", "", friday, "daily");
            store.Add("reminder", "week", "", friday, "weekly");
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("Private reminder"),
                "Plaintext reminder found on disk");
            var restarted = new ScheduleStore(directory.FullName);
            Check(restarted.TakeDue(friday.AddSeconds(-1)).Count == 0, "Early reminder");
            var sunday = friday.AddDays(2);
            var due = restarted.TakeDue(sunday);
            Check(due.Count == 5 && due.Contains(once) && due.All(j => j.Enabled), "Incorrect claim");
            var resumed = new ScheduleStore(directory.FullName);
            Check(resumed.TakeDue(sunday).Count == 0, "Repeated a claim after restart");
            Check(resumed.Jobs.Single(j => j.Repeat == "weekdays").Next == friday.AddDays(3),
                "Weekday recurrence fired on a weekend");
            Check(resumed.Jobs.Single(j => j.Repeat == "hourly").Next == sunday.AddHours(1)
                && resumed.Jobs.Single(j => j.Repeat == "daily").Next == sunday.AddDays(1)
                && resumed.Jobs.Single(j => j.Repeat == "weekly").Next == friday.AddDays(7),
                "Failed to coalesce overdue jobs");
            resumed.SetEnabled(paused.Id, true);
            Check(resumed.TakeDue(sunday).Single().Id == paused.Id, "Resume failed");
            foreach (var job in resumed.Jobs) resumed.Remove(job.Id);
            Check(new ScheduleStore(directory.FullName).Jobs.Count == 0, "Remove failed");

            File.WriteAllText(path, "invalid");
            try
            {
                _ = new ScheduleStore(directory.FullName);
                throw new Exception("Corrupted schedules loaded as valid");
            }
            catch (InvalidDataException) { }
            try
            {
                resumed.Add("reminder", "Should never be saved", "", friday, "once");
                throw new Exception("An external file change was ignored");
            }
            catch (IOException) { }
            Check(resumed.Jobs.Count == 0, "Failed update changed the in-memory schedule");
            Check(File.ReadAllText(path) == "invalid", "Corrupted file was overwritten");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
