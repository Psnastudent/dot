using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Dot.Skydive;

namespace Dot;

internal static partial class SkydiveUpgradeChecks
{
    static void Check(bool ok, string note)
    {
        if (!ok) throw new InvalidOperationException("Skydive integration · " + note);
    }

    private static void WaitFor(Func<bool> done)
    {
        if (done()) return;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        var deadline = Environment.TickCount64 + 5000;
        timer.Tick += (_, _) => { if (done() || Environment.TickCount64 > deadline) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Check(done(), "UI did not complete the requested change");
    }

    internal static void Run(PanelWindow window, Action<string> render)
    {
        Check(InputDriver.AllowsEditorKey("enter", "Notepad", "ControlType.Document", false) &&
            !InputDriver.AllowsEditorKey("enter", "WhatsApp", "ControlType.Edit", false) &&
            !InputDriver.AllowsEditorKey("enter", "chrome", "ControlType.Button", false) &&
            !InputDriver.AllowsEditorKey("enter", "Notepad", "ControlType.Edit", true) &&
            !InputDriver.AllowsEditorKey("paste", "explorer", "ControlType.ListItem", false),
            "blind Return, file paste and password shortcut blocked");
        foreach (var unsafeInput in new[] { new VoiceInput("send it", .95f, Review: true),
            new VoiceInput("close it", float.NaN), new VoiceInput("open Chrome", .35f),
            new VoiceInput("type a", .99f, "type b") })
        {
            Check(SkydiveOrchestrator.AcceptedFallback(unsafeInput, true) == unsafeInput.Text, "test is display-only");
            try { SkydiveOrchestrator.AcceptedFallback(unsafeInput, false); throw new Exception("unsafe fallback"); }
            catch (IncompleteUtteranceException) { }
        }
        Check(SkydiveOrchestrator.RouteWorkspace("Skydive, நான் சொல்றதை notes எடுத்துக்கோ.", false) == Workspace.Notes,
            "explicit Tamil note request");
        Check(SkydiveOrchestrator.RouteWorkspace("remind me to walk in 20 minutes", false) == Workspace.Voice &&
              SkydiveOrchestrator.RouteWorkspace("remind me to walk in 20 minutes", true) == Workspace.Reminder,
            "chat cannot create a reminder");
        Check(PersonalMemory.Context(["திட்டம் திங்கள் அன்று தொடங்கும்"], "திட்டம் எப்போது?").Contains("திங்கள்"),
            "Tamil combining characters in memory retrieval");
        Task.Run(CheckStreaming).GetAwaiter().GetResult();
        Console.WriteLine("PASS Skydive Windows fallback review, Tamil memory and routing, sentence streaming and Stop");

        static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Click(window.TabSkydive);
        window.UpdateLayout();
        var view = window.SkydiveView;
        var engine = view.Orchestrator;
        Check(view.IsVisible && engine.LocalAccess && engine.PendingAction == null, "ready for workspaces");
        view.TranscriptBox.Clear();
        Click(view.NotesButton);
        window.UpdateLayout();
        Check(view.NotesPage.IsVisible && !view.NotesPage.IsRecording && !engine.IsBusy, "opening notes leaves mic off");
        render("SkydiveLiveNotes");
        Click(view.OptionsButton);
        engine.SimulateUtteranceAsync("ஒரு network architecture diagram வரை.").GetAwaiter().GetResult();
        WaitFor(() => view.CanvasPage.IsVisible && view.Sketch.Scene.Nodes.Length >= 4);
        render("SkydiveCanvas");
        Click(view.OptionsButton);
        foreach (var button in new[] { view.DocumentsButton, view.MemoryButton, view.SortButton })
        {
            Click(view.OptionsButton);
            Check(view.OptionsPane.IsVisible, "opening options");
            Click(button);
            window.UpdateLayout();
            Check(button == view.DocumentsButton ? view.DocumentsPage.IsVisible : view.DeskPage.IsVisible,
                "workspace switch");
            render("Skydive" + button.Name.Replace("Button", ""));
            Click(view.OptionsButton);
        }
        Check(view.SessionPanel.IsVisible && !engine.IsBusy, "back to Voice");
        var plan = engine.ReviewSteps!("1. Open example\n\n2. Type a short line", default);
        WaitFor(() => view.ProviderReview.IsVisible);
        Check((string)view.ApproveShare.Content == "Start plan" && view.ReviewBody.Text.Contains("example"), "plan in protected panel");
        render("SkydivePlan");
        Click(view.StopButton);
        WaitFor(() => plan.IsCompleted);
        Check(!plan.Result && !view.ProviderReview.IsVisible, "Stop cancels preview");
        CheckPlanPanel(view, render);
        var packet = new ConversationReview("Claude", "fixture", "api.anthropic.com", "Test question", null);
        var review = engine.ReviewProvider!(packet, default);
        WaitFor(() => view.ProviderReview.IsVisible);
        view.ReviewBody.Text = "Altered question";
        Click(view.ApproveShare);
        WaitFor(() => review.IsCompleted);
        Check(!review.Result, "changed sharing preview cancelled");
        var clean = engine.ReviewProvider!(packet, default);
        WaitFor(() => view.ProviderReview.IsVisible);
        Check(!view.StepOnce.IsVisible, "step once is not available on outbound requests");
        Click(view.ApproveShare);
        WaitFor(() => clean.IsCompleted);
        Check(clean.Result, "original text with multiple lines can be approved offline");
        Click(view.OptionsButton);
        view.ChatService.SelectedIndex = 2;
        view.OptionsPane.ScrollToTop();
        window.UpdateLayout();
        render("SkydiveOptions");
        Check(view.LiveService.IsVisible && engine.Provider == "Gemini",
            $"Gemini option · {engine.Provider} · {view.OptionsPane.Visibility} · {view.ApiSettings.Visibility} · {view.LiveService.Visibility}");
        view.KeyInput.Password = "synthetic-unused";
        Click(view.OptionsButton);
        Check(view.KeyInput.Password.Length == 0, "closing options clears unsaved key");
        Click(view.OptionsButton);
        view.ChatService.SelectedIndex = 0;
        Click(view.OptionsButton);
        view.SetLocalAccess(false);
        Check(!engine.LocalAccess, "local access can be revoked");
        Click(view.TestMicButton);
        Check(!engine.IsBusy && view.StatusLine.Text.Contains("local mode"), "voice blocked without local access");
        view.SetLocalAccess(true);
        Click(window.TabChat);
        Console.WriteLine("PASS Skydive panel workspaces, plan cancellation, exact approval, API field clearing and privacy gate");
    }

    static async Task CheckStreaming()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var spoken = new List<string>();
        var stream = new StreamingReply(new TurnDiagnostics(), _ => { },
            text => { spoken.Add(text); first.TrySetResult(); return Task.CompletedTask; }, default);
        stream.Report("First sentence. ");
        await first.Task.WaitAsync(TimeSpan.FromSeconds(3));
        stream.Report("Second answer");
        await stream.CompleteAsync();
        Check(spoken.SequenceEqual(["First sentence.", "Second answer"]), "first phrase before full response");
        using var cts = new CancellationTokenSource();
        var stopped = new StreamingReply(new TurnDiagnostics(), _ => { }, _ => Task.Delay(-1, cts.Token), cts.Token);
        stopped.Report("Interrupt this sentence. Another sentence. More incomplete words");
        cts.Cancel();
        await stopped.AbortAsync().WaitAsync(TimeSpan.FromSeconds(3));
    }
}
