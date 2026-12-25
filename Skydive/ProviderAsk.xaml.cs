using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Dot.Capture;
using Dot.Google;
using Dot.Online;

namespace Dot.Skydive;

public partial class ProviderAsk : UserControl, IDisposable
{
    sealed record ReviewPacket(string ProviderName, OutboundText? ApiMessage, Uri Destination,
        string QuestionText, ScreenShot? Picture, bool FromWatch, bool ToBrowser);

    ReviewPacket? pending;
    ScreenShot? manual;
    SkydiveWatch watch = null!;
    ProviderBrowser browser = null!;
    readonly TextProvider text = new();
    internal ReviewedImageProvider Images { get; set; } = new();
    internal string Provider { get; private set; } = "";
    string Label => Provider == "OpenAI" ? "ChatGPT" : Provider;
    string model = "", key = "", verified = "";
    bool browserMode = true, expanded;
    Func<bool> available = null!;
    Action<string> audit = null!;
    Action refresh = null!, save = null!, refreshAccounts = null!;
    Preferences prefs = null!;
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
        prefs = preferences;
        google = service;
        save = saveSettings;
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
        model = prefs.ProviderModels.GetValueOrDefault(provider, OutboundText.Models[provider]);
        key = "";
        try { key = prefs.ReadProviderKey(provider) ?? ""; }
        catch (InvalidOperationException) { }
        browserMode = true;
        Heading.Text = Label;
        AccountTitle.Text = Label + " account";
        Website.Content = "System browser";
        BrowserHint.Text = "Virtual browser saves login cookies inside Dot on this PC.";
        BrowserPlaceholderTitle.Text = Label + " virtual browser";
        BrowserPlaceholderUrl.Text = ProviderBrowserPolicy.HomeUrl(provider);
        BrowserPlaceholder.Visibility = Visibility.Visible;
        _ = browser.ShowProviderAsync(provider);
        ShowComposer();
    }

    internal void Leave()
    {
        operation?.Cancel();
        operation = null;
        StopScreenWatch();
        browser?.ClosePopups();
        SetExpanded(false);
        ClearReview();
        RemoveManual();
        Email.Clear();
        ApiKey.Clear();
        Question.Clear();
        Answer.Clear();
        Identity.Text = "";
        key = model = Provider = "";
        Sheet.Visibility = Visibility.Collapsed;
        ShowBusy(false);
    }

    void ShowComposer()
    {
        ApiKey.Clear();
        Email.Clear();
        Sheet.Visibility = Approval.Visibility = Visibility.Collapsed;
        Compose.Visibility = Visibility.Visible;
        UpdateModeUi();
        UpdateWatch();
        if (browserMode)
            Status.Text = "Virtual browser · sign in on the page or send a watched screen below.";
        else
            Status.Text = key.Length == 0 ? "Add an API key under Account to send." : "Only the next approved request goes online.";
        if (!browserMode) Question.Focus();
    }

    void UpdateModeUi()
    {
        BrowserPane.Visibility = Show(browserMode);
        ApiPane.Visibility = Show(!browserMode);
        var wash = (Brush)FindResource("Wash");
        var violet = (Brush)FindResource("Violet");
        var muted = new SolidColorBrush(Color.FromRgb(90, 86, 114));
        BrowserTab.Background = browserMode ? wash : Brushes.White;
        BrowserTab.Foreground = browserMode ? violet : muted;
        ApiTab.Background = browserMode ? Brushes.White : wash;
        ApiTab.Foreground = browserMode ? muted : violet;
        Hint.Text = browserMode ? $"Optional prompt to attach to {Label}…" : $"Ask {Label} anything…";
        ModelName.Text = browserMode
            ? "Web session · isolated on this PC"
            : model;
        Empty.Visibility = Show(!browserMode && Answer.Text.Length == 0);
        Answer.Visibility = Show(!browserMode && Answer.Text.Length > 0);
    }

    void UpdateBrowserUrl(string url)
    {
        BrowserHost.Text = ProviderBrowserPolicy.HostBadge(url);
        BrowserBack.IsEnabled = browser?.CanGoBack == true;
        if (browser?.IsReady == true) BrowserPlaceholder.Visibility = Visibility.Collapsed;
    }

    void ModeClick(object sender, RoutedEventArgs e)
    {
        if (!Active || operation != null || pending != null) return;
        bool wantBrowser = sender == BrowserTab;
        if (wantBrowser == browserMode) return;
        browserMode = wantBrowser;
        ShowComposer();
        if (browserMode && Provider.Length > 0) _ = browser.ShowProviderAsync(Provider);
    }

    void ExpandClick(object sender, RoutedEventArgs e) => SetExpanded(!expanded);

    void SetExpanded(bool wide)
    {
        expanded = wide;
        ExpandButton.Content = wide ? "Narrow" : "Wide";
        if (Window.GetWindow(this) is not PanelWindow win) return;
        var area = SystemParameters.WorkArea;
        double targetWidth = wide ? Math.Min(760, Math.Max(426, area.Width - 32)) : 426;
        double targetHeight = wide ? Math.Min(740, Math.Max(652, area.Height - 40)) : 652;
        double rightEdge = win.Left + win.Width;
        win.Width = targetWidth;
        win.Height = targetHeight;
        if (win.Left >= area.Left && win.Left + win.Width > area.Right)
            win.Left = Math.Max(area.Left + 12, Math.Min(rightEdge - targetWidth, area.Right - targetWidth - 12));
        if (win.Top >= area.Top && win.Top + win.Height > area.Bottom)
            win.Top = Math.Max(area.Top + 12, area.Bottom - targetHeight - 12);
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
                Status.Text = cancelled ? "Stopped. A request already sent may have arrived."
                    : ex is InvalidOperationException or ArgumentException ? ex.Message : "Couldn’t complete this request. Try again.";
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
        WatchButton.IsEnabled = verified.Length > 0 && manual == null;
        StopWatch.Visibility = Show(running || paused);
        Attach.IsEnabled = !running && !paused && manual == null;
        WatchNote.Text = manual != null ? "This picture will be included in your review."
            : verified.Length == 0 ? "Unlock Watch in Account → Watch access."
            : watch.Status.Length > 0 ? watch.Status
            : "Watch reads the active window on this PC.";
        if (!running && pending?.FromWatch == true)
        {
            ClearReview();
            ShowComposer();
            Status.Text = "Watch stopped. The image was discarded.";
        }
    }

    internal void StopScreenWatch() => watch?.Stop();
    void StopClick(object sender, RoutedEventArgs e) => StopScreenWatch();
    async void WatchClick(object sender, RoutedEventArgs e)
    {
        if (watch.IsWatching) { watch.Pause(); return; }
        if (!Active || operation != null || !Compose.IsVisible || manual != null) return;
        WindowPrivacy.VerifyAll();
        if (!CanWatch()) { Status.Text = "Verify Gmail and turn on Private mode first."; return; }
        Status.Text = "Review takes a fresh image. Stop Watch for text alone.";
        if (watch.IsPaused) await watch.ResumeAsync();
        else await watch.StartAsync();
    }

    async void AttachClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Compose.IsVisible || operation != null || !Attach.IsEnabled) return;
        string provider = Provider;
        string? path = PrivatePicker.Choose(Window.GetWindow(this), "Choose a screenshot", [".png", ".jpg", ".jpeg"]);
        if (path == null || !Active || provider != Provider || !Compose.IsVisible) return;
        await RunAsync("Local screenshot attachment", async ct =>
        {
            var shot = await Task.Run(() => LoadImage(path), ct);
            if (ct.IsCancellationRequested || !Active) { Clear(shot); return; }
            AttachManual(shot);
        });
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

    internal void AttachManual(ScreenShot shot)
    {
        StopScreenWatch();
        RemoveManual();
        manual = shot;
        Attachment.Visibility = Visibility.Visible;
        Thumbnail.Source = shot.Preview;
        UpdateWatch();
    }

    static void Clear(ScreenShot? shot)
    {
        if (shot != null) CryptographicOperations.ZeroMemory(shot.Bytes);
    }

    void RemoveManual()
    {
        Clear(manual);
        manual = null;
        Thumbnail.Source = null;
        Attachment.Visibility = Visibility.Collapsed;
        UpdateWatch();
    }

    void RemoveClick(object sender, RoutedEventArgs e) => RemoveManual();

    void QuestionKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (!e.IsRepeat) ReviewClick(sender, e);
    }

    async void ReviewClick(object sender, RoutedEventArgs e)
    {
        if (!Compose.IsVisible || operation != null || pending != null) return;
        if (!Active) { Status.Text = "Finish the previous operation first."; return; }
        if (watch.IsPaused) { Status.Text = "Resume Watch or stop it to send without Watch."; return; }

        if (browserMode)
        {
            string promptText = Question.Text.Trim();
            if (!watch.IsWatching && manual == null && promptText.Length == 0)
            {
                Status.Text = "Attach a screenshot, turn on Watch, or type a prompt below to review.";
                return;
            }
            var destUri = new Uri(ProviderBrowserPolicy.HomeUrl(Provider));
            if (!watch.IsWatching)
            {
                Preview(new(Provider, null, destUri, Question.Text, manual, false, true));
                return;
            }
            WindowPrivacy.VerifyAll();
            if (!CanWatch() || !watch.IsWatching) { Status.Text = "Watch needs verified private mode."; return; }
            string snapshotQuestion = Question.Text;
            Status.Text = "Reading the window on this PC…";
            await RunAsync("Watch preview", async ct =>
            {
                var shot = await watch.CaptureAsync(ct);
                if (ct.IsCancellationRequested || !CanWatch() || !watch.IsWatching || snapshotQuestion != Question.Text)
                {
                    Clear(shot);
                    throw new OperationCanceledException();
                }
                Preview(new(Provider, null, destUri, snapshotQuestion, shot, true, true));
            });
            return;
        }

        if (key.Length == 0) { AccountClick(Account, e); return; }
        OutboundText message;
        try { message = new(Provider, model, Question.Text); }
        catch (ArgumentException error) { Status.Text = error.Message; return; }
        if (!watch.IsWatching) { Preview(new(Provider, message, message.Destination, message.Text, manual, false, false)); return; }
        WindowPrivacy.VerifyAll();
        if (!CanWatch() || !watch.IsWatching) { Status.Text = "Watch needs verified private mode."; return; }
        Status.Text = "Reading the window on this PC…";
        await RunAsync("Watch preview", async ct =>
        {
            var shot = await watch.CaptureAsync(ct);
            if (ct.IsCancellationRequested || !CanWatch() || !watch.IsWatching || message.Text != Question.Text)
            {
                Clear(shot);
                throw new OperationCanceledException();
            }
            Preview(new(Provider, message, message.Destination, message.Text, shot, true, false));
        });
    }

    void Preview(ReviewPacket packet)
    {
        pending = packet;
        var image = packet.Picture;
        Destination.Text = packet.ToBrowser
            ? $"{Label} · Virtual browser\n{packet.Destination.Host}"
            : $"{Label} · {packet.ApiMessage!.Model}\n{packet.Destination.Host}";
        Frame.Source = image?.Preview;
        PictureScroll.Visibility = Show(image != null);
        PreviewRow.Height = image == null ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        SetZoom(false);
        Exact.Text = packet.QuestionText;
        Exact.ScrollToHome();
        Contents.Text = image == null ? "Only this question will be sent." :
            $"Prompt + one {image.Width} × {image.Height} PNG. Click the image to zoom. Check for private details.";
        Status.Text = packet.FromWatch ? "Watching locally · preview frozen for this request." : "Only this approved item goes to the provider.";
        Compose.Visibility = Visibility.Collapsed;
        Approval.Visibility = Visibility.Visible;
        audit(Provider + " review opened");
        Back.Focus();
    }

    void SetZoom(bool full)
    {
        Frame.Stretch = full ? Stretch.None : Stretch.Uniform;
        PictureScroll.HorizontalScrollBarVisibility = PictureScroll.VerticalScrollBarVisibility =
            full ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PictureScroll.ScrollToHome();
    }

    void ToggleZoom(object sender, RoutedEventArgs e) => SetZoom(Frame.Stretch != Stretch.None);

    void ClearReview()
    {
        if (pending?.FromWatch == true) Clear(pending.Picture);
        pending = null;
        Frame.Source = null;
        Exact.Clear();
        Approval.Visibility = Visibility.Collapsed;
    }

    void BackClick(object sender, RoutedEventArgs e)
    {
        ClearReview();
        ShowComposer();
        audit("Provider review cancelled");
    }

    async void ApproveClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Approval.IsVisible || operation != null || pending is not { } packet) return;
        if (packet.ProviderName != Provider || packet.QuestionText != Exact.Text ||
            packet.QuestionText != Question.Text || Frame.Source != packet.Picture?.Preview) return;
        if (packet.FromWatch)
        {
            WindowPrivacy.VerifyAll();
            if (pending != packet || !CanWatch() || !watch.IsWatching) { StopScreenWatch(); return; }
        }

        if (packet.ToBrowser)
        {
            pending = null;
            manual = null;
            ClearReview();
            RemoveManual();
            ShowComposer();
            Status.Text = "Adding approved items to " + Label + " page…";
            try
            {
                await RunAsync(Provider + " virtual browser attach", async ct =>
                {
                    string base64 = packet.Picture == null ? "" : Convert.ToBase64String(packet.Picture.Bytes);
                    bool inserted = await browser.SendToPageAsync(base64, packet.QuestionText);
                    ct.ThrowIfCancellationRequested();
                    Question.Clear();
                    Status.Text = inserted
                        ? "Placed in " + Label + " page. Press Enter or click Send there to submit."
                        : "Open a signed-in chat on " + Label + " first, or attach from the page.";
                });
            }
            finally { Clear(packet.Picture); }
            return;
        }

        if (packet.ApiMessage is not { } message || message.Model != model || key.Length == 0) return;
        // Consume the approval before awaiting network I/O. Only the frozen image can be sent.
        pending = null;
        manual = null;
        ClearReview();
        RemoveManual();
        ShowComposer();
        Status.Text = "Waiting for " + Label + "…";
        try
        {
            await RunAsync(Provider + (packet.Picture == null ? " text send" : " image send"), async ct =>
            {
                string reply = packet.Picture == null
                    ? await text.SendConfirmedAsync(message, key, ct)
                    : await Images.SendConfirmedAsync(message, packet.Picture.Bytes, key, ct);
                ct.ThrowIfCancellationRequested();
                Question.Clear();
                Answer.Text = reply;
                Answer.ScrollToHome();
                ShowComposer();
            });
        }
        finally { Clear(packet.Picture); }
    }

    public void Dispose()
    {
        SignOut();
        Leave();
        browser?.Dispose();
        watch?.Dispose();
        text.Dispose();
        Images.Dispose();
    }
}
