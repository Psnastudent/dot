using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Dot;

internal static class FolderUiChecks
{
    public static void Run(PanelWindow panel,Preferences prefs,string directory,Action<string> snapshot)
    {
        void Click(string name)
        {
            if (panel.FindName(name) is not Button button || !button.IsEnabled) throw new Exception("Missing or disabled " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Click("FilesTab");
        var folder = Directory.CreateDirectory(Path.Combine(@"D:\wt","DotSortTest-"+Guid.NewGuid().ToString("N"))).FullName;
        string original=Path.Combine(folder,"Hello.txt"), sorted=Path.Combine(folder,"Documents","Hello.txt");
        File.WriteAllText(original,"example");
        var path = (TextBox)panel.FindName("FolderInput");
        path.Text = folder;
        if (((Button)panel.FindName("ReviewFiles")).IsEnabled) throw new Exception("Organizer active without computer control");
        prefs.ComputerControl = true;
        Click("FilesTab");
        Click("ReviewFiles");
        if (!File.Exists(original) || File.Exists(sorted)) throw new Exception("Preview moved a file.");
        snapshot("Organizer");
        Click("FilesTab");
        if (panel.FindName("ApproveMoves") is not Button approval || approval.IsVisible)
            throw new Exception("Obsolete preview can still be approved.");
        Click("ReviewFiles");
        Click("ApproveMoves");
        if (!File.Exists(sorted) || File.Exists(original)) throw new Exception("Approved move failed.");
        prefs.FileBatches = Preferences.Load(directory,prefs.Secrets).FileBatches;
        if (prefs.FileBatches.Count != 1) throw new Exception("Undo log not persisted.");
        snapshot("Undo");
        prefs.FileBatches.Insert(0,new MoveBatch(folder,[],[]));
        Click("FilesTab");
        Click("OlderBatch");
        Click("UndoMoves");
        prefs.FileBatches.Clear();
        if (File.ReadAllText(original) != "example" || Directory.EnumerateDirectories(folder).Any()) throw new Exception("Undo failed to restore folder exactly.");
        File.Delete(original);
        Directory.Delete(folder);
        prefs.ComputerControl = false;
        prefs.Save(directory);
        Click("MemoryTab");
    }
}
