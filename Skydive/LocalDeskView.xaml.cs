using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Dot.Skydive;

public partial class LocalDeskView : UserControl
{
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex FileRequest = new(
        @"^(?:(?:organize|organise|sort) (?:(?:my|a|the) )?(?:files|folder)|undo (?:organization|organisation|sorting|file moves)|files (?:organize|sort) (?:pannu|பண்ணு)|(?:என் )?கோப்புகளை ஒழுங்குபடுத்து)$", MatchOptions);
    private static readonly Regex MemoryRequest = new(
        @"^(?:(?:(?:show|list|manage|edit|delete|forget|view) )?(?:(?:my|saved|a) )?(?:memories|memory|saved facts)|(?:என் )?நினைவுகளைக்? காட்டு|memory (?:kaatu|காட்டு))$", MatchOptions);
    private static readonly Regex SaveRequest = new(
        @"^(?:remember(?: that)?|நினைவில் வை|nyabagam vechuko|nyabagam vachiko)[ :]+(?<fact>.+)$", MatchOptions);
    private static readonly Regex Sensitive = new(
        @"கடவுச்சொல்|கடவுசொல்|ரகசிய|வங்கி|கணக்குஎண்|அட்டைஎண்|ஓடிபி|ஒடிபி|ஒருமுறை(?:குறி|கடவு)|ஏடிஎம்|பின்எண்|பாஸ்வேர்ட்|பாஸ்வர்ட்|கிரெடிட்|டெபிட்|யூபிஐ|சிவிவி|ஏபிஐகீ|சரிபார்ப்புக்குறி|kadavuchol|kadavusol|vangi(?:kanakku)?|otpcod|password|otp|(?:ஒன்று|இரண்டு|மூன்று|நான்கு|ஐந்து|ஆறு|ஏழு|எட்டு|ஒன்பது|பூஜ்ஜியம்){4}", MatchOptions);

    private Preferences prefs = null!;
    private Knowledge knowledge = null!;
    private Action save = null!;
    private Action<string> audit = null!;
    internal Func<bool>? CanUseLocal { get; set; }
    internal event Action? MemoryChanged;
    private Fact? editing;
    private int version;
    private bool files, applying;
    private sealed record Review(string Title, string Body, string Label, Func<CancellationToken, Task<string>> Execute,
        bool Files, DateTimeOffset Expires);
    private Review? pending;
    private CancellationTokenSource? activeFiles;

    public LocalDeskView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Stop(); };
    }

    internal void Initialize(Preferences prefs, Knowledge knowledge, Action save, Action<string> audit)
    {
        this.prefs = prefs;
        this.knowledge = knowledge;
        this.save = save;
        this.audit = audit;
    }

    private static string Words(string text) => Regex.Replace(text.Trim().TrimEnd('.', '!', '?'), @"^please\s+", "", MatchOptions);

    internal static bool IsRequest(string text)
    {
        string words = Words(text);
        return FileRequest.IsMatch(words) || MemoryRequest.IsMatch(words) || SaveRequest.IsMatch(words);
    }

    internal static string ValidateFact(string input)
    {
        string value = Knowledge.Validate(input);
        string compact = Regex.Replace(value, @"[^\p{L}\p{M}\p{N}]", "");
        if (Sensitive.IsMatch(compact) || value.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new ArgumentException("Keep credentials, codes and financial details out of memory.");
        return value;
    }

    internal static string DescribeBatch(string folder, SortMove[] moves, string[]? cleanup)
    {
        var text = new StringBuilder();
        foreach (var move in moves)
        {
            string plain = Path.Combine(folder, move.FileName);
            string sorted = Path.Combine(folder, move.Category, move.FileName);
            text.AppendLine(move.Undo ? sorted : plain).Append("→ ").AppendLine(move.Undo ? plain : sorted).AppendLine();
        }
        var folders = cleanup ?? moves.Where(m => m.CategoryId.Length == 0)
            .Select(m => Path.Combine(folder, m.Category)).Distinct().ToArray();
        if (folders.Length > 0)
        {
            text.AppendLine(cleanup == null ? "Create these folders if needed" : "Remove these Dot-created folders only if empty");
            foreach (var path in folders) text.AppendLine(path);
        }
        return text.ToString().TrimEnd();
    }

    private bool Allowed(bool fileAccess = false)
    {
        if (!IsVisible || CanUseLocal?.Invoke() != true)
        {
            Feedback.Text = "Return to local mode to continue.";
            return false;
        }
        if (fileAccess && !prefs.Skydive.AllowDesktopControl)
        {
            Feedback.Text = "Enable desktop control in Skydive settings to organize files.";
            return false;
        }
        return true;
    }

    internal void Stop()
    {
        activeFiles?.Cancel();
        version++;
        pending = null;
        editing = null;
        ReviewText.Clear();
        FactBox.Clear();
        SearchBox.Clear();
        Facts.Children.Clear();
        Batches.Children.Clear();
        ReviewPanel.Visibility = EditPanel.Visibility = Visibility.Collapsed;
        Home.Visibility = Visibility.Visible;
        Feedback.Text = activeFiles != null ? "Stopping after the current file…" : "Stopped.";
    }

    internal void Open(string text)
    {
        Stop();
        if (!Allowed() || applying) return;
        string words = Words(text);
        files = FileRequest.IsMatch(words);
        MemoryPanel.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
        FilePanel.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        MemoryTab.SetResourceReference(ForegroundProperty, files ? "Secondary" : "Accent");
        MemoryTab.SetResourceReference(BackgroundProperty, files ? "Sunken" : "Selected");
        FilesTab.SetResourceReference(ForegroundProperty, files ? "Accent" : "Secondary");
        FilesTab.SetResourceReference(BackgroundProperty, files ? "Selected" : "Sunken");
        if (files)
        {
            RefreshBatches();
            return;
        }
        var match = SaveRequest.Match(words);
        if (!match.Success) { LoadFacts(); return; }
        try { Edit(null, ValidateFact(match.Groups["fact"].Value)); }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; }
    }

    private void SwitchTab(object sender, RoutedEventArgs e) => Open(sender == FilesTab ? "organize files" : "");
    private void NewFact(object sender, RoutedEventArgs e) => Edit(null, "");
    private void FindFacts(object sender, RoutedEventArgs e) => LoadFacts();
    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; LoadFacts(); }
    }

    private async void LoadFacts()
    {
        if (!Allowed() || applying) return;
        int request = ++version;
        Facts.Children.Clear();
        string search = SearchBox.Text;
        Feedback.Text = "Reading local memories…";
        try
        {
            var matches = await Task.Run(() => knowledge.Search(search));
            if (request != version || !Allowed()) return;
            audit("Skydive searched local memories");
            Feedback.Text = matches.Count == 0 ? "No matching facts." : $"{matches.Count} saved · encrypted on this PC";
            void AddPage(int first)
            {
                if (request != version || !Allowed()) return;
                foreach (var fact in matches.Skip(first).Take(25))
                {
                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
                    var remove = new Button { Content = "Delete" };
                    remove.SetResourceReference(ForegroundProperty, "Danger");
                    remove.SetResourceReference(BackgroundProperty, "DangerWash");
                    var edit = new Button { Content = "Edit" };
                    remove.Click += (_, _) => Confirm("Delete saved fact?", fact.Text, "Approve delete", _ =>
                    {
                        if (!knowledge.Delete(fact)) return Task.FromResult("The fact changed. Review it again.");
                        MemoryChanged?.Invoke();
                        return Task.FromResult("Fact deleted.");
                    });
                    edit.Click += (_, _) => Edit(fact, fact.Text);
                    DockPanel.SetDock(remove, Dock.Right);
                    DockPanel.SetDock(edit, Dock.Right);
                    row.Children.Add(remove);
                    row.Children.Add(edit);
                    row.Children.Add(new TextBlock { Text = fact.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                    Facts.Children.Add(row);
                }
                if (first + 25 >= matches.Count) return;
                var more = new Button { Content = "Show more" };
                more.Click += (_, _) => { Facts.Children.Remove(more); AddPage(first + 25); };
                Facts.Children.Add(more);
            }
            AddPage(0);
        }
        catch (Exception) { if (request == version) Feedback.Text = "Cannot read local memories right now."; }
    }

    private void Edit(Fact? fact, string value)
    {
        if (!Allowed() || applying) return;
        version++;
        editing = fact;
        Home.Visibility = Visibility.Collapsed;
        EditPanel.Visibility = Visibility.Visible;
        FactBox.Text = value;
        FactBox.Focus();
        Feedback.Text = "Nothing is saved until you approve.";
    }

    private void ReviewFact(object sender, RoutedEventArgs e)
    {
        if (!Allowed()) return;
        string value;
        try { value = ValidateFact(FactBox.Text); }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; return; }
        var original = editing;
        string detail = original == null ? value : $"Current\n{original.Text}\n\nReplace with\n{value}";
        Confirm(original == null ? "Remember this fact?" : "Update this fact?", detail, "Approve save", _ =>
        {
            if (original != null && !knowledge.Search(original.Text).Contains(original))
                return Task.FromResult("The fact changed. Review it again.");
            knowledge.SaveFact(original?.Id, ValidateFact(value));
            MemoryChanged?.Invoke();
            return Task.FromResult("Saved on this PC.");
        });
    }

    private void RefreshBatches()
    {
        Batches.Children.Clear();
        if (!Allowed(true)) return;
        foreach (var batch in prefs.FileBatches)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = $"Review undo · {batch.Moves.Length} files\n{batch.Folder}", TextWrapping = TextWrapping.Wrap },
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            button.Click += (_, _) =>
            {
                var snapshot = batch with
                {
                    Moves = batch.Moves.ToArray(),
                    CreatedFolders = batch.CreatedFolders.ToArray(),
                    CreatedIds = new(batch.CreatedIds)
                };
                Confirm("Undo this batch?", DescribeBatch(snapshot.Folder, snapshot.Moves, snapshot.CreatedFolders),
                    "Approve undo", ct => Apply(snapshot.Folder, snapshot.Moves, batch, ct, snapshot));
            };
            Batches.Children.Add(button);
        }
        Feedback.Text = prefs.FileBatches.Count == 0 ? "No previous batches." : "Changed files and existing destinations will be skipped.";
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        if (!Allowed(true) || applying) return;
        int request = ++version;
        try
        {
            string? folder = PrivatePicker.Choose(Window.GetWindow(this), "Choose one folder on C: or D:", [], folder: true);
            if (folder == null || request != version || !Allowed(true)) return;
            Feedback.Text = "Preparing preview…";
            var report = await Task.Run(() => Organizer.PreviewWithReport(folder, DateTime.UtcNow));
            if (request != version || !Allowed(true)) return;
            string deniedNote = report.DeniedPaths.Length == 0
                ? ""
                : $" Skipped {report.DeniedPaths.Length} denied/locked item(s): {string.Join(", ", report.DeniedPaths.Take(3))}" +
                  (report.DeniedPaths.Length > 3 ? "…" : "") + ".";
            if (report.Moves.Length == 0) { Feedback.Text = "No eligible files with free destinations." + deniedNote; return; }
            string detail = DescribeBatch(folder, report.Moves, null) + (deniedNote.Length > 0 ? "\n\n" + deniedNote.TrimStart() : "");
            Confirm($"Move {report.Moves.Length} files?", detail, "Approve moves", ct => Apply(folder, report.Moves, null, ct));
        }
        catch (UnauthorizedAccessException) { if (request == version) Feedback.Text = "Windows denied access to this folder or an entry inside it."; }
        catch (Exception) { if (request == version) Feedback.Text = "Choose an accessible, separate local folder on C: or D: outside Dot and system directories."; }
    }

    private async Task<string> Apply(string folder, SortMove[] moves, MoveBatch? undo, CancellationToken ct, MoveBatch? snapshot = null)
    {
        if (undo != null && (snapshot == null || !prefs.FileBatches.Contains(undo) ||
            !undo.Moves.SequenceEqual(snapshot.Moves) || !undo.CreatedFolders.SequenceEqual(snapshot.CreatedFolders) ||
            undo.CreatedIds.Count != snapshot.CreatedIds.Count ||
            snapshot.CreatedIds.Any(pair => !undo.CreatedIds.TryGetValue(pair.Key, out string? id) || id != pair.Value)))
            return "Undo history changed. Review it again.";
        // Confirm preferences can still be written before moving anything. Keep
        // the inverse in memory even if the disk becomes unavailable afterward.
        save();
        // Let the worker return a partial inverse even after Stop or hiding
        // this panel. Cancelling the task itself could discard that history.
        var result = await Task.Run(() => snapshot == null
            ? Organizer.Apply(folder, moves, ct) : Organizer.Undo(snapshot, ct));
        if (undo != null) prefs.FileBatches.Remove(undo);
        if (result.Moves.Length > 0 || result.CreatedFolders.Length > 0) prefs.FileBatches.Insert(0, result);
        int count = undo == null ? result.Moves.Length : moves.Length - result.Moves.Length;
        string report = (ct.IsCancellationRequested ? "Stopped. " : "") +
            $"{(undo == null ? "Moved" : "Restored")} {count} of {moves.Length} files.";
        if (undo != null && (result.Moves.Length != 0 || result.CreatedFolders.Length != 0))
            report += $" Still in undo history · {result.Moves.Length} files, {result.CreatedFolders.Length} folders.";
        if (undo == null && result.Moves.Length == 0 && result.CreatedFolders.Length > 0)
            report += " Review undo for the created folders.";
        try { save(); }
        catch (Exception) { report += " Undo history is only in memory. Keep Dot open."; }
        audit($"Skydive {(undo == null ? "organization" : "undo")} " +
            $"{(ct.IsCancellationRequested ? "stopped" : "processed")} · {count}/{moves.Length} files");
        return report;
    }

    private void Confirm(string title, string body, string label, Func<CancellationToken, Task<string>> execute)
    {
        if (applying || !Allowed(files)) return;
        version++;
        body = body.ReplaceLineEndings("\r\n");
        pending = new(title, body, label, execute, files, DateTimeOffset.UtcNow.AddMinutes(2));
        ReviewTitle.Text = title;
        ReviewText.Text = body;
        ReviewText.ScrollToHome();
        ApproveButton.Content = label;
        Home.Visibility = EditPanel.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Visible;
        CancelButton.Focus();
        Feedback.Text = "Check the full preview. Approval expires in two minutes.";
        audit("Skydive local change preview shown");
    }

    private void CancelReview(object sender, RoutedEventArgs e)
    {
        if (applying) return;
        audit("Skydive local change cancelled");
        Open(files ? "organize files" : "");
    }

    private async void Approve(object sender, RoutedEventArgs e)
    {
        if (pending is not { } review || applying || !Allowed(review.Files)) return;
        pending = null;
        if (review.Expires <= DateTimeOffset.UtcNow)
        {
            Feedback.Text = "Preview expired. Cancel and review again.";
            return;
        }
        if (!ReviewPanel.IsVisible || review.Files != files || ReviewTitle.Text != review.Title ||
            ReviewText.Text != review.Body || !Equals(ApproveButton.Content, review.Label))
        {
            Feedback.Text = "Preview changed. Cancel and review again.";
            audit("Skydive changed local preview blocked");
            return;
        }
        int request = version;
        using var stop = activeFiles = review.Files ? new CancellationTokenSource() : null;
        applying = true;
        Home.IsEnabled = ApproveButton.IsEnabled = CancelButton.IsEnabled = false;
        Feedback.Text = "Applying the approved change…";
        string result;
        try
        {
            audit("Skydive local change approved");
            result = await review.Execute(stop?.Token ?? CancellationToken.None);
        }
        catch (Exception) { result = "Could not finish. Check the current contents before retrying."; }
        finally
        {
            activeFiles = null;
            applying = false;
            Home.IsEnabled = ApproveButton.IsEnabled = CancelButton.IsEnabled = true;
        }
        if (!IsVisible || (request != version && stop?.IsCancellationRequested != true) || !Allowed(review.Files)) return;
        Open(files ? "organize files" : "");
        Feedback.Text = result;
    }
}
