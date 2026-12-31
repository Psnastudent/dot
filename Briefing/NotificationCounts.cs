using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dot.Capture;
using Dot.Skydive;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using Access = Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus;

namespace Dot.Briefing;

internal sealed record AppCount(string Name, int Count);
internal sealed record NotificationSummary(int Total, IReadOnlyList<AppCount> Apps, string? Error = null);

internal static class NotificationCounts
{
    // Keep the native notification objects inside the adapter. Never read a
    // visual, launch argument, message body, sender, image or activation URI.
    internal interface ISource
    {
        Access Status();
        Task<Access> RequestAsync(CancellationToken ct);
        Task<IEnumerable<string?>> AppNamesAsync(CancellationToken ct);
    }

    private sealed class WindowsSource : ISource
    {
        private UserNotificationListener? listener;
        private UserNotificationListener Listener => listener ??= UserNotificationListener.Current;
        public Access Status() => Listener.GetAccessStatus();
        public Task<Access> RequestAsync(CancellationToken ct) => Listener.RequestAccessAsync().AsTask(ct);

        public async Task<IEnumerable<string?>> AppNamesAsync(CancellationToken ct)
        {
            var items = await Listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask(ct).ConfigureAwait(false);
            // Defer label extraction until the caller has rechecked access.
            return items.Select(item =>
            {
                ct.ThrowIfCancellationRequested();
                try { return item.AppInfo?.DisplayInfo?.DisplayName; }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    return null; // The owning app may have been uninstalled.
                }
            });
        }
    }

    // Only call from the explicit one-shot button, on the UI thread. Some
    // desktop installations already report Allowed without a Windows prompt.
    internal static Task<NotificationSummary> ReadOnceAsync(CancellationToken ct) =>
        ReadOnceAsync(new WindowsSource(), ct);

    private static NotificationSummary Failure(string reason) => new(0, [], reason);
    private const string Denied = "Windows blocked access. Check notification permissions in Windows Settings.";
    private const string Revoked = "Notification access changed. No counts shown.";

    internal static async Task<NotificationSummary> ReadOnceAsync(ISource source, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var access = source.Status();
            if (access == Access.Unspecified)
            {
                access = await source.RequestAsync(ct);
                ct.ThrowIfCancellationRequested();
            }
            if (access == Access.Denied) return Failure(Denied);
            if (access != Access.Allowed) return Failure("Permission wasn’t granted. Try again when ready.");
            if (source.Status() != Access.Allowed) return Failure(Revoked);

            ct.ThrowIfCancellationRequested();
            var names = await source.AppNamesAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (source.Status() != Access.Allowed) return Failure(Revoked);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int total = 0;
            foreach (string? raw in names)
            {
                ct.ThrowIfCancellationRequested();
                string name = Label(raw);
                counts[name] = counts.GetValueOrDefault(name) + 1;
                total++;
            }
            ct.ThrowIfCancellationRequested();
            if (source.Status() != Access.Allowed) return Failure(Revoked);
            var top = counts.OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Take(5).Select(pair => new AppCount(pair.Key, pair.Value)).ToArray();
            return new NotificationSummary(total, top);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            return Failure(ex is UnauthorizedAccessException ? Denied :
                "Windows notification counts are unavailable for Dot on this PC.");
        }
    }

    private static string Label(string? value)
    {
        // App names are untrusted display data. Reject controls, bidi overrides,
        // URLs, addresses, long digit runs and credential-like labels.
        const string hidden = "Other apps";
        if (string.IsNullOrWhiteSpace(value) || value.Length > 48 ||
            Regex.IsMatch(value, @"[^\p{L}\p{M}\p{Nd} ._+&’'()\-]|\d{4,}")) return hidden;
        string name = Regex.Replace(value.Trim(), " +", " ");
        if (!name.Any(char.IsLetter) || LiveNote.IsSensitive(name) || LocalOcr.Sensitive(name) ||
            !ScreenSafety.Allowed(name, name, static () => false)) return hidden;
        return name;
    }
}
