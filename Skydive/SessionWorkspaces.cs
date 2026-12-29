using System;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Dot.Skydive.Drawing;

namespace Dot.Skydive;

internal enum Workspace { Voice, Notes, Drawing, Documents, Desk, Reminder, Calendar }

internal sealed partial class SkydiveOrchestrator
{
    private volatile Workspace workspace;
    private CancellationTokenSource? finishNotes;
    private Task notesCompletion = Task.CompletedTask;
    private LocalConversation? pausedChat;
    internal event Action<Workspace, string>? WorkspaceRequested;
    internal event Action? Aborted;
    internal event Action<string>? NoteReady;
    internal event Action<string>? DrawingReady;
    internal Func<string, string>? SavedContext;

    // These are view transitions based solely on a new, final user utterance.
    // They are never invoked by a planner, OCR, document, or provider result.
    internal static Workspace RouteWorkspace(string input, bool commands)
    {
        if (LiveNotesView.IsStartRequest(input)) return Workspace.Notes;
        if (DrawingView.IsDrawingRequest(input)) return Workspace.Drawing;
        if (DocumentTools.IsRequest(input)) return Workspace.Documents;
        if (LocalDeskView.IsRequest(input)) return Workspace.Desk;
        if (!commands) return Workspace.Voice;
        string words = input.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
        if (words is "new calendar event" or "create a calendar event" or "add calendar event" or "create event")
            return Workspace.Calendar;
        if (words.StartsWith("remind me ", StringComparison.Ordinal) || words.StartsWith("set a reminder ", StringComparison.Ordinal))
            return Workspace.Reminder;
        return Workspace.Voice;
    }

    internal bool SwitchWorkspace(Workspace next)
    {
        if (disposed || PendingAction != null || InDictationMode || AskWatchedWindow != null) return false;
        CancelCurrentTurn();
        ResetPlans();
        workspace = next;
        lock (conversationGate) conversation = new(ReplyLanguage, conversation.Chat);
        return true;
    }

    internal bool StartNotes()
    {
        if (disposed || !prefs.VoiceEnabled || IsBusy || workspace != Workspace.Notes ||
            AskWatchedWindow != null || PendingAction != null || dictationMode ||
            !whisper.ConversationReady(ReplyLanguage)) return false;
        pauseWakeWord();
        speaker.Stop();
        var capture = new CancellationTokenSource();
        var finish = new CancellationTokenSource();
        finishNotes = finish;
        loopCts = capture;
        notesCompletion = RecordNotesAsync(capture, finish);
        return true;
    }

    internal Task FinishNotesAsync()
    {
        CancelSafe(finishNotes);
        return notesCompletion;
    }

    internal void AbortNotes()
    {
        if (workspace == Workspace.Notes) CancelSafe(loopCts);
    }

    private async Task RecordNotesAsync(CancellationTokenSource capture, CancellationTokenSource finish)
    {
        var token = capture.Token;
        Timing.Begin();
        try
        {
            await whisper.CaptureNotesAsync(
                () => SetState(SkydiveState.Listening, "Taking notes locally…"),
                level => MicLevelChanged?.Invoke(level),
                prefs.Skydive.LivePreview ? text => { if (!token.IsCancellationRequested) PartialChanged?.Invoke(text); } : null,
                text => { if (!token.IsCancellationRequested && workspace == Workspace.Notes) NoteReady?.Invoke(text); },
                Timing.Endpoint, ms => Timing.Decoded(ms), prefs.Skydive.MicrophoneId, ReplyLanguage,
                prefs.Skydive.VoiceFocus, token, finish.Token);
            if (!token.IsCancellationRequested) SetState(SkydiveState.Idle, "Listening stopped.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            audit("Skydive notes capture failed");
            Aborted?.Invoke();
            SetState(SkydiveState.Error, "Recording stopped. Check the input and model, or turn off live previews and retry.");
        }
        finally
        {
            Interlocked.CompareExchange(ref loopCts, null, capture);
            Interlocked.CompareExchange(ref finishNotes, null, finish);
            capture.Dispose();
            finish.Dispose();
            MicLevelChanged?.Invoke(0);
            if (!disposed) refreshWakeWord();
        }
    }
}
