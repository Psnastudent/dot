using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace Dot.Core;

public record Job(string Id, string Action, string Text, string Account, DateTime Next,
    string Repeat, bool Enabled = true);

/// <summary>Single desktop instance. Dates are wall-clock times in the PC's local zone.</summary>
public sealed class ScheduleStore
{
    private readonly string path;
    private readonly Lock gate = new();
    private Job[] jobs = [];
    private byte[]? saved;

    public ScheduleStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        path = Path.Combine(dataDirectory, "schedules.dat");
        try { saved = File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return; }

        const string error = "Dot could not read schedules.dat. The file was left untouched. " +
            "Use the original Windows profile or restore a working copy.";
        try
        {
            var json = ProtectedData.Unprotect(saved, null, DataProtectionScope.CurrentUser);
            var loaded = JsonSerializer.Deserialize<Job[]>(json);
            if (loaded == null || loaded.Any(j => j == null || !Valid(j)) ||
                loaded.DistinctBy(j => j.Id).Count() != loaded.Length)
                throw new InvalidDataException(error);
            jobs = loaded;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new InvalidDataException(error, ex);
        }
    }

    public IReadOnlyList<Job> Jobs
    {
        get { lock (gate) return Array.AsReadOnly(jobs); }
    }

    private static bool Valid(Job job) =>
        !string.IsNullOrWhiteSpace(job.Id) && !string.IsNullOrWhiteSpace(job.Action) &&
        job.Text != null && job.Account != null && job.Next != default &&
        job.Repeat is "once" or "hourly" or "daily" or "weekdays" or "weekly";

    public Job Add(string action, string text, string account, DateTime next, string repeat)
    {
        next = DateTime.SpecifyKind(next, DateTimeKind.Unspecified);
        if (repeat == "weekdays") next = SkipWeekend(next);
        var job = new Job(Guid.NewGuid().ToString("N"), action, text, account, next, repeat);
        if (!Valid(job)) throw new ArgumentException("Invalid task or schedule.");
        lock (gate) Save(jobs.Append(job));
        return job;
    }

    public void Remove(string id)
    {
        lock (gate) Save(jobs.Where(j => j.Id != id));
    }

    public void SetEnabled(string id, bool enabled)
    {
        lock (gate) Save(jobs.Select(j => j.Id == id ? j with { Enabled = enabled } : j));
    }

    public IReadOnlyList<Job> TakeDue(DateTime now, Func<Job,bool>? allowed = null)
    {
        lock (gate)
        {
            var due = jobs.Where(j => j.Enabled && j.Next <= now && (allowed == null || allowed(j))).ToArray();
            if (due.Length == 0) return due;
            // Commit first so a restart cannot launch a task twice.
            var pending = jobs.Except(due);
            var recurring = due.Where(j => j.Repeat != "once")
                .Select(j => j with { Next = Advance(j, now) });
            Save(pending.Concat(recurring));
            return due;
        }
    }

    internal static DateTime SkipWeekend(DateTime time) => time.DayOfWeek switch
    {
        DayOfWeek.Saturday => time.AddDays(2),
        DayOfWeek.Sunday => time.AddDays(1),
        _ => time
    };

    private static DateTime Advance(Job job, DateTime now)
    {
        // Preserve the scheduled clock after a late wake-up, skipping any missed runs.
        long period = job.Repeat switch
        {
            "hourly" => TimeSpan.TicksPerHour,
            "weekly" => 7 * TimeSpan.TicksPerDay,
            _ => TimeSpan.TicksPerDay
        };
        long steps = (now - job.Next).Ticks / period + 1;
        var next = job.Next.AddTicks(steps * period);
        return job.Repeat == "weekdays" ? SkipWeekend(next) : next;
    }

    private void Save(IEnumerable<Job> changed)
    {
        Job[] updated = changed.OrderBy(j => j.Next).ToArray();
        byte[] encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(updated),
            null, DataProtectionScope.CurrentUser);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            if (saved != null && !saved.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
                throw new IOException("The schedule file changed outside Dot. Restart Dot before editing it.");
            File.Move(temp, path, overwrite: saved != null);
            jobs = updated;
            saved = encrypted;
        }
        finally { File.Delete(temp); }
    }
}
