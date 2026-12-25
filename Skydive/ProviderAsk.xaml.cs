using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Dot.Capture;
using Dot.Google;

namespace Dot.Skydive;

public partial class ProviderAsk : UserControl, IDisposable
{
    SkydiveWatch watch = null!;
    ProviderBrowser browser = null!;
    internal Func<string, Task<bool>>? DirectAttachOverride { get; set; }
    internal Func<CancellationToken, Task<ScreenShot?>>? CaptureOverride { get; set; }
    internal string Provider { get; private set; } = "";
    internal bool IsWide { get; private set; }
    string Label => Provider == "OpenAI" ? "ChatGPT" : Provider;
    string verified = "";
    Func<bool> available = null!;
    Action<string> audit = null!;
    Action refresh = null!, refreshAccounts = null!;
    GoogleService google = null!;
    CancellationTokenSource? operation;
    int operations;
    internal bool IsSending => operations > 0;
    bool Active => IsVisible && Provider.Length > 0 && available();
    bool CanWatch() => Active && verified.Length != 0 && WindowPrivacy.Enabled && WindowPrivacy.Available;
    static Visibility Show(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    public ProviderAsk() => InitializeComponent();

    internal void Initialize(Preferences preferences, GoogleService service, Action saveSettings,
        Action<string> log, Func<bool> enabled, Action transferChanged, Action refreshGoogle, string? webDataDirectory = null)
    {
        _ = preferences;
        _ = saveSettings;
        google = service;
        audit = log;
        available = enabled;
        refresh = transferChanged;
        refreshAccounts = refreshGoogle;
        watch = new SkydiveWatch(CanWatch, audit);
        watch.Changed += UpdateWatch;
        browser = new ProviderBrowser(WebHost, UpdateBrowserUrl, msg => Status.Text = msg, audit)
        {
            UserDataFolder = webDataDirectory ?? ""
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopScreenWatch(); };
    }

    internal void SetBrowserTestsOffline() => browser.EmbeddedBrowserEnabled = false;

    internal void Enter(string provider)
    {
        Provider = provider;
        IsWide = false;
        ExpandButton.Content = "Wide";
        Heading.Text = Label;
        AccountTitle.Text = Label + " account";
        Website.Content = "System browser";
        BrowserHint.Text = "Virtual browser keeps your " + Label + " session signed in inside Dot on this PC.";
        BrowserPlaceholderTitle.Text = Label + " virtual browser";
        BrowserPlaceholderUrl.Text = ProviderBrowserPolicy.HomeUrl(provider);
        BrowserPlaceholder.Visibility = Visibility.Visible;
        _ = browser.ShowProviderAsync(provider);
        ShowComposer();
    }

    internal void Leave(bool keepWindowSize = false)
    {
        operation?.Cancel();
        operation = null;
        StopScreenWatch();
        browser?.ClosePopups();
        if (!keepWindowSize)
        {
            IsWide = false;
            if (Window.GetWindow(this) is PanelWindow win) win.SetProviderWide(false);
        }
        Email.Clear();
        Identity.Text = "";
        Provider = "";
        Sheet.Visibility = Visibility.Collapsed;
        ShowBusy(false);
    }

    void ShowComposer()
    {
        Email.Clear();
        Sheet.Visibility = Visibility.Collapsed;
        Compose.Visibility = Visibility.Visible;
        UpdateWatch();
        Status.Text = "Use Take screenshot or Attach screenshot to insert directly into " + Label + ".";
    }

    void UpdateBrowserUrl(string url)
    {
        BrowserHost.Text = ProviderBrowserPolicy.HostBadge(url);
        BrowserBack.IsEnabled = browser?.CanGoBack == true;
        if (browser?.IsReady == true) BrowserPlaceholder.Visibility = Visibility.Collapsed;
    }

    void ExpandClick(object sender, RoutedEventArgs e)
    {
        IsWide = !IsWide;
        ExpandButton.Content = IsWide ? "Compact" : "Wide";
        if (Window.GetWindow(this) is PanelWindow win) win.SetProviderWide(IsWide);
    }

    void BrowserBackClick(object sender, RoutedEventArgs e) => browser?.GoBack();
    async void BrowserHomeClick(object sender, RoutedEventArgs e) { if (Active) await browser.GoHomeAsync(); }
    void BrowserReloadClick(object sender, RoutedEventArgs e) => browser?.Reload();

    void ShowBusy(bool busy)
    {
        Compose.IsEnabled = Sheet.IsEnabled = !busy;
        Cancel.Visibility = Show(busy);
    }

    async Task RunAsync(string action, Func<CancellationToken, Task> task)
    {
        if (!Active || operation != null) return;
        using var session = new CancellationTokenSource();
        operation = session;
        operations++;
        ShowBusy(true);
        refresh();
        audit(action + " started");
        try
        {
            await task(session.Token);
            session.Token.ThrowIfCancellationRequested();
            audit(action + " completed");
        }
        catch (Exception ex)
        {
            bool cancelled = session.IsCancellationRequested || ex is OperationCanceledException;
            audit(action + (cancelled ? " stopped" : " failed"));
            if (operation == session)
                Status.Text = cancelled ? "Stopped."
                    : ex is InvalidOperationException or ArgumentException ? ex.Message : "Could not attach image. Try again.";
        }
        finally
        {
            operations--;
            if (operation == session) { operation = null; ShowBusy(false); }
            refresh();
        }
    }

    void CancelClick(object sender, RoutedEventArgs e) => operation?.Cancel();

    void UpdateWatch()
    {
        bool running = watch.IsWatching, paused = watch.IsPaused;
        WatchButton.Content = running ? "Pause" : paused ? "Resume" : "Watch window";
        WatchButton.IsEnabled = verified.Length > 0;
        SendWatch.Visibility = Show(running);
        StopWatch.Visibility = Show(running || paused);
        if (running && watch.Status.Length > 0) Status.Text = watch.Status;
    }

    internal void StopScreenWatch() => watch?.Stop();
    void StopClick(object sender, RoutedEventArgs e) => StopScreenWatch();

    async void WatchClick(object sender, RoutedEventArgs e)
    {
        if (watch.IsWatching) { watch.Pause(); return; }
        if (!Active || operation != null || !Compose.IsVisible) return;
        WindowPrivacy.VerifyAll();
        if (!CanWatch()) { Status.Text = "Verify Gmail under Account → Watch access first."; return; }
        if (watch.IsPaused) await watch.ResumeAsync();
        else await watch.StartAsync();
        if (watch.IsWatching) Status.Text = "Watching active window locally. Click Attach screen to insert into " + Label + ".";
    }

    async void CaptureClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Compose.IsVisible || operation != null) return;
        string provider = Provider;
        await RunAsync("Direct region screenshot", async ct =>
        {
            ScreenShot? shot;
            if (CaptureOverride != null)
                shot = await CaptureOverride(ct);
            else if (Window.GetWindow(this) is PanelWindow win)
                shot = await win.PickScreenForProviderAsync(ct);
            else
                shot = await ScreenPicker.PickAsync(ct);

            if (shot == null)
            {
                if (!ct.IsCancellationRequested) Status.Text = "Screenshot cancelled.";
                return;
            }
            if (ct.IsCancellationRequested || !Active || provider != Provider)
            {
                Clear(shot);
                return;
            }
            await AttachScreenshotAsync(shot);
        });
    }

    async void AttachClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Compose.IsVisible || operation != null || !Attach.IsEnabled) return;
        string provider = Provider;
        string? path = PrivatePicker.Choose(Window.GetWindow(this), "Choose a screenshot", [".png", ".jpg", ".jpeg"]);
        if (path == null || !Active || provider != Provider || !Compose.IsVisible) return;
        await RunAsync("Direct screenshot attach", async ct =>
        {
            var shot = await Task.Run(() => LoadImage(path), ct);
            if (ct.IsCancellationRequested || !Active || provider != Provider) { Clear(shot); return; }
            await AttachScreenshotAsync(shot);
        });
    }

    async void SendWatchClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Compose.IsVisible || operation != null || !watch.IsWatching) return;
        WindowPrivacy.VerifyAll();
        if (!CanWatch() || !watch.IsWatching) { Status.Text = "Watch needs verified private mode."; return; }
        string provider = Provider;
        await RunAsync("Direct watched screen attach", async ct =>
        {
            var shot = await watch.CaptureAsync(ct);
            if (ct.IsCancellationRequested || !CanWatch() || !watch.IsWatching || provider != Provider)
            {
                Clear(shot);
                throw new OperationCanceledException();
            }
            await AttachScreenshotAsync(shot);
        });
    }

    internal async Task<bool> AttachScreenshotAsync(ScreenShot shot)
    {
        try
        {
            string b64 = Convert.ToBase64String(shot.Bytes);
            bool inserted = DirectAttachOverride != null
                ? await DirectAttachOverride(b64)
                : await browser.SendToPageAsync(b64, null);
            Status.Text = inserted
                ? "Attached screenshot to " + Label + "."
                : "Open a signed-in chat on " + Label + " first, then try again.";
            audit(Provider + (inserted ? " screenshot attached" : " screenshot attach skipped"));
            return inserted;
        }
        finally { Clear(shot); }
    }

    internal static ScreenShot LoadImage(string path)
    {
        LocalAttachment.CheckLocalPath(path);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
            throw new ArgumentException("Choose a PNG or JPEG screenshot.");
        using var source = new System.Drawing.Bitmap(path);
        if ((long)source.Width * source.Height > 24_000_000) throw new ArgumentException("Choose a smaller image.");
        // Flatten transparency on a fresh surface. No source metadata or hidden pixels are forwarded.
        double scale = Math.Min(1, 960d / Math.Max(source.Width, source.Height));
        using var copy = new System.Drawing.Bitmap(Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)), System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(copy))
        {
            g.Clear(System.Drawing.Color.White);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, 0, 0, copy.Width, copy.Height);
        }
        return ScreenPicker.Encode(copy);
    }

    static void Clear(ScreenShot? shot)
    {
        if (shot != null) CryptographicOperations.ZeroMemory(shot.Bytes);
    }

    public void Dispose()
    {
        SignOut();
        Leave();
        browser?.Dispose();
        watch?.Dispose();
    }
}
