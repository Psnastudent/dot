using System;
using System.Linq;

namespace Dot;

public static class WorkflowChecks
{
    public static void Run()
    {
        var now = new DateTime(2026, 12, 11, 17, 0, 0);
        const string command = "open Notepad then take a note check email then remind me to stretch in 25 minutes";
        var plan = Workflows.Parse("every weekday at 9 am, " + command, now);
        Check(plan == new Plan("workflow", command, "", new DateTime(2026, 12, 14, 9, 0, 0), "weekdays"),
            "Scheduled prefix");
        var actual = new DateTime(2026, 12, 14, 9, 17, 0);
        var steps = Workflows.Steps(command, actual);
        Check(steps.Count == 3 && steps[0] == new Plan("open", "Notepad") &&
            steps[1] == new Plan("note", "check email") &&
            steps[2] == new Plan("reminder", "stretch", Next: actual.AddMinutes(25)),
            "Reminder relative to actual start");

        const string focus = "start focus mode for 25 minutes";
        Check(Workflows.Parse(focus, now) == new Plan("workflow", focus), "Immediate focus");
        var timer = Workflows.Steps(focus, now);
        Check(timer.Count == 2 && timer[0] == new Plan("open", "Notepad") &&
            timer[1].Action == "reminder" && timer[1].Next == now.AddMinutes(25), "Focus timer");
        foreach (var status in new[] { "check my PC", "Show system status." })
            Check(Workflows.Parse(status, now)?.Action == "workflow" &&
                Workflows.Steps(status, now).Single().Action == "status", "Local status");
        const string note = "Take a note: Send the team a PDF at 4 pm.";
        Check(Workflows.Parse(note, now)?.Next == null &&
            Workflows.Steps(note, now).Single() == new Plan("note", "Send the team a PDF at 4 pm."), "Literal note");
        Check(Workflows.Steps("take a note -42 and if-then-else", now).Single().Text == "-42 and if-then-else",
            "Note punctuation");
        var local = Workflows.Steps("Open MS Paint and calc, and then open Task Manager then check my PC", now);
        Check(local.Count == 3 && local[0].Text == "Paint, Calculator" && local[1].Text == "Task Manager",
            "Local targets");
        Check(Workflows.Parse("open Calculator", now) == null &&
            Workflows.Parse("remind me to stretch in 10 minutes", now) == null &&
            Workflows.Parse("How can I check my PC?", now) == null, "Single-action and conversation fallthrough");
        foreach (var invalid in new[] { "then open Calculator", "open Notepad then", "open Notepad then then check my PC",
            "open https://example.org then check my PC", "open Gmail then open Calculator",
            "open Notepad /extra then open Paint", "open Settings then run a script",
            "open Calculator then remind me to stretch", "take a note", "start focus mode for 0 minutes",
            "check my PC then take a note then open Notepad", "every weekday at 25:00, check my PC",
            "check my PC then check my PC then check my PC then check my PC then check my PC then start focus mode for 5 minutes" })
        {
            try { _ = Workflows.Parse(invalid, now); }
            catch (ArgumentException) { continue; }
            throw new Exception($"Failed to reject invalid workflow “{invalid}”.");
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException($"Workflow check failed ({detail}).");
    }
}
