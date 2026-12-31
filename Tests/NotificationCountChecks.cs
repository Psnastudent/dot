using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dot.Briefing;
using Access = Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus;

namespace Dot;

internal static class NotificationCountChecks
{
    // Never construct a native listener or check this machine's permissions.
    private sealed class Source(params string?[] names) : NotificationCounts.ISource
    {
        internal Access Current = Access.Allowed;
        internal Access Grant = Access.Allowed;
        internal int Prompts, Reads;
        internal Action? DuringRead;
        public Access Status() => Current;
        public Task<Access> RequestAsync(CancellationToken ct)
        {
            Prompts++;
            return Task.FromResult(Current = Grant);
        }
        public Task<IEnumerable<string?>> AppNamesAsync(CancellationToken ct)
        {
            Reads++;
            DuringRead?.Invoke();
            return Task.FromResult<IEnumerable<string?>>(names);
        }
    }

    internal static void Run()
    {
        static void Check(bool pass, string detail)
        {
            if (!pass) throw new InvalidOperationException("Notification count check failed: " + detail);
        }
        static NotificationSummary Read(Source source, CancellationToken ct = default) =>
            NotificationCounts.ReadOnceAsync(source, ct).GetAwaiter().GetResult();

        var empty = new Source();
        Check(Read(empty) is { Total: 0, Apps.Count: 0, Error: null } && empty is { Prompts: 0, Reads: 1 },
            "a successful empty list is distinct from missing access");
        var denied = new Source("Never read") { Current = Access.Denied };
        Check(Read(denied).Error != null && denied is { Prompts: 0, Reads: 0 }, "denial does not reprompt");
        var dismissed = new Source("Never read") { Current = Access.Unspecified, Grant = Access.Unspecified };
        Check(Read(dismissed).Error != null && dismissed is { Prompts: 1, Reads: 0 }, "dismissed consent");
        var granted = new Source("Teams", "teams", "  My   Notes ", "My Notes", "Alpha", "Zulu", "Echo", "Beta")
            { Current = Access.Unspecified };
        var summary = Read(granted);
        Check(granted is { Prompts: 1, Reads: 1 } && summary is { Total: 8, Error: null } &&
            summary.Apps.SequenceEqual([new("My Notes", 2), new("Teams", 2), new("Alpha", 1), new("Beta", 1), new("Echo", 1)]),
            "one consent, one snapshot, top five by count and stable ties");

        var malicious = Read(new Source(null, "Teams\nsend", "bank account", "OTP 123456", "user@example.org",
            "Bitwarden", "M\u202eail", new string('X', 49), "செய்திகள்"));
        Check(malicious.Apps.SequenceEqual([new("Other apps", 8), new("செய்திகள்", 1)]),
            "only short sanitized names are shown, including Tamil");
        var revoked = new Source("Hidden");
        revoked.DuringRead = () => revoked.Current = Access.Denied;
        Check(Read(revoked) is { Total: 0, Apps.Count: 0, Error: not null }, "late revocation drops the result");
        var unavailable = new Source { DuringRead = () => throw new InvalidOperationException("Hidden metadata") };
        Check(Read(unavailable).Error is { } error && !error.Contains("Hidden"), "never expose exception contents");
        using var stop = new CancellationTokenSource();
        var cancelled = new Source("Hidden") { DuringRead = stop.Cancel };
        try { Read(cancelled, stop.Token); throw new InvalidOperationException("Late notification result accepted."); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Console.WriteLine("PASS synthetic notification opt-in, revocation, cancellation, safe labels and top-five counts");
    }
}
