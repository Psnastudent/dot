using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Briefing;

internal sealed record DriveSpace(string Name, double FreeGiB, double TotalGiB);

// A point-in-time reading. No background sampler, process enumeration or drive labels.
internal sealed record PcVitals(double? CpuPercent, double? MemoryUsedPercent,
    double? AvailableGiB, double? TotalGiB, int? BatteryPercent, bool? PluggedIn,
    IReadOnlyList<DriveSpace> Drives, TimeSpan Uptime)
{
    private const double GiB = 1024d * 1024 * 1024;

    internal static Task<PcVitals> ReadAsync(CancellationToken ct) => Task.Run(async () =>
    {
        double? cpu = null;
        if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            if (GetSystemTimes(out ulong idleNow, out ulong kernelNow, out ulong userNow))
                cpu = CpuUsage(idle, kernel, user, idleNow, kernelNow, userNow);
        }
        ct.ThrowIfCancellationRequested();

        double? used = null, available = null, total = null;
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory) && memory.Total > 0 && memory.Available <= memory.Total)
        {
            available = memory.Available / GiB;
            total = memory.Total / GiB;
            used = 100d * (memory.Total - memory.Available) / memory.Total;
        }

        int? battery = null;
        bool? plugged = null;
        if (GetSystemPowerStatus(out var power))
        {
            battery = BatteryLevel(power.Flags, power.Percent);
            plugged = power.AcLine switch { 0 => false, 1 => true, _ => null };
        }

        var drives = new List<DriveSpace>(2);
        foreach (string drive in DriveNames(Environment.SystemDirectory, AppContext.BaseDirectory))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = new DriveInfo(drive + "\\");
                if (info.DriveType != DriveType.Fixed || !info.IsReady) continue;
                long size = info.TotalSize;
                long free = info.AvailableFreeSpace;
                if (size > 0 && free >= 0 && free <= size)
                    drives.Add(new DriveSpace(drive, free / GiB, size / GiB));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Omit an inaccessible volume without losing the other readings.
            }
        }
        ct.ThrowIfCancellationRequested();
        return new PcVitals(cpu, used, available, total, battery, plugged, drives.AsReadOnly(),
            TimeSpan.FromMilliseconds((long)GetTickCount64()));
    }, ct);

    internal static double? CpuUsage(ulong idle, ulong kernel, ulong user,
        ulong idleNow, ulong kernelNow, ulong userNow)
    {
        if (idleNow < idle || kernelNow < kernel || userNow < user) return null;
        // GetSystemTimes includes idle ticks in the kernel counter.
        double elapsed = (double)(kernelNow - kernel) + (userNow - user);
        double idleTicks = idleNow - idle;
        if (elapsed == 0 || idleTicks > elapsed) return null;
        return 100d * (elapsed - idleTicks) / elapsed;
    }

    // Bit 7 means no battery. Windows also uses 255 for an unknown status or percentage.
    internal static int? BatteryLevel(byte flags, byte percent) =>
        (flags & 128) == 0 && percent <= 100 ? percent : null;

    internal static IEnumerable<string> DriveNames(string system, string app)
    {
        var seen = new HashSet<char>();
        foreach (string path in new[] { system, app })
        {
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) continue;
            char letter = char.ToUpperInvariant(path[0]);
            if (seen.Add(letter)) yield return letter + ":";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, ExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLine, Flags, Percent, Saver;
        public uint Remaining, Full;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
}
