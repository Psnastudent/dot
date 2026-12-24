using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Dot;

public partial class PanelWindow
{
    MoveBatch? pendingSort;
    int batchIndex;
    void BrowseBatch(object sender,RoutedEventArgs e)
    {
        batchIndex += sender == OlderBatch ? 1 : -1;
        ShowUndo();
    }
    void ShowFiles(object sender,RoutedEventArgs e)
    {
        ToolSection(FilesPage,FilesTab);
        InvalidatePreview();
        ChooseFolder.IsEnabled = ReviewFiles.IsEnabled = FolderInput.IsEnabled = CanControl;
        ShowUndo();
    }
    void FolderEdited(object sender, TextChangedEventArgs e)
    {
        if (ApproveRow != null) InvalidatePreview();
    }
    void InvalidatePreview()
    {
        pendingSort = null;
        SortPreview.Children.Clear();
        ApproveRow.Visibility = Visibility.Collapsed;
        SortStatus.Text = CanControl ? "Choose a folder to review up to 100 moves." :
            "Enable computer control in Settings. Return to local mode and remove attachments first.";
    }
    void PickFolder(object sender,RoutedEventArgs e)
    {
        if (!CanControl) return;
        string? path = PrivatePicker.Choose(this, "Choose a folder on D:", [], folder:true);
        if (path != null && CanControl) FolderInput.Text = path;
    }
    void ShowMoves(MoveBatch batch, StackPanel destination)
    {
        destination.Children.Clear();
        destination.Children.Add(new TextBlock { Text = batch.Folder, FontWeight = FontWeights.SemiBold,Margin = new Thickness(0,0,0,7) });
        foreach (var move in batch.Moves)
        {
            string original = move.FileName, sorted = Path.Combine(move.Category,move.FileName);
            var lines = new StackPanel();
            lines.Children.Add(new TextBlock { Text = move.Undo ? sorted : original });
            lines.Children.Add(new TextBlock { Text = "→  " + (move.Undo ? original : sorted), Foreground = Paint("Violet"), Margin = new Thickness(0,4,0,0) });
            destination.Children.Add(new Border { Style = Theme("Box"), Child = lines, Padding = new Thickness(11) });
        }
    }
    void PreviewFiles(object sender,RoutedEventArgs e)
    {
        InvalidatePreview();
        if (!CanControl) return;
        try
        {
            string folder = Organizer.Validate(FolderInput.Text.Trim().Trim('"'));
            var items = Organizer.Preview(folder,DateTime.UtcNow);
            Audit("Folder preview");
            if (items.Length == 0) { SortStatus.Text = "No eligible files. Conflicts, links and unsupported types are skipped."; return; }
            pendingSort = new MoveBatch(folder,items,[]);
            ShowMoves(pendingSort,SortPreview);
            var create = items.Select(i => i.Category).Distinct().Where(c => !Directory.Exists(Path.Combine(folder,c))).ToList();
            SortStatus.Text = (items.Length == 1 ? "Review 1 move" : $"Review {items.Length} moves") + " below. No files will be overwritten or deleted." +
                (create.Count == 0 ? "" : "\nCreate subfolders · " + string.Join(", ", create));
            ApproveMoves.Content = items.Length == 1 ? "Approve 1 move" : $"Approve {items.Length} moves";
            ApproveRow.Visibility = Visibility.Visible;
            ShowUndo();
        }
        catch (Exception error) { SortStatus.Text = error is ArgumentException ? error.Message : "Couldn’t read that folder."; }
    }
    void CancelFiles(object sender,RoutedEventArgs e)
    {
        InvalidatePreview();
        ShowUndo();
        Audit("File preview cancelled");
    }
    void ApplyFiles(object sender,RoutedEventArgs e)
    {
        if (!CanControl || !FilesPage.IsVisible || pendingSort is not MoveBatch preview) return;
        InvalidatePreview();
        try
        {
            knowledge.Record("File moves approved");
            var inverse = Organizer.Apply(preview.Folder,preview.Moves);
            if (inverse.Moves.Length != 0 || inverse.CreatedFolders.Length != 0)
            {
                prefs.FileBatches.Insert(0,inverse);
                batchIndex = 0;
                prefs.Save(directory);
            }
            SortStatus.Text = $"Moved {inverse.Moves.Length} of {preview.Moves.Length}. Changed or conflicting files stay in place.";
            Audit($"Moved {inverse.Moves.Length} files");
        }
        catch (Exception) { SortStatus.Text = "Couldn’t finish or save the batch. Check the folder and undo history before exiting."; Audit("File organization interrupted"); }
        ShowUndo();
        ToolsScroll.ScrollToHome();
    }
    void ShowUndo()
    {
        bool visible = prefs.FileBatches.Count > 0 && pendingSort == null;
        SortHistory.Visibility = ShowIf(visible);
        UndoList.Children.Clear();
        UndoMoves.IsEnabled = visible && CanControl;
        if (!visible) return;
        batchIndex = Math.Clamp(batchIndex,0,prefs.FileBatches.Count-1);
        BatchNavigation.Visibility = ShowIf(prefs.FileBatches.Count > 1);
        NewerBatch.IsEnabled = batchIndex > 0;
        OlderBatch.IsEnabled = batchIndex < prefs.FileBatches.Count-1;
        var batch = prefs.FileBatches[batchIndex];
        ShowMoves(batch,UndoList);
        UndoHint.Text = $"Batch {batchIndex+1} of {prefs.FileBatches.Count}. Conflicts are skipped." +
            (batch.CreatedFolders.Length == 0 ? "" : "\nRemove only these new folders if empty · " + string.Join(", ",batch.CreatedFolders.Select(Path.GetFileName)));
        UndoMoves.Content = "Undo · restore this batch";
    }
    void RestoreFiles(object sender,RoutedEventArgs e)
    {
        if (!CanControl || !SortHistory.IsVisible || pendingSort != null || prefs.FileBatches.Count == 0) return;
        try
        {
            knowledge.Record("File restoration approved");
            var batch = prefs.FileBatches[batchIndex];
            var remaining = Organizer.Undo(batch);
            if (remaining.Moves.Length == 0 && remaining.CreatedFolders.Length == 0) prefs.FileBatches.RemoveAt(batchIndex);
            else prefs.FileBatches[batchIndex] = remaining;
            prefs.Save(directory);
            SortStatus.Text = $"Restored {batch.Moves.Length - remaining.Moves.Length} files. " +
                (remaining.Moves.Length == 0 ? "" : $"{remaining.Moves.Length} changed or conflicting files skipped.");
            Audit($"Restored {batch.Moves.Length - remaining.Moves.Length} files");
        }
        catch (Exception) { SortStatus.Text = "Couldn’t complete restoration. Check this folder and undo history."; Audit("File restoration interrupted"); }
        ShowUndo();
        ToolsScroll.ScrollToHome();
    }
}
