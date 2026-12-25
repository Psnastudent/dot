using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dot.Capture;
using Dot.Google;
using Dot.Online;

namespace Dot.Skydive;

public partial class ProviderAsk : UserControl, IDisposable
{
    sealed record ReviewPacket(OutboundText Message, ScreenShot? Picture, bool FromWatch);
    ReviewPacket? pending;
    ScreenShot? manual;
    SkydiveWatch watch = null!;
    readonly TextProvider text = new();
    internal ReviewedImageProvider Images { get; set; } = new();
    internal string Provider { get; private set; } = "";
    string Label => Provider == "OpenAI" ? "ChatGPT" : Provider;
    string model = "", key = "", verified = "";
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
        Action<string> log, Func<bool> enabled, Action transferChanged, Action refreshGoogle)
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
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopScreenWatch(); };
    }

    internal void Enter(string provider)
    {
        Provider = provider;
        model = prefs.ProviderModels.GetValueOrDefault(provider, OutboundText.Models[provider]);
        key = "";
        try { key = prefs.ReadProviderKey(provider) ?? ""; }
        catch (InvalidOperationException) { }
        Heading.Text = Label;
        Hint.Text = $"Ask {Label} anything…";
        AccountTitle.Text = Label + " account";
        Website.Content = "Open " + Label + " sign-in in browser";
        BrowserHint.Text = "Browser sign-in is separate. Answers here require an API key. Check your free quota first.";
        ShowComposer();
        if (key.Length == 0) AccountClick(Account, new RoutedEventArgs());
    }

    internal void Leave()
    {
        operation?.Cancel();
        operation = null;
        StopScreenWatch();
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
        ModelName.Text = model;
        Empty.Visibility = Show(Answer.Text.Length == 0);
        Answer.Visibility = Show(Answer.Text.Length > 0);
        UpdateWatch();
        Status.Text = key.Length == 0 ? "Add an API key under Account to send." : "Only the next approved request goes online.";
        Question.Focus();
    }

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
        if (key.Length == 0) { AccountClick(Account, e); return; }
        if (watch.IsPaused) { Status.Text = "Resume Watch or stop it to send text alone."; return; }
        OutboundText message;
        try { message = new(Provider, model, Question.Text); }
        catch (ArgumentException error) { Status.Text = error.Message; return; }
        if (!watch.IsWatching) { Preview(new(message, manual, false)); return; }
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
            Preview(new(message, shot, true));
        });
    }

    void Preview(ReviewPacket packet)
    {
        pending = packet;
        var image = packet.Picture;
        Destination.Text = $"{Label} · {packet.Message.Model}\n{packet.Message.Destination.Host}";
        Frame.Source = image?.Preview;
        PictureScroll.Visibility = Show(image != null);
        PreviewRow.Height = image == null ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        SetZoom(false);
        Exact.Text = packet.Message.Text;
        Exact.ScrollToHome();
        Contents.Text = image == null ? "Only this question will be sent." :
            $"Question + one {image.Width} × {image.Height} PNG. Click the image to zoom. Check for private details.";
        Status.Text = packet.FromWatch ? "Watching locally · preview frozen for this request." : "No history or account details are included.";
        Compose.Visibility = Visibility.Collapsed;
        Approval.Visibility = Visibility.Visible;
        audit(Provider + " review opened");
        Back.Focus();
    }

    void SetZoom(bool full)
    {
        Frame.Stretch = full ? System.Windows.Media.Stretch.None : System.Windows.Media.Stretch.Uniform;
        PictureScroll.HorizontalScrollBarVisibility = PictureScroll.VerticalScrollBarVisibility =
            full ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PictureScroll.ScrollToHome();
    }

    void ToggleZoom(object sender, RoutedEventArgs e) => SetZoom(Frame.Stretch != System.Windows.Media.Stretch.None);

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
        var message = packet.Message;
        if (message.Provider != Provider || message.Model != model || message.Text != Exact.Text ||
            message.Text != Question.Text || Frame.Source != packet.Picture?.Preview || key.Length == 0) return;
        if (packet.FromWatch)
        {
            WindowPrivacy.VerifyAll();
            if (pending != packet || !CanWatch() || !watch.IsWatching) { StopScreenWatch(); return; }
        }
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
        watch.Dispose();
        text.Dispose();
        Images.Dispose();
    }
}
