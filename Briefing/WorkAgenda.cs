using System;
using System.Collections.Generic;
using System.Linq;
using Dot.Core;

namespace Dot.Briefing;

internal sealed record AgendaRow(string Time, string Label, bool Waiting);

internal sealed record WorkAgenda(string Summary, IReadOnlyList<AgendaRow> Rows)
{
    // Use the local schedule only. Never project a payload, account, command or
    // past result into a briefing, or run a job while inspecting its status.
    internal static WorkAgenda Read(IReadOnlyList<Job> jobs, DateTime now, Func<Job, bool> mayRun)
    {
        var active = jobs.Where(j => j.Enabled).OrderBy(j => j.Next).ToArray();
        int due = active.Count(j => j.Next.Date == now.Date);
        int overdue = active.Count(j => j.Next.Date < now.Date);
        int paused = jobs.Count - active.Length;
        string summary = active.Length == 0 ? "No upcoming routines" :
            due == 0 ? "Nothing due today" : $"{due} due today";
        if (overdue > 0) summary += $"  ·  {overdue} overdue";
        if (paused > 0) summary += $"  ·  {paused} paused";
        if (active.Length > 3) summary += "  ·  Next 3 shown";
        var rows = active.Take(3).Select(j => new AgendaRow(
            j.Next <= now ? "Due now" : j.Next.Date == now.Date ? j.Next.ToString("t") : $"{j.Next:d MMM} · {j.Next:t}",
            Requests.Actions.GetValueOrDefault(j.Action, "Routine"), !mayRun(j))).ToArray();
        return new(summary, rows);
    }
}
