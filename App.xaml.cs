using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows;

namespace Dot;

public partial class App : Application
{
    private Mutex? mutex;
    private EventWaitHandle? wake;
    private RegisteredWaitHandle? registration;
    private Bubble? bubble;
    private PanelWindow? panel;
    internal static FrameworkElement Art() =>
        (FrameworkElement)LoadComponent(new Uri("/Dot;component/Aurora.xaml", UriKind.Relative));
    void PopupLoaded(object sender, RoutedEventArgs e) => WindowPrivacy.ProtectPopup(sender,e);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WindowPrivacy.RegisterPopups();
        if (System.Reflection.Assembly.GetEntryAssembly() != typeof(App).Assembly) return;
        const string name = @"Local\Dot.Desktop.52DF7D53";
        wake = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".wake");
        mutex = new Mutex(false, name, out bool first);
        if (!first)
        {
            wake.Set();
            Shutdown();
            return;
        }

        var folder = Path.Combine(AppContext.BaseDirectory, "data", WindowsIdentity.GetCurrent().User!.Value);
        try
        {
            // Keep Dot's files, including temporary work of child processes, beside the installed app.
            var temp = Directory.CreateDirectory(Path.Combine(folder, "tmp")).FullName;
            Environment.SetEnvironmentVariable("TEMP", temp);
            Environment.SetEnvironmentVariable("TMP", temp);
            var prefs = Preferences.Load(folder);
            panel = new PanelWindow(folder, prefs);
            bubble = new Bubble(panel, prefs);
            MainWindow = bubble;
            bubble.Show();
            bubble.InitializeShortcuts();
            panel.InitializeDesktop(bubble);
            registration = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) =>
                Dispatcher.BeginInvoke(bubble.OpenPanel), null, Timeout.Infinite, false);
            if (!e.Args.Contains("--quiet")) bubble.OpenPanel();
        }
        catch (Exception error)
        {
            PrivatePrompt.Inform(null, $"Dot could not start.\n\n{error.Message}\n\nLocal data is in {folder}.");
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        StopAppearanceTracking();
        registration?.Unregister(null);
        wake?.Dispose();
        mutex?.Dispose();
        panel?.Dispose();
        bubble?.Dispose();
        base.OnExit(e);
    }
}
