using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Dot.Capture;

namespace Dot.Skydive;

// Owned by the visible tab's dispatcher. The hook wakes only on a settled foreground
// change. Each question takes a new frame, including after edits in the same window.
internal sealed class SkydiveWatch : IDisposable
{
    private const string Blocked = "Watch stopped. Choose a visible, non-sensitive window and try again.";
    private const string Unavailable = "Watch requires a visible, protected Dot window and screen access.";
    private static readonly SemaphoreSlim CaptureGate = new(1, 1);
    private readonly Func<bool> canWatch;
    private readonly Action<string> audit;
    private readonly Func<Action, IDisposable> subscribe;
    private readonly Func<nint> currentWindow;
    private readonly Func<nint, CancellationToken, Task<ScreenShot>> capture;
    private readonly Func<byte[], CancellationToken, Task<string>> readText;
    private IDisposable? hook;
    private CancellationTokenSource? session;
    private CancellationTokenSource? reading;
    private nint target;

    internal SkydiveWatch(Func<bool> canWatch, Action<string> audit)
        : this(canWatch, audit, changed => new LiveRegion(changed), InputDriver.WatchWindow,
            CaptureWindowAsync, LocalOcr.ReadAsync) { }

    internal SkydiveWatch(Func<bool> canWatch, Action<string> audit,
        Func<Action, IDisposable> subscribe, Func<nint> currentWindow,
        Func<nint, CancellationToken, Task<ScreenShot>> capture,
        Func<byte[], CancellationToken, Task<string>> readText)
    {
        this.canWatch = canWatch;
        this.audit = audit;
        this.subscribe = subscribe;
        this.currentWindow = currentWindow;
        this.capture = capture;
        this.readText = readText;
    }

    internal event Action? Changed;
    internal bool IsWatching => session != null;
    internal bool IsPaused { get; private set; }
    internal bool IsCurrentWindow => IsWatching && target != 0 && currentWindow() == target;
    internal string Status { get; private set; } = "";
    internal CancellationToken SessionToken => session?.Token ?? new CancellationToken(true);
    internal static bool IsQuestion(SkydiveAction? action) => action == null || action.Intent == SkydiveIntent.ExplainScreen;

    internal Task StartAsync()
    {
        if (IsWatching) return Task.CompletedTask;
        if (!canWatch())
        {
            End(false, Unavailable);
            return Task.CompletedTask;
        }
        var started = new CancellationTokenSource();
        session = started;
        IsPaused = false;
        try
        {
            hook = subscribe(() =>
            {
                if (session == started) _ = FollowAsync();
            });
        }
        catch
        {
            End(false, "Windows could not watch for app changes.");
            return Task.CompletedTask;
        }
        audit("Skydive Watch started");
        return FollowAsync();
    }

    internal Task ResumeAsync() => IsPaused ? StartAsync() : Task.CompletedTask;

    internal void Pause()
    {
        if (IsWatching) End(true, "Paused");
    }

    internal void Stop()
    {
        if (IsWatching || IsPaused || Status.Length > 0) End(false, "");
    }

    public void Dispose() => Stop();

    private void End(bool paused, string message)
    {
        var previous = session;
        session = null;
        IsPaused = paused;
        target = 0;
        hook?.Dispose();
        hook = null;
        reading = null;
        previous?.Cancel();
        previous?.Dispose();
        audit(paused ? "Skydive Watch paused" : message.Length > 0 ? "Skydive Watch blocked" : "Skydive Watch stopped");
        Publish(message);
    }

    private void Publish(string message)
    {
        Status = message;
        Changed?.Invoke();
    }

    private async Task FollowAsync()
    {
        try
        {
            if (canWatch() && IsCurrentWindow) return;
            var (image, _) = await ReadAsync(default);
            // Foreground events never trigger inference or retain pixels, previews or OCR.
            CryptographicOperations.ZeroMemory(image.Bytes);
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { /* ReadAsync already published the failure. */ }
    }

    internal async Task<ScreenShot> CaptureAsync(CancellationToken ct) => (await ReadAsync(ct)).Image;

    // On success the caller takes ownership of Image.Bytes and must clear them after use.
    internal async Task<(ScreenShot Image, string Text)> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsWatching) throw new InvalidOperationException("Start or resume Watch first.");
        if (!canWatch())
        {
            End(false, Unavailable);
            throw new InvalidOperationException(Unavailable);
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(SessionToken, ct);
        reading?.Cancel();
        reading = request;
        ScreenShot? image = null;
        try
        {
            var token = request.Token;
            Publish("Watching · reading…");
            token.ThrowIfCancellationRequested();
            target = currentWindow();
            if (target == 0) throw new InvalidOperationException();
            image = await capture(target, token);
            token.ThrowIfCancellationRequested();
            if (!canWatch()) throw new InvalidOperationException();
            if (!IsCurrentWindow) throw new OperationCanceledException();
            var text = await readText(image.Bytes, token);
            token.ThrowIfCancellationRequested();
            if (!canWatch() || LocalOcr.Sensitive(text)) throw new InvalidOperationException();
            if (!IsCurrentWindow) throw new OperationCanceledException();
            audit("Skydive Watch read a window locally");
            Publish("Watching · local");
            token.ThrowIfCancellationRequested();
            var result = (image, LocalOcr.Excerpt(text));
            image = null;
            return result;
        }
        catch (Exception error) when (request.IsCancellationRequested || error is OperationCanceledException)
        {
            // A different window can win focus during OCR, before the new foreground
            // event settles. Discard this read and let that event start the next one.
            if (reading == request) Publish("Watching · local");
            throw new OperationCanceledException(request.Token);
        }
        catch
        {
            End(false, Blocked);
            throw new InvalidOperationException(Blocked);
        }
        finally
        {
            if (image != null) CryptographicOperations.ZeroMemory(image.Bytes);
            if (reading == request) reading = null;
        }
    }

    private static async Task<ScreenShot> CaptureWindowAsync(nint window, CancellationToken ct)
    {
        // ScreenSafety permits one browser inspection at a time. A superseded read may
        // still be inside a native call when the next question arrives.
        await CaptureGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (InputDriver.WatchWindow() != window) throw new OperationCanceledException();
                InputDriver.EnsureSafeTarget(window);
                ct.ThrowIfCancellationRequested();
                var bounds = UiInspector.ReadWindowBounds(window);
                bool Current() => InputDriver.WatchWindow() == window && UiInspector.ReadWindowBounds(window) == bounds;
                return ScreenPicker.CaptureWindow(bounds, Current, ct);
            }, ct).ConfigureAwait(false);
        }
        finally { CaptureGate.Release(); }
    }
}
