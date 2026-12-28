using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace Dot.Skydive;

/// <summary>Direct Windows SMTC media session control (Spotify, browsers, VLC) with UIA track playback.</summary>
internal static class MediaBridge
{
    internal static async Task<string> ExecuteAsync(string actionTarget, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (actionTarget is "volume_up" or "volume_down" or "volume_mute")
        {
            ushort vk = actionTarget switch
            {
                "volume_up" => InputDriver.VkVolumeUp,
                "volume_down" => InputDriver.VkVolumeDown,
                _ => InputDriver.VkVolumeMute
            };
            InputDriver.SendGlobalKey(vk);
            return actionTarget.Replace('_', ' ') + ".";
        }

        bool smtcHandled = false;
        string sessionApp = "";
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct).ConfigureAwait(false);
            var sessions = manager.GetSessions();
            var session = sessions.FirstOrDefault(s => s.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                ?? sessions.FirstOrDefault(s => s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                ?? manager.GetCurrentSession()
                ?? sessions.FirstOrDefault();

            if (session != null)
            {
                sessionApp = FormatAppName(session.SourceAppUserModelId);
                var status = session.GetPlaybackInfo()?.PlaybackStatus;
                smtcHandled = actionTarget switch
                {
                    "media_play" => status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                        || await session.TryPlayAsync().AsTask(ct).ConfigureAwait(false)
                        || await session.TryTogglePlayPauseAsync().AsTask(ct).ConfigureAwait(false),
                    "media_pause" or "media_stop" => await PauseSessionSafelyAsync(session, status, actionTarget == "media_stop", ct).ConfigureAwait(false),
                    "media_play_pause" => await session.TryTogglePlayPauseAsync().AsTask(ct).ConfigureAwait(false),
                    "media_next" => await session.TrySkipNextAsync().AsTask(ct).ConfigureAwait(false),
                    "media_prev" => await session.TrySkipPreviousAsync().AsTask(ct).ConfigureAwait(false),
                    _ => false
                };
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* fallback to Win32 extended media keys below */ }

        if (!smtcHandled)
        {
            ushort fallbackVk = actionTarget switch
            {
                "media_next" => InputDriver.VkMediaNextTrack,
                "media_prev" => InputDriver.VkMediaPrevTrack,
                "media_stop" => InputDriver.VkMediaStop,
                _ => InputDriver.VkMediaPlayPause
            };
            InputDriver.SendGlobalKey(fallbackVk);
        }

        string label = string.IsNullOrEmpty(sessionApp) ? "" : $" ({sessionApp})";
        return actionTarget switch
        {
            "media_play" => "Playing" + label + ".",
            "media_pause" or "media_stop" => "Paused" + label + ".",
            "media_play_pause" => "Toggled playback" + label + ".",
            "media_next" => "Skipped to next track" + label + ".",
            "media_prev" => "Went to previous track" + label + ".",
            _ => "Updated media playback."
        };
    }

    private static async Task<bool> PauseSessionSafelyAsync(
        GlobalSystemMediaTransportControlsSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus? status,
        bool allowStop,
        CancellationToken ct)
    {
        if (status is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused
            or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped)
        {
            return true;
        }

        if (await session.TryPauseAsync().AsTask(ct).ConfigureAwait(false))
            return true;
        if (allowStop && await session.TryStopAsync().AsTask(ct).ConfigureAwait(false))
            return true;

        return session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            && await session.TryTogglePlayPauseAsync().AsTask(ct).ConfigureAwait(false);
    }

    internal static ScreenTarget? FindSpotifyPlayButton(ScreenSnapshot snap, string query, bool allowAnyTrackFallback = false)
    {
        if (snap.IsSensitive || snap.Controls.Count == 0) return null;
        string cleanQuery = (query ?? "").Trim();
        bool wantsLiked = cleanQuery.Contains("liked", StringComparison.OrdinalIgnoreCase);

        ScreenTarget? bestMatch = null;
        int bestScore = 0;
        ScreenTarget? firstTrack = null;

        foreach (var ctrl in snap.Controls)
        {
            if (ctrl.Role != "Button" || !ctrl.Label.StartsWith("Play ", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!wantsLiked && ctrl.Label.Equals("Play Liked Songs", StringComparison.OrdinalIgnoreCase))
                continue;

            firstTrack ??= ctrl;

            if (cleanQuery.Length == 0)
            {
                bestMatch = ctrl;
                break;
            }

            string tail = ctrl.Label[5..].Trim();
            int score = 0;
            if (tail.Contains(cleanQuery, StringComparison.OrdinalIgnoreCase)) score = 100;
            else score = UiInspector.FuzzyTokenScore(tail, cleanQuery);

            if (score > bestScore)
            {
                bestScore = score;
                bestMatch = ctrl;
            }
        }

        if (bestScore >= 40) return bestMatch;
        return allowAnyTrackFallback ? firstTrack : null;
    }

    internal static async Task<string> PlayOnSpotifyAsync(
        string query,
        OverlayWindow? overlay,
        Action? stepAsidePanel,
        CancellationToken ct)
    {
        string q = (query ?? "").Trim();
        if (q.Length == 0)
            return AppCatalog.Launch("Spotify");

        // Fast path: if Spotify is already open and already displays a matching track Play button, invoke it immediately.
        if (AppCatalog.FocusAppWindow("Spotify"))
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            nint existingHwnd = InputDriver.ResolveTargetWindow();
            if (existingHwnd != 0)
            {
                var snap = await UiInspector.CaptureAsync(existingHwnd, ct).ConfigureAwait(false);
                var directBtn = FindSpotifyPlayButton(snap, q, allowAnyTrackFallback: false);
                if (directBtn != null && await TriggerSpotifyButtonAsync(existingHwnd, directBtn, overlay, stepAsidePanel, ct).ConfigureAwait(false))
                    return $"Playing {q} on Spotify.";
            }
        }

        // Open Spotify search URI directly to locate the track/artist.
        string uri = "spotify:search:" + Uri.EscapeDataString(q);
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        await Task.Delay(1800, ct).ConfigureAwait(false);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (AppCatalog.FocusAppWindow("Spotify"))
            {
                nint hwnd = InputDriver.ResolveTargetWindow();
                if (hwnd != 0)
                {
                    var snap = await UiInspector.CaptureAsync(hwnd, ct).ConfigureAwait(false);
                    var btn = FindSpotifyPlayButton(snap, q, allowAnyTrackFallback: attempt >= 2);
                    if (btn != null && await TriggerSpotifyButtonAsync(hwnd, btn, overlay, stepAsidePanel, ct).ConfigureAwait(false))
                        return $"Playing {q} on Spotify.";
                }
            }
            await Task.Delay(700, ct).ConfigureAwait(false);
        }

        return $"Opened Spotify search for {q}.";
    }

    private static async Task<bool> TriggerSpotifyButtonAsync(
        nint hwnd,
        ScreenTarget btn,
        OverlayWindow? overlay,
        Action? stepAsidePanel,
        CancellationToken ct)
    {
        _ = overlay?.Dispatcher.BeginInvoke(() => overlay.ShowTarget(btn.Bounds, "Play"));
        if (UiInspector.TryInvokeControl(hwnd, btn, ct))
            return true;

        int x = btn.Bounds.X + btn.Bounds.Width / 2;
        int y = btn.Bounds.Y + btn.Bounds.Height / 2;
        if (InputDriver.IsPointOnDotWindow(x, y))
        {
            stepAsidePanel?.Invoke();
            await Task.Delay(150, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        if (!UiInspector.VerifyTargetStillPresent(hwnd, btn, out _)) return false;
        InputDriver.ClickAt(x, y, hwnd, expectedControl: btn, cancellationToken: ct);
        return true;
    }

    private static string FormatAppName(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "";
        if (aumid.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (aumid.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        if (aumid.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "Edge";
        if (aumid.Contains("VLC", StringComparison.OrdinalIgnoreCase)) return "VLC";
        int bang = aumid.IndexOf('!');
        string clean = bang > 0 ? aumid[(bang + 1)..] : aumid;
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean[..^4];
        return clean;
    }
}
