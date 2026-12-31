using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Dot.Briefing;

public partial class BriefingView : UserControl
{
    const string OneShot = "App counts only. Dot skips message text. A Windows permission prompt may appear in screen shares.";
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(15) };
    CancellationTokenSource? current, notification;
    internal Func<bool> Allowed = () => false;
    internal Func<CancellationToken, Task<PcVitals>> ReadVitals = PcVitals.ReadAsync;
    internal Func<CancellationToken, Task<NotificationSummary>> ReadCounts = NotificationCounts.ReadOnceAsync;
    internal Func<WorkAgenda> ReadAgenda = () => new("", []);
    internal Action<string> Audit = _ => { };
    internal event Action? BackRequested;

    public BriefingView()
    {
        InitializeComponent();
        timer.Tick += (_, _) => { if (Live.IsChecked == true) _ = RefreshAsync(); };
    }

    internal void Open(BriefingTopic topic)
    {
        Close();
        if (!Allowed()) return;
        Sections.Children.Clear();
        Border[] cards = [ComputerCard, TodayCard, NotificationCard];
        var first = topic switch
        {
            BriefingTopic.Notifications => NotificationCard,
            BriefingTopic.Today => TodayCard,
            _ => ComputerCard
        };
        Sections.Children.Add(first);
        foreach (var card in cards)
            if (card != first) Sections.Children.Add(card);
        Visibility = Visibility.Visible;
        Scroll.ScrollToTop();
        Back.Focus();
        _ = RefreshAsync();
    }

    internal void Close()
    {
        bool open = Visibility == Visibility.Visible;
        Visibility = Visibility.Collapsed;
        timer.Stop();
        Live.IsChecked = false;
        var old = current;
        current = null;
        old?.Cancel();
        ClearNotifications();
        Metrics.ItemsSource = AgendaItems.ItemsSource = null;
        CheckedAt.Text = Details.Text = Disk.Text = Advice.Text = AgendaHint.Text = "";
        Advice.Visibility = Visibility.Collapsed;
        RefreshButton.IsEnabled = true;
        if (open) Audit("Closed local briefing");
    }

    void GoBack(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    void LiveChanged(object sender, RoutedEventArgs e)
    {
        if (Live.IsChecked == true && IsVisible && Allowed()) timer.Start();
        else timer.Stop();
        if (IsVisible) Audit(timer.IsEnabled ? "Started live PC checks" : "Stopped live PC checks");
    }

    void RefreshClick(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    async Task RefreshAsync()
    {
        if (!IsVisible || !Allowed() || current != null) return;
        using var request = new CancellationTokenSource();
        current = request;
        RefreshButton.IsEnabled = false;
        CheckedAt.Text = "Checking this PC…";
        Audit("Checked local PC and routines");
        try
        {
            var snapshot = await ReadVitals(request.Token);
            if (current != request || !IsVisible || !Allowed()) return;
            var agenda = ReadAgenda();
            AgendaHint.Text = agenda.Summary;
            AgendaItems.ItemsSource = agenda.Rows;
            RenderVitals(snapshot);
            CheckedAt.Text = DateTime.Now.ToString("ddd, d MMM  ·  HH:mm:ss");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (current != request) return;
            CheckedAt.Text = "Check failed. Try Refresh.";
            Audit("Local briefing check failed");
        }
        finally
        {
            if (current == request)
            {
                current = null;
                RefreshButton.IsEnabled = true;
            }
        }
    }

    sealed record Metric(string Name, double? Percent, bool Warn)
    {
        public double Fraction => (Percent ?? 0) / 100;
        public string Value => Percent == null ? "—" : $"{Percent:0}%";
    }

    void RenderVitals(PcVitals pc)
    {
        bool lowBattery = pc.BatteryPercent <= 20 && pc.PluggedIn == false;
        Metrics.ItemsSource = new Metric[]
        {
            new("CPU", pc.CpuPercent, pc.CpuPercent >= 90),
            new("RAM used", pc.MemoryUsedPercent, pc.MemoryUsedPercent >= 90),
            new("Battery", pc.BatteryPercent, lowBattery)
        };
        var detail = new List<string>();
        if (pc.AvailableGiB != null) detail.Add($"{pc.AvailableGiB:0.0} GiB RAM free");
        if (pc.PluggedIn != null) detail.Add(pc.PluggedIn.Value ? "Plugged in" : "On battery");
        detail.Add($"Up {(int)pc.Uptime.TotalHours}h {pc.Uptime.Minutes}m");
        Details.Text = string.Join("  ·  ", detail);
        Disk.Text = pc.Drives.Count == 0 ? "Drive space unavailable" :
            string.Join("    ", pc.Drives.Select(d => $"{d.Name}  {d.FreeGiB:0.0} GiB free"));
        var tips = new List<string>();
        foreach (var drive in pc.Drives.Where(d => d.FreeGiB < 5 || d.FreeGiB < .05 * d.TotalGiB))
            tips.Add($"Low space on {drive.Name}");
        if (lowBattery) tips.Add("Connect your charger.");
        if (pc.MemoryUsedPercent >= 90) tips.Add("Memory is nearly full. Close unused tabs.");
        Advice.Text = string.Join("  ", tips);
        Advice.Visibility = tips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ClearNotifications()
    {
        var old = notification;
        notification = null;
        old?.Cancel();
        CountHint.Text = OneShot;
        Apps.ItemsSource = null;
        ShowCounts.Visibility = Visibility.Visible;
        ClearCounts.Visibility = Visibility.Collapsed;
    }

    void ClearClick(object sender, RoutedEventArgs e)
    {
        Audit(notification == null ? "Hid notification counts" : "Cancelled notification check");
        ClearNotifications();
    }

    async void CountsClick(object sender, RoutedEventArgs e)
    {
        if (!IsVisible || !Allowed() || notification != null || !ShowCounts.IsVisible) return;
        using var request = new CancellationTokenSource();
        notification = request;
        ShowCounts.Visibility = Visibility.Collapsed;
        ClearCounts.Content = "Cancel";
        ClearCounts.Visibility = Visibility.Visible;
        CountHint.Text = "Checking Windows permissions…";
        Audit("Requested notification counts once");
        try
        {
            var result = await ReadCounts(request.Token);
            if (notification != request || !IsVisible || !Allowed()) return;
            CountHint.Text = result.Error ?? (result.Total == 0 ? "No notifications in Windows." :
                $"{result.Total} total  ·  Top apps at {DateTime.Now:t}");
            Apps.ItemsSource = result.Error == null ? result.Apps : null;
            Audit(result.Error == null ? "Displayed notification counts" : "Notification counts unavailable");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (notification != request) return;
            CountHint.Text = "Windows notification counts are unavailable.";
            Audit("Notification check failed");
        }
        finally
        {
            if (notification == request)
            {
                notification = null;
                ClearCounts.Content = "Clear";
            }
        }
    }
}
