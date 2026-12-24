using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Dot;

internal static class PickerChecks
{
    [DllImport("user32.dll")]
    static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);

    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("Private picker failure: " + name);
    }

    static IEnumerable<T> Find<T>(DependencyObject root)
    {
        foreach (var node in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (node is T item) yield return item;
            foreach (var nested in Find<T>(node)) yield return nested;
        }
    }

    static void WaitFor(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(4))
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Check(ready(), "folder listing timed out");
    }

    internal static void Run(PanelWindow panel, string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "Test picker")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "Subfolder")).FullName;
        var file = Path.Combine(root, "A note.TXT");
        var other = Path.Combine(root, "example.csv");
        var link = Path.Combine(root, "ignored.lnk");
        File.WriteAllText(file, "Fixture only");
        File.WriteAllText(other, "A,B");
        File.WriteAllText(link, "Inert dummy extension");
        PrivatePicker Picker(string[] types, bool folders = false) => new(panel, "Choose a local item", types, folders, root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -10000, Left = -10000,
            Topmost = false, ShowActivated = false
        };
        void Reject(PrivatePicker picker, string value)
        {
            try { picker.Validate(value, out _); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Private picker accepted an unsupported path.");
        }
        void Click(PrivatePicker picker, string label) =>
            Find<Button>(picker).Single(b => b.Content as string == label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var choose = Picker([".txt"]);
        try
        {
            choose.Show();
            nint handle = new WindowInteropHelper(choose).Handle;
            Check(!choose.ShowInTaskbar && GetWindowDisplayAffinity(handle, out uint a) && a == 0x11, "capture policy");
            var list = Find<ListBox>(choose).Single();
            WaitFor(() => list.Items.Count >= 2);
            Check(list.Items.Count == 2 && (string)((ListBoxItem)list.Items[0]).Tag == folder, "folder and one matching file");
            foreach (string raw in new[] { "relative.txt", @"\\host\share\x.txt", @"\\?\D:\x.txt", "//host/share", @"D:relative",
                file + ":data", file + "\\", Path.Combine(root, "CON.txt"), Path.Combine(folder, "..", "A note.TXT"), other, link })
                Reject(choose, raw);
            var input = Find<TextBox>(choose).Single();
            input.Text = "\"" + file + "\"";
            Click(choose, "Open");
            Check(!choose.IsVisible && choose.SelectedPath == file, "pasted quoted full path");
        }
        finally { if (choose.IsVisible) choose.Close(); }

        var all = Picker([]);
        try
        {
            Check(all.Validate(other, out bool dir) == other && !dir, "empty extension list");
            Reject(all, link);
            all.Show();
            PrivatePicker.CancelAll();
            Check(!all.IsVisible && all.SelectedPath == null, "hide all while folder is loading");
        }
        finally { if (all.IsVisible) all.Close(); }

        var folders = Picker([], true);
        try
        {
            folders.Show();
            Reject(folders, file);
            var list = Find<ListBox>(folders).Single();
            WaitFor(() => list.Items.Count == 1);
            list.SelectedIndex = 0;
            Click(folders, "Choose folder");
            Check(folders.SelectedPath == folder && !folders.IsVisible, "folder selection");
        }
        finally { if (folders.IsVisible) folders.Close(); }
        Console.WriteLine("PASS private picker, local path checks, folder selection and hide all");
    }
}
