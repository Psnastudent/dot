using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TextRun = System.Windows.Documents.Run;
using System.Windows.Input;
using System.Windows.Media;

namespace Dot;

// File names, navigation and validation errors stay inside one protected Dot window.
// No shell previews, recent-file history, external icons or native open dialog.
internal sealed class PrivatePicker : Window
{
    const int Limit = 500;
    const FileAttributes Unavailable = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)0x40000 | (FileAttributes)0x400000; // Recall on open or data access
    static readonly Regex Device = new(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly HashSet<string> Shortcuts = new(StringComparer.OrdinalIgnoreCase)
        { ".lnk", ".url", ".website", ".pif", ".scf", ".appref-ms" };

    readonly bool folder;
    readonly HashSet<string> types;
    readonly Button up = new() { Content = "Up", Margin = new Thickness(0,0,7,0) };
    readonly TextBlock status = new() { Margin = new Thickness(0,8,0,9) };
    readonly ListBox items = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly TextBox path = new() { MaxLength = 32760, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Button accept = new();
    string current = "";
    internal string? SelectedPath { get; private set; }
    bool fromList;
    CancellationTokenSource? listing;

    internal static string? Choose(Window owner, string title, string[] extensions, bool folder = false)
    {
        var picker = new PrivatePicker(owner, title, extensions, folder);
        picker.ShowDialog();
        return picker.SelectedPath;
    }

    internal static void CancelAll()
    {
        foreach (var picker in Application.Current.Windows.OfType<PrivatePicker>().Where(w => w.IsVisible).ToArray())
            picker.Close();
    }

    internal PrivatePicker(Window owner, string title, string[] extensions, bool folder, string initial = @"D:\")
    {
        this.folder = folder;
        types = new HashSet<string>(extensions.Select(ext => "." + ext.TrimStart('*','.')), StringComparer.OrdinalIgnoreCase);
        Title = title;
        if (owner.IsVisible) Owner = owner;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        WindowPrivacy.Protect(this);
        Topmost = true;
        Background = Brushes.Transparent;
        Foreground = (Brush)FindResource("Ink");
        FontFamily = owner.FontFamily;
        FontSize = 14;
        Width = 422;
        Height = Math.Min(520, SystemParameters.WorkArea.Height - 16);
        UseLayoutRounding = true;

        var body = new DockPanel();
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Heading") });
        string filter = folder ? "Folders only" : types.Count == 0 ? "All files" : string.Join("  ", types);
        header.Children.Add(new TextBlock { Text = filter, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Violet"), FontSize = 12, Margin = new Thickness(0,5,0,3) });
        header.Children.Add(new TextBlock { Text = "Local fixed drives only. No network paths, shortcuts, linked folders or online-only files.",
            Style = (Style)FindResource("Muted"), Margin = new Thickness(0,0,0,11) });
        var address = new DockPanel { Margin = new Thickness(0,0,0,9) };
        var go = new Button { Content = "Go", Margin = new Thickness(7,0,0,0) };
        DockPanel.SetDock(go, Dock.Right);
        address.Children.Add(up);
        address.Children.Add(go);
        AutomationProperties.SetName(path, "Local path");
        address.Children.Add(path);
        header.Children.Add(address);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);

        var footer = new StackPanel();
        status.Style = (Style)FindResource("Muted");
        footer.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0,0,8,0) };
        accept.Style = (Style)FindResource("Solid");
        accept.Content = folder ? "Choose folder" : "Open";
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);

        ScrollViewer.SetHorizontalScrollBarVisibility(items, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(items, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(items, folder ? "Folders" : "Folders and matching files");
        body.Children.Add(new Border { Style = (Style)FindResource("Box"), Padding = new Thickness(5), Margin = new Thickness(0), Child = items });
        Content = new Border { Child = body, Background = Brushes.White, CornerRadius = new CornerRadius(19),
            BorderBrush = new SolidColorBrush(Color.FromRgb(193,183,255)), BorderThickness = new Thickness(2), Padding = new Thickness(17) };

        Loaded += (_,_) => { path.Text = initial; Open(false); path.Focus(); path.SelectAll(); };
        Closed += (_,_) => { listing?.Cancel(); listing = null; };
        up.Click += (_,_) => ParentFolder();
        go.Click += (_,_) => Open(false);
        cancel.Click += (_,_) => Close();
        accept.Click += (_,_) => Open(true);
        path.TextChanged += (_,_) =>
        {
            if (fromList) return;
            items.SelectedItem = null;
            Message("Paste a full path and press Enter to open it.");
        };
        items.SelectionChanged += (_,_) =>
        {
            if (items.SelectedItem is not ListBoxItem { Tag: string selected }) return;
            fromList = true;
            path.Text = selected;
            path.CaretIndex = selected.Length;
            fromList = false;
        };
        items.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(items, source) is ListBoxItem item)
            {
                items.SelectedItem = item;
                e.Handled = true;
                Open(false);
            }
        };
        PreviewKeyDown += KeyPressed;
    }

    void KeyPressed(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) Close();
        else if (key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { path.Focus(); path.SelectAll(); }
        else if (key == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt || key == Key.Back && items.IsKeyboardFocusWithin)
            ParentFolder();
        else if (key == Key.Enter && (path.IsKeyboardFocusWithin || items.IsKeyboardFocusWithin))
        {
            if (!e.IsRepeat) Open(Keyboard.Modifiers == ModifierKeys.Control);
        }
        else return;
        e.Handled = true;
    }

    void ParentFolder()
    {
        if (current.Length > 0 && Directory.GetParent(current) is { } parent)
        {
            path.Text = parent.FullName;
            Open(false);
        }
    }

    void Message(string text, bool error = false)
    {
        status.Text = text;
        status.Foreground = error ? Brushes.SaddleBrown : (Brush)FindResource("Secondary");
    }

    // Validate each component from the drive outwards before accessing its children.
    // Recheck on selection because a listed item may have changed since navigation.
    internal string Validate(string input, out bool directory)
    {
        string value = input.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        value = value.Replace('/', '\\');
        if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] != '\\' ||
            value.IndexOf(':', 2) >= 0 || new DriveInfo(value[..3]).DriveType != DriveType.Fixed)
            throw new ArgumentException("Enter a full path on a local fixed drive.");
        string full = value[..3];
        directory = true;
        foreach (string part in value[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!directory || !ValidName(part)) throw new ArgumentException("Check the path. Device names, shortcuts and relative paths are unavailable.");
            full = Path.Combine(full, part);
            FileAttributes attributes = File.GetAttributes(full);
            if ((attributes & Unavailable) != 0) throw new ArgumentException("Choose a local file or folder outside links and online storage.");
            directory = (attributes & FileAttributes.Directory) != 0;
        }
        if (!directory && (folder || value.EndsWith('\\') || !Allowed(full)))
            throw new ArgumentException(folder ? "Choose a folder." : "Choose a file of one of the listed types.");
        return full;
    }

    static bool ValidName(string name) => !name.EndsWith('.') && !name.EndsWith(' ') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Device.IsMatch(name) &&
        !Shortcuts.Contains(Path.GetExtension(name)) && !name.Any(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069');

    bool Allowed(string file) => !folder && (types.Count == 0 || types.Contains(Path.GetExtension(file)));

    IEnumerable<(string Name, bool Folder)> List(string root, CancellationToken token)
    {
        var options = new EnumerationOptions { AttributesToSkip = Unavailable | FileAttributes.System | FileAttributes.Hidden, IgnoreInaccessible = false };
        foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (ValidName(item.Name) && (item is DirectoryInfo || Allowed(item.Name)))
                yield return (item.Name, item is DirectoryInfo);
        }
    }

    async void Open(bool choose)
    {
        using var session = new CancellationTokenSource();
        listing?.Cancel();
        listing = session;
        try
        {
            string target = Validate(path.Text, out var directory);
            if (!directory || folder && choose)
            {
                SelectedPath = target;
                Close();
                return;
            }
            current = target;
            path.Text = current;
            up.IsEnabled = current.Length > 3;
            items.Items.Clear();
            Message("Reading folder…");
            var rows = await Task.Run(() => List(target, session.Token).Take(Limit + 1)
                .OrderByDescending(entry => entry.Folder).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray(), session.Token);
            if (listing != session || session.IsCancellationRequested) return;
            foreach (var entry in rows.Take(Limit))
            {
                var label = new TextBlock { TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
                label.Inlines.Add(new TextRun(entry.Folder ? "\uE8B7  " : "\uE8A5  ")
                    { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = (Brush)FindResource("Violet") });
                label.Inlines.Add(new TextRun(entry.Name));
                var row = new ListBoxItem { Content = label, Padding = new Thickness(7,5,7,5), Tag = Path.Combine(target, entry.Name) };
                TextSearch.SetText(row, entry.Name);
                AutomationProperties.SetName(row, entry.Name);
                items.Items.Add(row);
            }
            Message(rows.Length > Limit ? $"Showing {Limit} items. Paste a full path for others." :
                rows.Length == 0 ? "No matching items. You can paste a full path above." :
                "Double-click to open. Press Ctrl + L to paste a full path.");
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        catch (ArgumentException ex) { if (listing == session) Message(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            if (listing == session) Message("Can’t access that location. Check the path and permissions.", true);
        }
        finally { if (listing == session) listing = null; }
    }
}
