using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dot;

public partial class PanelWindow
{
    readonly Knowledge knowledge;

    internal void Audit(string action)
    {
        try { knowledge.Record(action); }
        catch (Exception) { Caption.Text = "Action log unavailable"; }
    }

    bool MemoryCommand(string input)
    {
        try
        {
            var match = Regex.Match(input, @"^(?:please )?remember(?: that)?[ :]+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (match.Success)
            {
                if (!LocalOnly) { Reply("Return to local mode to save a fact."); return true; }
                string fact = Knowledge.Validate(match.Groups[1].Value);
                Reply("Remember this on this PC?\n\n" + fact);
                Options(("Save fact", () =>
                {
                    if (!LocalOnly) { Reply("Memory stayed unchanged. Return to local mode first."); return; }
                    knowledge.SaveFact(null,fact);
                    conversation.Clear();
                    Reply("Saved on this PC.");
                }), ("Cancel", () => Reply("No fact saved.")));
                return true;
            }
            if (Regex.IsMatch(input,@"^(?:show (?:my )?memor(?:y|ies)|what do you remember(?: about me)?)[?.]?$",RegexOptions.IgnoreCase))
            {
                if (!LocalOnly) { Reply("Return to local mode to view saved facts."); return true; }
                var all = knowledge.Search("").ToList();
                Reply(all.Count == 0
                    ? "No saved facts yet. Say “Remember that …” to save one."
                    : "From your saved memories\n" + string.Join("\n", all.Select(f => f.Text)));
                return true;
            }
            var query = Regex.Match(input,@"^(?:what(?:['’]s| is| are)|when (?:is|are)|where (?:is|are)|who is) my (.+?)[?.]*$",RegexOptions.IgnoreCase);
            if (!query.Success || !LocalOnly) return false;
            var answers = knowledge.Search("my " + query.Groups[1].Value).Take(5).ToList();
            if (answers.Count == 0) return false;
            Reply("From your saved memories\n" + string.Join("\n",answers.Select(f => f.Text)));
            Audit("Memory recalled");
            return true;
        }
        catch (Exception e) { Reply(e is ArgumentException ? e.Message : "Couldn’t access local memory."); return true; }
    }
}
