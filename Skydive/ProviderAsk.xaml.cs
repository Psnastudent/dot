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
    sealed record ImageReview(ScreenShot Image, string Provider, string Page, bool FromWatch);
    ImageReview? review;
    internal Func<string, string?, Task<bool>>? DirectAttachOverride { get; set; }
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
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            StopScreenWatch();
            DiscardReview();
        };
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
        BrowserHint.Text = $"Sign in to {Label} directly on its page. Dot stores the browser profile on D:. Gmail verification for Watch is separate.";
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
        DiscardReview();
        StopScreenWatch();
        browser?.Leave();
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
        Status.Text = verified.Length == 0 ? "For Watch, open Account → Watch access." : "Review each screenshot before attaching.";
    }

    void UpdateBrowserUrl(string url)
    {
        if (review != null && review.Page != url)
        {
            DiscardReview();
            Status.Text = "The page changed. Select the image again.";
        }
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
        if (!running && review?.FromWatch == true) DiscardReview();
        if (review == null && watch.Status.Length > 0) Status.Text = watch.Status;
    }

    internal void StopScreenWatch()
    {
        watch?.Stop();
        if (review?.FromWatch == true) DiscardReview();
    }
    void StopClick(object sender, RoutedEventArgs e)
    {
        StopScreenWatch();
        Status.Text = "Watch stopped.";
    }

    async void WatchClick(object sender, RoutedEventArgs e)
    {
        if (watch.IsWatching) { watch.Pause(); return; }
        if (!Active || operation != null || !Compose.IsVisible) return;
        WindowPrivacy.VerifyAll();
        if (!CanWatch()) { Status.Text = "Verify Gmail in Account → Watch access and turn on Private mode."; return; }
        if (watch.IsPaused) await watch.ResumeAsync();
        else await watch.StartAsync();
        if (watch.IsWatching) Status.Text = "Watching locally. Choose Attach screen to review one image.";
    }

    async void CaptureClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Compose.IsVisible || operation != null) return;
        string provider = Provider;
        if (!ProviderBrowserPolicy.CanAttach(provider, browser.CurrentUrl))
        {
            Status.Text = $"Open a chat on {Label} first, then click Take screenshot.";
            return;
        }
        await RunAsync("Instant full-screen capture", async ct =>
        {
            ScreenShot? shot = null;
            try
            {
                if (CaptureOverride != null)
                    shot = await CaptureOverride(ct);
                else if (Window.GetWindow(this) is PanelWindow win)
                    shot = await win.CaptureFullScreenForProviderAsync(ct);
                else
                    shot = await ScreenPicker.CaptureFullScreenAsync(0, ct);

                if (shot == null)
                {
                    if (!ct.IsCancellationRequested) Status.Text = "Screenshot cancelled.";
                    return;
                }
                if (ct.IsCancellationRequested || !Active || provider != Provider ||
                    !ProviderBrowserPolicy.CanAttach(provider, browser.CurrentUrl))
                    return;

                string b64 = Convert.ToBase64String(shot.Bytes);
                bool inserted = DirectAttachOverride != null
                    ? await DirectAttachOverride(b64, null)
                    : await browser.SendToPageAsync(b64, null);
                ct.ThrowIfCancellationRequested();
                Status.Text = inserted
                    ? $"Full screen sent to {Label} chat."
                    : $"Open the {Label} chat box and try Take screenshot again.";
                audit(provider + (inserted ? " instant screenshot sent to chat" : " instant screenshot unconfirmed"));
            }
            finally { Clear(shot); }
        });
    }

    async void AttachClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Compose.IsVisible || operation != null || !Attach.IsEnabled) return;
        string provider = Provider;
        string? path = PrivatePicker.Choose(Window.GetWindow(this), "Choose a screenshot", [".png", ".jpg", ".jpeg"]);
        if (path == null || !Active || provider != Provider || !Compose.IsVisible) return;
        await RunAsync("Screenshot selection", async ct =>
        {
            var shot = await Task.Run(() => LoadImage(path), ct);
            if (ct.IsCancellationRequested || !Active || provider != Provider) { Clear(shot); return; }
            ReviewScreenshot(shot, false);
        });
    }

    async void SendWatchClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Compose.IsVisible || operation != null || !watch.IsWatching) return;
        WindowPrivacy.VerifyAll();
        if (!CanWatch() || !watch.IsWatching) { Status.Text = "Watch needs verified private mode."; return; }
        string provider = Provider;
        await RunAsync("Watched window selection", async ct =>
        {
            var shot = await watch.CaptureAsync(ct);
            if (ct.IsCancellationRequested || !CanWatch() || !watch.IsWatching || provider != Provider)
            {
                Clear(shot);
                throw new OperationCanceledException();
            }
            ReviewScreenshot(shot, true);
        });
    }

    internal void ReviewScreenshot(ScreenShot shot, bool fromWatch)
    {
        if (!Active || !Compose.IsVisible || Sheet.IsVisible || review != null ||
            (fromWatch && (!CanWatch() || !watch.IsWatching)) ||
            !ProviderBrowserPolicy.CanAttach(Provider, browser.CurrentUrl))
        {
            Clear(shot);
            Status.Text = "Open a chat on " + Label + " and try again.";
            return;
        }
        browser.ClosePopups();
        review = new(shot, Provider, browser.CurrentUrl, fromWatch);
        ReviewTarget.Text = $"{Label}  ·  {new Uri(browser.CurrentUrl).IdnHost}  ·  {shot.Width} × {shot.Height} PNG";
        ReviewImage.Source = shot.Preview;
        SetZoom(false);
        Compose.Visibility = Visibility.Collapsed;
        ReviewPane.Visibility = Visibility.Visible;
        Status.Text = (watch.IsWatching ? "Watching locally · " : "") + "Click the image to zoom and check it.";
        audit(Provider + " image review opened");
        DiscardImage.Focus();
    }

    void SetZoom(bool full)
    {
        ReviewImage.Stretch = full ? System.Windows.Media.Stretch.None : System.Windows.Media.Stretch.Uniform;
        PictureScroll.HorizontalScrollBarVisibility = PictureScroll.VerticalScrollBarVisibility =
            full ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PictureScroll.ScrollToHome();
    }

    void ZoomClick(object sender, RoutedEventArgs e) => SetZoom(ReviewImage.Stretch != System.Windows.Media.Stretch.None);

    void DiscardReview()
    {
        if (review == null) return;
        audit(review.Provider + " image review cancelled");
        Clear(review.Image);
        CloseReview();
        Status.Text = "Image discarded. Nothing was attached.";
    }

    void CloseReview()
    {
        review = null;
        ReviewImage.Source = null;
        Question.Clear();
        ReviewPane.Visibility = Visibility.Collapsed;
        Compose.Visibility = Visibility.Visible;
    }

    void DiscardClick(object sender, RoutedEventArgs e) => DiscardReview();

    async void ApproveClick(object sender, RoutedEventArgs e)
    {
        if (!Active || operation != null || !ReviewPane.IsVisible || review is not { } packet) return;
        WindowPrivacy.VerifyAll();
        if (packet != review || packet.Provider != Provider || packet.Page != browser.CurrentUrl ||
            packet.Image.Preview != ReviewImage.Source || !ProviderBrowserPolicy.CanAttach(Provider, packet.Page) ||
            (packet.FromWatch && (!CanWatch() || !watch.IsWatching)))
        {
            DiscardReview();
            return;
        }
        string? question = string.IsNullOrWhiteSpace(Question.Text) ? null : Question.Text;
        CloseReview();
        try
        {
            await RunAsync(Provider + " approved image transfer", async ct =>
            {
                string b64 = Convert.ToBase64String(packet.Image.Bytes);
                bool inserted = DirectAttachOverride != null
                    ? await DirectAttachOverride(b64, question)
                    : await browser.SendToPageAsync(b64, question);
                ct.ThrowIfCancellationRequested();
                Status.Text = inserted
                    ? $"Check your {Label} draft before pressing Send."
                    : $"Check the {Label} draft first. If nothing arrived, try again in an empty chat.";
                audit(packet.Provider + (inserted ? " attachment handed to chat" : " attachment unconfirmed"));
            });
        }
        finally { Clear(packet.Image); }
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
