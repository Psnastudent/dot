using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Dot;

// Windows owns tray balloons and toasts, so Dot cannot exclude those from a shared screen.
// Show a non-activating, short-lived Dot window on the same display instead.
internal sealed class ReminderWindow : Window
{
    readonly TextBlock heading = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    readonly TextBlock content = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0,5,0,0), TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 72 };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(7) };
    internal event Action? OpenRequested;

    internal ReminderWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        Topmost = true;
        Width = 312;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowPrivacy.Protect(this);
        var icon = App.Art();
        icon.Width = icon.Height = 29;
        icon.Margin = new Thickness(0,0,11,0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var body = new StackPanel();
        body.Children.Add(heading);
        body.Children.Add(content);
        var row = new DockPanel();
        row.Children.Add(icon);
        row.Children.Add(body);
        Content = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Color.FromRgb(189,178,253)),
            Padding = new Thickness(13), Child = row, Cursor = System.Windows.Input.Cursors.Hand
        };
        timer.Tick += (_,_) => Dismiss();
        MouseLeftButtonUp += (_,_) => { Dismiss(); OpenRequested?.Invoke(); };
        MouseRightButtonUp += (_,_) => Dismiss();
        Closed += (_,_) => timer.Stop();
    }

    internal void Present(string title, string message, Rect area, double orbTop)
    {
        heading.Text = title;
        content.Text = message;
        Left = Math.Max(area.Left, area.Right - Width - 18);
        Top = orbTop < area.Top + area.Height / 2 ? area.Bottom - 155 : area.Top + 18;
        if (!IsVisible) Show();
        timer.Stop();
        timer.Start();
    }

    internal void Dismiss()
    {
        timer.Stop();
        if (IsVisible) Hide();
    }
}
