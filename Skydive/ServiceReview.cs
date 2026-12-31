using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Dot.Online;

namespace Dot.Skydive;

public partial class SkydiveView
{
    private Action? saveServiceSettings;
    private TaskCompletionSource<bool>? decision;
    private ConversationReview? reviewed;
    private string? shownReview;
    private CancellationTokenSource? summarizing;
    private string SelectedProvider => (ChatService.SelectedItem as ListBoxItem)?.Content as string ?? "Local";

    private void ConfigureServices(Action save)
    {
        saveServiceSettings = save;
        ChatService.SelectedIndex = 0;
        Orchestrator.ReviewProvider = (packet, ct) =>
            Dispatcher.InvokeAsync(() => ReviewAsync(packet.Preview, packet, ct), System.Windows.Threading.DispatcherPriority.Normal, ct).Task.Unwrap();
        Orchestrator.ReviewSteps = (plan, ct) =>
            Dispatcher.InvokeAsync(() => ReviewAsync(plan, null, ct), System.Windows.Threading.DispatcherPriority.Normal, ct).Task.Unwrap();
    }

    private void RefreshServiceBadge()
    {
        if (currentPage == Workspace.Voice)
            ProviderBadge.Text = Orchestrator.ConversationMode ? Orchestrator.Provider : "Local";
    }

    private void ServiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (orchestrator == null || initializing || disposed) return;
        if (!Orchestrator.SelectProvider(SelectedProvider))
        {
            initializing = true;
            ChatService.SelectedItem = ChatService.Items.Cast<ListBoxItem>()
                .FirstOrDefault(i => (string)i.Content == (Orchestrator.Provider == "Gemini Live" ? "Gemini" : Orchestrator.Provider));
            initializing = false;
            ServiceHint.Text = "Stop the current turn before switching providers.";
            return;
        }
        LiveService.IsChecked = false;
        LiveSettings.Visibility = Visibility.Collapsed;
        LiveModelInput.Text = prefs.Skydive.LiveModel;
        LiveService.Visibility = SelectedProvider == "Gemini" ? Visibility.Visible : Visibility.Collapsed;
        RefreshServiceBadge();
        RefreshPlanControls();
        KeyInput.Clear();
        bool local = SelectedProvider == "Local";
        ApiSettings.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        if (local) { ServiceHint.Text = "Uses this PC. Online choices reset on restart."; return; }
        var api = AiAppBridge.MapApiProvider(SelectedProvider);
        ApiModel.Text = prefs.ProviderModels.GetValueOrDefault(api, OutboundText.Models[api]);
        ServiceHint.Text = prefs.ProviderKeyIds.ContainsKey(api) ? "Saved key · each chat turn needs your approval."
            : "Add your own API key for Chat. Browser sign-in is separate. Local chat stays available.";
    }

    private void LiveServiceChanged(object sender, RoutedEventArgs e)
    {
        if (SelectedProvider != "Gemini" || !Orchestrator.SelectProvider(LiveService.IsChecked == true ? "Gemini Live" : "Gemini"))
            LiveService.IsChecked = Orchestrator.Provider == "Gemini Live";
        RefreshServiceBadge();
        LiveSettings.Visibility = LiveService.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ServiceHint.Text = LiveService.IsChecked == true
            ? "Voice only. Requires a Gemini key and audible replies. Private mode uses local chat."
            : "Each message needs approval. Only the current text is shared.";
    }

    private void SaveService(object sender, RoutedEventArgs e) => UpdateService(false);
    private void ForgetService(object sender, RoutedEventArgs e) => UpdateService(true);

    private void UpdateService(bool remove)
    {
        if (disposed || Orchestrator.IsBusy || SelectedProvider == "Local" || !IsVisible || saveServiceSettings == null) return;
        string api = AiAppBridge.MapApiProvider(SelectedProvider);
        string model = ApiModel.Text.Trim();
        string priorLive = prefs.Skydive.LiveModel;
        bool live = api == "Gemini" && LiveService.IsChecked == true;
        string liveModel = LiveModelInput.Text.Trim();
        var ids = prefs.ProviderKeyIds;
        var models = prefs.ProviderModels;
        ids.TryGetValue(api, out var id);
        try
        {
            if (remove && id == null) { ServiceHint.Text = "No key saved."; return; }
            if (!remove)
            {
                _ = new OutboundText(api, model, "check");
                if (live && !GeminiLive.ValidModel(liveModel)) { ServiceHint.Text = "Enter a Gemini Live model ID."; return; }
                if (id == null || KeyInput.Password.Length > 0) TextProvider.CheckKey(KeyInput.Password);
            }
            string what = remove ? "Remove the saved key and model" :
                $"Save {model} and {(KeyInput.Password.Length == 0 ? "keep the current key" : "store this key in Windows Credential Manager")}";
            if (!remove && live) what += $" · Live model {liveModel}";
            if (!PrivatePrompt.Confirm(Window.GetWindow(this),
                $"{what} for {api}? This also affects existing Dot direct API requests.", remove ? "Forget key" : "Save API settings") ||
                !IsVisible || Orchestrator.IsBusy) return;
            using var changes = new SecretChanges(prefs.Secrets);
            prefs.ProviderKeyIds = new(ids);
            prefs.ProviderModels = new(models);
            if (remove)
            {
                changes.Remove(id);
                prefs.ProviderKeyIds.Remove(api);
                prefs.ProviderModels.Remove(api);
                if (api == "Gemini") LiveModelInput.Text = prefs.Skydive.LiveModel = GeminiLive.Model;
            }
            else
            {
                if (KeyInput.Password.Length > 0) prefs.ProviderKeyIds[api] = changes.Put(id, KeyInput.Password);
                prefs.ProviderModels[api] = model;
                if (live) prefs.Skydive.LiveModel = liveModel;
            }
            saveServiceSettings();
            changes.Commit();
            ServiceHint.Text = remove ? "API key removed." : "Saved in Windows Credential Manager.";
            audit(remove ? "Skydive API key removed" : "Skydive API settings saved");
        }
        catch (Exception)
        {
            prefs.ProviderKeyIds = ids;
            prefs.ProviderModels = models;
            prefs.Skydive.LiveModel = priorLive;
            ServiceHint.Text = "Check the key, model ID and Windows Credential Manager.";
        }
        finally { KeyInput.Clear(); }
    }

    private async Task<bool> ReviewAsync(string preview, ConversationReview? packet, CancellationToken ct)
    {
        if (!disposed && !ct.IsCancellationRequested && !IsVisible && hud?.IsVisible == true) openSkydiveTab();
        if (disposed || ct.IsCancellationRequested || decision != null || !IsVisible ||
            currentPage != Workspace.Voice || CanWatchScreen?.Invoke() != true) return false;
        ShowOptions(false);
        var choice = decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reviewed = packet;
        shownReview = preview;
        bool resuming = packet == null && Orchestrator.ReviewingResume;
        ReviewTitle.Text = packet != null ? "Review before sharing" : resuming ? "Review remaining steps" : "Review the plan";
        ReviewHint.Text = packet == null
            ? "Stop interrupts remaining steps. Changes already made may remain. Sending and closing need separate approval."
            : "Provider usage limits and charges may apply. Your screen, notes and chat history stay local.";
        ApproveShare.Content = packet != null ? "Approve send" : resuming ? "Resume plan" : "Start plan";
        StepOnce.Visibility = packet == null && Orchestrator.ReviewingStepCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (StepOnce.Visibility == Visibility.Visible)
            ReviewHint.Text = "Step once runs only the first step and pauses. Stop clears paused plans. Sending and closing still need separate approval.";
        SessionPanel.Visibility = Visibility.Collapsed;
        OptionsButton.IsEnabled = false;
        ProviderReview.Visibility = Visibility.Visible;
        ReviewBody.Text = preview;
        ReviewBody.ScrollToHome();
        ListenClip.Visibility = packet?.Audio == null ? Visibility.Collapsed : Visibility.Visible;
        try
        {
            return await choice.Task.WaitAsync(ActionPolicy.ApprovalLifetime, ct) && IsVisible &&
                ReferenceEquals(reviewed, packet) && shownReview == preview && CanWatchScreen?.Invoke() == true && !ct.IsCancellationRequested;
        }
        catch (TimeoutException) { return false; }
        finally
        {
            Orchestrator.SilenceReplies();
            reviewed = null;
            shownReview = null;
            decision = null;
            StepOnce.Visibility = Visibility.Collapsed;
            ReviewBody.Clear();
            OptionsButton.IsEnabled = true;
            ProviderReview.Visibility = Visibility.Collapsed;
            if (currentPage == Workspace.Voice) SessionPanel.Visibility = Visibility.Visible;
        }
    }

    private void CancelShare()
    {
        summarizing?.Cancel();
        decision?.TrySetResult(false);
        KeyInput.Clear();
    }

    private void ApproveShareClicked(object sender, RoutedEventArgs e)
    {
        if (shownReview != null && shownReview.ReplaceLineEndings() == ReviewBody.Text.ReplaceLineEndings() && IsVisible)
            decision?.TrySetResult(true);
        else CancelShare();
    }

    private void CancelShareClicked(object sender, RoutedEventArgs e) => CancelShare();

    private void StepOnceClicked(object sender, RoutedEventArgs e)
    {
        if (reviewed != null || decision == null || decision.Task.IsCompleted || !StepOnce.IsVisible) return;
        Orchestrator.StepOnceRequested = true;
        ApproveShareClicked(sender, e);
    }

    private async void ListenClipClicked(object sender, RoutedEventArgs e)
    {
        if (reviewed?.Audio is not byte[] audio || decision == null) return;
        try { await Orchestrator.PreviewClipAsync(audio, CancellationToken.None); }
        catch (Exception) { CancelShare(); StatusLine.Text = "Could not preview this clip. Nothing sent."; }
    }

    private async void SummaryClicked(object sender, RoutedEventArgs e)
    {
        if (Orchestrator.IsBusy || summarizing != null || CanWatchScreen?.Invoke() != true) return;
        using var stop = summarizing = new CancellationTokenSource();
        SaveSummary.IsEnabled = false;
        try
        {
            ServiceHint.Text = "Summarizing the last local turns…";
            var text = await Orchestrator.ProposeSummaryAsync(stop.Token);
            if (disposed || !IsVisible || stop.IsCancellationRequested || Orchestrator.IsBusy) return;
            ServiceHint.Text = "Review the draft before saving.";
            OpenWorkspace(Workspace.Desk, "remember that " + text);
        }
        catch (OperationCanceledException) { ServiceHint.Text = "Summary stopped."; }
        catch (Exception) { ServiceHint.Text = "Start a local chat first, or add a fact manually in Memory."; }
        finally { summarizing = null; SaveSummary.IsEnabled = true; }
    }
}
