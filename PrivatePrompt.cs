using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Dot;

// Keep account names, routine titles and error details inside a protected Dot window.
internal sealed class PrivatePrompt : Window
{
    internal PrivatePrompt(Window? owner, string message, string title, bool confirm)
    {
        Title = title;
        if (owner?.IsVisible == true) Owner = owner;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        WindowPrivacy.Protect(this);
        Topmost = true;
        Background = Brushes.Transparent;
        Width = 345;
        SizeToContent = SizeToContent.Height;

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 17 });
        stack.Children.Add(new ScrollViewer
        {
            MaxHeight = 230, Margin = new Thickness(0,10,0,17),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 }
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (confirm)
        {
            var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0,0,8,0) };
            actions.Children.Add(cancel);
            Loaded += (_,_) => cancel.Focus();
        }
        var accept = new Button { Content = confirm ? "Approve" : "OK", IsDefault = !confirm, IsCancel = !confirm, Style = (Style)FindResource("Solid") };
        accept.Click += (_,_) => DialogResult = true;
        actions.Children.Add(accept);
        stack.Children.Add(actions);
        Content = new Border
        {
            Background = Brushes.White, Padding = new Thickness(18), CornerRadius = new CornerRadius(17),
            BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Color.FromRgb(193,183,255)),
            Child = stack
        };
    }

    internal static void Inform(Window? owner, string message) =>
        new PrivatePrompt(owner, message, "Dot", false).ShowDialog();
    internal static bool Confirm(Window owner, string message, string title = "Dot") =>
        new PrivatePrompt(owner, message, title, true).ShowDialog() == true;
    internal static void CancelAll()
    {
        foreach (var prompt in Application.Current.Windows.OfType<PrivatePrompt>().Where(p => p.IsVisible).ToArray())
            prompt.Close();
    }
}
