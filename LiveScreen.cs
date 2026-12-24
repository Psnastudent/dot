using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Dot.Capture;

namespace Dot;

public partial class PanelWindow
{
    LiveRegion? live;
    CancellationTokenSource? watchRead;
    bool CanWatch => !disposed && !sessionLocked && !picking && LocalOnly &&
        IsVisible && ChatView.Visibility == Visibility.Visible && bubble?.HiddenByUser != true &&
        attachment?.Picture?.RefreshArea != null;

    void RefreshWatch()
    {
        if (live != null && !CanWatch) StopWatching();
        bool screen = attachment?.Picture?.RefreshArea != null;
        WatchSwitch.Visibility = ShowIf(screen && LocalOnly);
        WatchSwitch.IsChecked = live != null;
        WatchSwitch.IsEnabled = live != null || (CanWatch && busy == null && listening == null);
        WatchSwitch.Content = live != null ? "Pause" : "Watch";
        Retake.Visibility = ShowIf(screen && LocalOnly);
        Caption.Visibility = ShowIf(!screen);
        if (!screen) return;
        AttachmentTitle.Text = live != null ? "Watching · local only" : "Screen selection";
        AttachmentDetails.Text = watchRead != null ? "Reading on this PC…" :
            $"{(string.IsNullOrEmpty(attachment!.Text) ? "Image" : "Windows OCR")} · {attachment.Captured:t}";
    }
    void WatchChanged(object sender,RoutedEventArgs e)
    {
        if (WatchSwitch.IsChecked == true && CanWatch && busy == null && listening == null)
        {
            try
            {
                live ??= new LiveRegion(ChangedWindow);
                Audit("Watching selected area");
            }
            catch (Exception) { Reply("Windows couldn’t watch this area. Use Refresh area instead."); }
        }
        else StopWatching();
        RefreshWatch();
    }
    async void ChangedWindow()
    {
        if (live == null || !CanWatch || busy != null || listening != null || attachment?.Picture?.RefreshArea is not { } read) return;
        watchRead?.Cancel();
        using var ct = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        watchRead = ct;
        RefreshWatch();
        ScreenShot? fresh = null;
        try
        {
            fresh = await read(ct.Token);
            var updated = await ReadFrame(fresh,ct.Token);
            if (!CanWatch || ct.IsCancellationRequested || watchRead != ct || busy != null || listening != null) return;
            CryptographicOperations.ZeroMemory(attachment!.Picture!.Bytes);
            attachment = updated;
            PreviewImage.Source = fresh.Preview;
            attachmentHistory.Clear();
            fresh = null;
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!disposed && watchRead == ct)
            {
                DropAttachment();
                Reply(error is InvalidOperationException ? error.Message : "Watching stopped. Select a safe area to continue.");
            }
        }
        finally
        {
            if (fresh != null) CryptographicOperations.ZeroMemory(fresh.Bytes);
            if (watchRead == ct) watchRead = null;
            if (!disposed) RefreshWatch();
        }
    }
    async Task<LocalAttachment> ReadFrame(ScreenShot shot,CancellationToken ct)
    {
        string text = await LocalOcr.ReadAsync(shot.Bytes,ct);
        ct.ThrowIfCancellationRequested();
        if (LocalOcr.Sensitive(text))
            throw new InvalidOperationException("This area may contain private information. Dot discarded the selection.");
        Audit("Screen region read locally");
        return new("Screen selection",shot,LocalOcr.Excerpt(text));
    }
    void StopWatching()
    {
        if (live != null)
        {
            live.Dispose();
            live = null;
            Audit("Watching paused");
        }
        watchRead?.Cancel();
        watchRead = null;
        WatchSwitch.IsChecked = false;
    }
}
