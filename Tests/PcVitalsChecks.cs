using System;
using System.Linq;
using System.Threading;
using Dot.Briefing;

namespace Dot;

internal static class PcVitalsChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("PC vitals: " + message);
        }

        Check(PcVitals.CpuUsage(20, 30, 50, 50, 70, 70) == 50, "kernel time includes idle ticks");
        Check(PcVitals.CpuUsage(0, 0, 0, 10, 10, 0) == 0 &&
            PcVitals.CpuUsage(0, 0, 0, 0, 5, 5) == 100, "idle and fully occupied samples");
        Check(PcVitals.CpuUsage(1, 1, 1, 1, 1, 1) == null &&
            PcVitals.CpuUsage(1, 1, 1, 0, 2, 2) == null &&
            PcVitals.CpuUsage(0, 0, 0, 8, 1, 1) == null, "invalid CPU intervals are unavailable");
        Check(PcVitals.BatteryLevel(0, 0) == 0 && PcVitals.BatteryLevel(8, 64) == 64 &&
            PcVitals.BatteryLevel(128, 0) == null && PcVitals.BatteryLevel(255, 99) == null &&
            PcVitals.BatteryLevel(1, 255) == null, "zero, charging, absent and unknown battery");
        Check(PcVitals.DriveNames(@"c:\Windows\System32", @"D:\dot\out").SequenceEqual(["C:", "D:"]) &&
            PcVitals.DriveNames(@"D:\Windows", @"d:\dot").SequenceEqual(["D:"]) &&
            !PcVitals.DriveNames(@"\\server\share", "relative").Any(), "fixed drive candidates expose only unique letters");

        try
        {
            PcVitals.ReadAsync(new CancellationToken(true)).GetAwaiter().GetResult();
            throw new InvalidOperationException("PC vitals: ignored cancellation.");
        }
        catch (OperationCanceledException) { }

        var pc = PcVitals.ReadAsync(default).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        Check(pc.CpuPercent is null or (>= 0 and <= 100) &&
            pc.MemoryUsedPercent is null or (>= 0 and <= 100) &&
            pc.BatteryPercent is null or (>= 0 and <= 100) && pc.Uptime >= TimeSpan.Zero,
            "sample ranges");
        Check(pc.MemoryUsedPercent == null
            ? pc.AvailableGiB == null && pc.TotalGiB == null
            : pc.TotalGiB > 0 && pc.AvailableGiB >= 0 && pc.AvailableGiB <= pc.TotalGiB,
            "coherent physical memory readings");
        Check(pc.Drives.Count <= 2 && pc.Drives.All(d => d.Name.Length == 2 && d.Name[1] == ':' &&
            d.TotalGiB > 0 && d.FreeGiB >= 0 && d.FreeGiB <= d.TotalGiB), "drive bounds and privacy");
        Console.WriteLine("PASS on-demand Windows CPU, RAM, battery, uptime, fixed drive privacy and cancellation");
    }
}
