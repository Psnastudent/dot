using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Windows.Controls;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Dot.Core;
using Dot.Google;

namespace Dot;

public partial class PanelWindow
{
    void ComposeMail(object sender, RoutedEventArgs e) => OpenGoogleComposer(true);
    void CreateEvent(object sender, RoutedEventArgs e) => OpenGoogleComposer(false);

    void OpenGoogleComposer(bool mail)
    {
        if (!GoogleActive || login != null)
        {
            GoogleStatus.Text = "Enable Google online and finish signing in first.";
            return;
        }
        var accounts = google.Accounts.Where(email => google.CanWrite(email, mail)).ToArray();
        if (accounts.Length == 0)
        {
            GoogleStatus.Text = "Select " + (mail ? "Gmail sending" : "Calendar event creation") +
                " and sign in again. Select any other access you want to keep too.";
            return;
        }

        using var session = CancellationTokenSource.CreateLinkedTokenSource(googleSession!.Token);
        var composer = new GoogleCompose(this, mail, accounts, prefs.Account, session.Token);
        void Hidden(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible && composer.IsVisible) composer.Close();
        }
        IsVisibleChanged += Hidden;
        try
        {
            if (composer.ShowDialog() == true)
                GoogleStatus.Text = mail ? "Gmail accepted your email." : "Event created on your primary calendar.";
            else if (composer.Pending)
                GoogleStatus.Text = "Request interrupted. Check Gmail or Calendar before trying again.";
        }
        finally
        {
            IsVisibleChanged -= Hidden;
            session.Cancel();
        }
    }

    internal async Task<string> DraftEmailAsync(string title, CancellationToken ct)
    {
        Audit("Local mail draft requested");
        return await Ask("Draft a short plain-text email for the given topic. Output only the body. Do not invent personal details or claim you sent it.",
            [("user",title)],ct);
    }

    internal async Task<bool> SubmitGoogle(GoogleDraft draft, Func<string, bool> approve, CancellationToken ct)
    {
        if (!GoogleActive || !IsVisible || login != null) return false;
        googleRequests++;
        string action = draft.IsMail ? "Gmail send" : "Calendar event";
        try
        {
            var success = await google.SubmitAsync(draft, preview =>
            {
                if (!approve(preview)) return false;
                Audit(action + " approved");
                return true;
            }, ct);
            Audit(action + (success ? " completed" : " cancelled"));
            return success;
        }
        catch { Audit(action + " not confirmed"); throw; }
        finally
        {
            googleRequests--;
            if (!disposed) RefreshAccess();
        }
    }
}

internal partial class GoogleCompose : Window
{
    private readonly bool _mail;
    private readonly PanelWindow _panel;
    private readonly CancellationToken _session;
    readonly List<GoogleAttachment> files = [];
    internal bool Pending { get; private set; }

    internal GoogleCompose(PanelWindow owner, bool mail, string[] accounts, string preferred, CancellationToken session)
    {
        InitializeComponent();
        WindowPrivacy.Protect(this);
        Owner = _panel = owner;
        MaxHeight = Math.Min(SystemParameters.WorkArea.Height, owner.ActualHeight);
        _session = session;
        _mail = mail;
        Account.ItemsSource = accounts;
        Account.SelectedItem = accounts.Contains(preferred) ? preferred : accounts.First();
        Title = mail ? "Write email" : "New calendar event";
        Hint.Text = mail ? "Review the recipient and full message before you send through Gmail."
            : "Create a private event on your primary Google Calendar. All times use India Standard Time.";
        if (!mail)
        {
            RecipientRow.Visibility = MailFields.Visibility = Visibility.Collapsed;
            EventFields.Visibility = Visibility.Visible;
            AccountLabel.Text = "Calendar account";
            SubjectLabel.Text = "Event title";
            Review.Content = "Review event";
        }
        Loaded += (_, _) => (mail ? Recipient : Subject).Focus();
        Closed += (_,_) => { foreach (var file in files) Array.Clear(file.Bytes); files.Clear(); };
    }

    void ToSelf(object sender,RoutedEventArgs e) => Recipient.Text = (string)Account.SelectedItem;
    void FillTest(object sender,RoutedEventArgs e)
    {
        if ((Subject.Text+Start.Text+Guests.Text).Length > 0 &&
            !PrivatePrompt.Confirm(this,"Replace the current event draft with a 15-minute test tomorrow at 10 am IST, with no guests?")) return;
        Subject.Text = "Dot test";
        Start.Text = "tomorrow at 10 am";
        Duration.Text = "15";
        Guests.Clear();
    }
    void Info(string text)
    {
        if (!IsVisible) return;
        Status.Text = text;
        Status.Visibility = Visibility.Visible;
        Fields.ScrollToEnd();
    }
    async void Generate(object sender,RoutedEventArgs e)
    {
        if (Subject.Text.Trim().Length == 0) { Info("Enter a subject to draft an email."); return; }
        if (Message.Text.Length != 0 && !PrivatePrompt.Confirm(this,"Replace the message with a new local draft based on the subject?")) return;
        try
        {
            Review.IsEnabled = Fields.IsEnabled = false;
            Info("Drafting on this PC…");
            string body = await _panel.DraftEmailAsync(Subject.Text,_session);
            if (!IsVisible || _session.IsCancellationRequested) return;
            Message.Text = body;
            Info("Check the draft before approving.");
        }
        catch (OperationCanceledException) { }
        catch (Exception) { Info("The local model couldn’t draft this email. You can still write it here."); }
        finally { Review.IsEnabled = Fields.IsEnabled = true; }
    }
    void SelectFile(object sender,RoutedEventArgs e)
    {
        if (files.Count >= 5) { Info("Up to five attachments."); return; }
        var path = PrivatePicker.Choose(this,"Choose an email attachment",
            [".pdf",".txt",".jpg",".jpeg",".png",".csv",".docx",".xlsx",".pptx",".md"]);
        if (path == null || !IsVisible || _session.IsCancellationRequested) return;
        try
        {
            LocalAttachment.CheckLocalPath(path);
            var name = Path.GetFileName(path);
            if (files.Any(f => f.Name.Equals(name,StringComparison.OrdinalIgnoreCase))) { Info("This filename is already attached."); return; }
            using var stream = File.OpenRead(path);
            if (stream.Length > GoogleDraft.MaxAttachmentBytes - files.Sum(f => f.Bytes.Length))
            { Info("Choose attachments under 8 MB combined."); return; }
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            var file = new GoogleAttachment(name,bytes);
            files.Add(file);
            var row = new DockPanel { Margin = new Thickness(0,4,0,5) };
            var detach = new Button { Content="Detach", Padding = new Thickness(7,4,7,4) };
            DockPanel.SetDock(detach,Dock.Right);
            row.Children.Add(detach);
            row.Children.Add(new TextBlock { Text = $"{name} · {bytes.Length:N0} bytes" });
            detach.Click += (_,_) => { files.Remove(file); Files.Children.Remove(row); Array.Clear(bytes); };
            Files.Children.Add(row);
            _panel.Audit("File attached to draft");
            Status.Visibility = Visibility.Collapsed;
        }
        catch (Exception) { Info("Choose a local file under 8 MB. Linked files are unavailable."); }
    }

    private GoogleDraft ReadDraft()
    {
        string account = (string)Account.SelectedItem;
        if (_mail) return GoogleDraft.Mail(account, Recipient.Text, Subject.Text, Message.Text,files);
        if (!When.TryParse(Start.Text, GoogleDraft.IndiaNow, out var next, out var repeat) || repeat != "once")
            throw new InvalidOperationException("Choose one future start time, such as tomorrow at 10 am.");
        int.TryParse(Duration.Text, out var minutes);
        return GoogleDraft.Calendar(account, Subject.Text, next, minutes,Guests.Text);
    }

    private async void ReviewClicked(object sender, RoutedEventArgs e)
    {
        if (Pending || _session.IsCancellationRequested) return;
        bool Approve(string preview)
        {
            if (!IsVisible || !PrivatePrompt.Confirm(this, preview, _mail ? "Send this email?" : "Create this event?"))
                return false;
            if (!IsVisible || _session.IsCancellationRequested) return false;
            Pending = true;
            Review.Content = _mail ? "Sending…" : "Creating…";
            return true;
        }
        try
        {
            Status.Visibility = Visibility.Collapsed;
            Review.IsEnabled = Fields.IsEnabled = false;
            bool accepted = await _panel.SubmitGoogle(ReadDraft(), Approve, _session);
            if (accepted && IsVisible) DialogResult = true;
        }
        catch (OperationCanceledException) when (_session.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!IsVisible) return;
            Status.Text = ex is InvalidOperationException ? ex.Message : "Dot couldn't complete this request.";
            if (Pending) Status.Text += _mail ? " Check Sent before trying again." : " Check Calendar before trying again.";
            Status.Visibility = Visibility.Visible;
            Fields.ScrollToEnd();
        }
        finally
        {
            Pending = false;
            Review.Content = _mail ? "Review email" : "Review event";
            Review.IsEnabled = Fields.IsEnabled = true;
        }
    }
}
