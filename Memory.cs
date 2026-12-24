using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Dot;

public partial class PanelWindow
{
    readonly Knowledge knowledge;
    Fact? editing;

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
                    Reply("Saved in Tools → Memory.");
                }), ("Cancel", () => Reply("No fact saved.")));
                return true;
            }
            if (Regex.IsMatch(input,@"^(?:show (?:my )?memor(?:y|ies)|what do you remember(?: about me)?)[?.]?$",RegexOptions.IgnoreCase))
            {
                SelectTab(TabTools);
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

    void ToolSection(FrameworkElement page, Button tab)
    {
        foreach (var p in new FrameworkElement[] {MemoryPage,LogPage,FilesPage}) p.Visibility = ShowIf(p == page);
        foreach (var b in new[] {MemoryTab,LogTab,FilesTab})
        {
            b.Foreground = Paint(b == tab ? "Violet" : "Secondary");
            b.Background = Paint(b == tab ? "Wash" : "Line");
        }
        ToolsScroll.ScrollToHome();
    }
    void ShowMemory(object sender,RoutedEventArgs e)
    {
        ToolSection(MemoryPage,MemoryTab);
        LoadFacts();
    }
    void FilterMemory(object sender, TextChangedEventArgs e)
    {
        if (FactList != null) LoadFacts();
    }
    void SaveMemory(object sender, RoutedEventArgs e)
    {
        if (!LocalOnly) { FactHint.Text = "Turn off Google to make changes."; return; }
        try
        {
            var value = Knowledge.Validate(FactInput.Text);
            if (editing != null && !PrivatePrompt.Confirm(this,$"Replace this fact?\n\n{editing.Text}\n\nWith\n{value}","Edit memory")) return;
            knowledge.SaveFact(editing?.Id,value);
            history.Clear();
            CancelMemory(sender,e);
            FactFilter.Clear();
            LoadFacts();
            FactHint.Text = "Saved on this PC.";
        }
        catch (Exception ex) { FactHint.Text = ex is ArgumentException ? ex.Message : "Couldn’t save this fact."; }
    }
    void CancelMemory(object sender,RoutedEventArgs e)
    {
        editing = null;
        FactInput.Clear();
        FactLabel.Text = "New fact";
        CancelFact.Visibility = Visibility.Collapsed;
        FactHint.Text = "";
    }
    void LoadFacts()
    {
        FactList.Children.Clear();
        try
        {
            foreach (var row in knowledge.Search(FactFilter.Text))
            {
                var card = new StackPanel();
                card.Children.Add(new TextBlock { Text = row.Text, Margin = new Thickness(0,0,0,8) });
                var controls = new StackPanel { Orientation = Orientation.Horizontal };
                var edit = new Button { Content = "Edit", IsEnabled = LocalOnly };
                edit.Click += (_,_) => {
                    editing = row;
                    FactLabel.Text = "Edit fact";
                    FactInput.Text = row.Text;
                    FactHint.Text = "";
                    CancelFact.Visibility = Visibility.Visible;
                    ToolsScroll.ScrollToHome();
                    FactInput.Focus();
                };
                var remove = new Button { Content = "Delete", IsEnabled = LocalOnly, Margin = new Thickness(6,0,0,0) };
                remove.Click += (_,_) => {
                    if (!LocalOnly || !PrivatePrompt.Confirm(this,"Delete this saved fact?\n\n"+row.Text,"Forget this fact")) return;
                    try
                    {
                        knowledge.Delete(row);
                        if (editing?.Id == row.Id) CancelMemory(this,new RoutedEventArgs());
                        history.Clear();
                        LoadFacts();
                    }
                    catch (Exception) { FactHint.Text = "Couldn’t remove the fact."; }
                };
                controls.Children.Add(edit);
                controls.Children.Add(remove);
                card.Children.Add(controls);
                FactList.Children.Add(new Border { Style = Theme("Box"), Child = card });
            }
            if (FactList.Children.Count == 0)
                FactList.Children.Add(new TextBlock { Style = Theme("Muted"),Text = FactFilter.Text == "" ? "Try “Remember that my favourite colour is green” in Chat." : "No matches." });
        }
        catch (Exception) { FactHint.Text = "Couldn’t read the local database."; }
    }

    void ShowLog(object sender, RoutedEventArgs e) => LogAt(0);
    void LogAt(int offset)
    {
        ToolSection(LogPage,LogTab);
        LogPage.Children.Clear();
        var buttons = new WrapPanel { Margin = new Thickness(0,0,0,10) };
        var prev = new Button { Content = "Newer", IsEnabled = offset > 0 };
        var next = new Button { Content = "Older", Margin = new Thickness(6,0,0,0) };
        prev.Click += (_,_) => LogAt(offset-50);
        next.Click += (_,_) => LogAt(offset+50);
        buttons.Children.Add(prev);
        buttons.Children.Add(next);
        LogPage.Children.Add(buttons);
        try
        {
            var log = knowledge.Log(offset);
            next.IsEnabled = log.Count == 50;
            foreach (string line in log)
                LogPage.Children.Add(new TextBlock { Text = line, FontSize = 13, Margin = new Thickness(0,4,0,5) });
        }
        catch (Exception) { LogPage.Children.Add(new TextBlock { Text="Action log unavailable." }); }
    }
}
