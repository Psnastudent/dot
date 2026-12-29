using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Dot;

internal static class DesktopApps
{
    static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static string ChromePath => new[]
    {
        Programs,
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
    }.Where(Path.IsPathFullyQualified)
     .Select(root => Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe"))
     .FirstOrDefault(File.Exists) ?? "";

    public static string CodePath
    {
        get
        {
            var system = Path.Combine(Programs, "Microsoft VS Code", "Code.exe");
            return File.Exists(system) ? system : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe");
        }
    }
    public static string PaintPath
    {
        get
        {
            string sys = Path.Combine(Environment.SystemDirectory, "mspaint.exe");
            if (File.Exists(sys)) return sys;
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "mspaint.exe");
            return File.Exists(alias) ? alias : sys;
        }
    }
    public static string Office(string exe) => Path.Combine(Programs, "Microsoft Office", "root", "Office16", exe + ".exe");
    public static readonly string[] Windows = ["Word", "Excel", "PowerPoint", "VS Code", "VLC", "Task Manager", "Character Map"];

    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    public static string ChangeWindow(Plan step)
    {
        int command = step.Action switch { "maximize" => 3, "minimize" => 6, "restore" => 9, _ => throw new ArgumentException("Invalid action.") };
        if (!Windows.Contains(step.Text)) throw new ArgumentException("Choose a supported window.");
        string path = Requests.AppPath(step.Text);
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        try
        {
            foreach (var p in processes)
            {
                try
                {
                    var window = p.MainWindowHandle;
                    if (window != 0 && string.Equals(p.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)
                        && GetWindowThreadProcessId(window, out var pid) != 0 && pid == p.Id && ShowWindowAsync(window, command))
                        return $"Asked Windows to {step.Action} {step.Text}.";
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        finally { foreach (var p in processes) p.Dispose(); }
        throw new InvalidOperationException($"No accessible window for {step.Text}. Open the app first.");
    }
}
