using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Dot;

internal static class LocalToolsChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Local tools: " + message);
    }

    public static void Run()
    {
        var now = new DateTime(2027, 3, 5, 12, 0, 0);
        foreach (var phrase in new[] { "Open Chrome", "launch Google Chrome.", "Start Chrome browser", "Please open Google Chrome browser" })
            Check(Requests.Parse(phrase, now, "*") == new Plan("open", "Chrome"), "Chrome alias: " + phrase);
        foreach (var phrase in new[] { "Open chrome.exe", @"Open D:\chrome.exe", "Open Chrome --incognito", "Open Google Chrome https://example.test" })
            Check(Requests.Parse(phrase, now, "*") == null, "reject Chrome paths, switches and URLs");
        Check(Requests.Parse("Open Chrome and Notepad", now, "*")?.Text == "Chrome, Notepad", "Chrome in an app group");
        Check(Requests.Parse("Open Chrome in 5 minutes", now, "*") == new Plan("open", "Chrome", Next: now.AddMinutes(5)), "scheduled Chrome launch");
        Check(Requests.Parse("Open Word and VS Code", now, "*")?.Text == "Word, VS Code", "additional installed applications");
        Check(Workflows.Parse("maximize Excel then minimize Word", now) != null, "window control");
        Check(Workflows.Steps("restore VLC", now).Single() == new Plan("restore", "VLC"), "standalone window control");
        foreach (var expression in new[] { "minimize unknown", "maximize Word /test", "restore Notepad, Paint", "minimize Settings" })
        {
            try { Workflows.Steps(expression, now); }
            catch (ArgumentException) { continue; }
            throw new Exception("Unsafe window target accepted");
        }
        var flow = new Sequence("Study", [new("Open","Word"),new("Note","Check chapter 1"), new("Reminder","Break",15)]);
        var plan = flow.Plan(now,"every weekday at 8 am");
        Check(plan.Repeat == "weekdays" && plan.Next == new DateTime(2027,3,8,8,0,0), "weekday from visual editor");
        var steps = Workflows.Steps(plan.Text, now);
        Check(steps.Count == 3 && steps[0].Text == "Word" && steps[1].Text == "Check chapter 1" && steps[2].Next == now.AddMinutes(15), "step translation");
        try { new Sequence("Injected", [new("Note","Study then open Word")]).Plan(now,""); throw new Exception("Step injection"); }
        catch (ArgumentException) { }

        string fixture = Path.GetFullPath(Path.Combine(@"D:\wt", "DotOrganizerTests-" + Guid.NewGuid().ToString("N")));
        if (!fixture.StartsWith(@"D:\wt\DotOrganizerTests-", StringComparison.Ordinal) || Directory.Exists(fixture))
            throw new InvalidOperationException("Invalid organizer fixture.");
        var folder = Directory.CreateDirectory(fixture);
        try
        {
            var prefs = new Preferences { Sequences = [flow] };
            prefs.Save(folder.FullName);
            var loaded = Preferences.Load(folder.FullName);
            Check(loaded.Sequences.Single().Plan(now, "") == flow.Plan(now, ""), "saved workflow");
            string[] facts = ["My Japanese class meets Friday", "My favourite colour is green"];
            Check(PersonalMemory.Context(facts, "When is Japanese class?").Contains("Friday"), "memory recall");
            Check(!PersonalMemory.Context(facts, "When is Japanese class?").Contains("green"), "skip unrelated detail");
            var home = folder.CreateSubdirectory("Inbox").FullName;
            string PathOf(string name) => Path.Combine(home, name);
            Directory.CreateDirectory(PathOf("Images"));
            File.WriteAllText(PathOf("photo.jpg"),"new");
            File.WriteAllText(PathOf(@"Images\photo.jpg"),"old");
            File.WriteAllText(PathOf("essay.pdf"),"paper");
            File.WriteAllText(PathOf("keep.exe"),"test");
            File.WriteAllText(PathOf("download.tmp"),"test");
            var list = Organizer.Preview(home, DateTime.UtcNow);
            Check(list.Length == 1 && File.Exists(PathOf("essay.pdf")), "preview excludes conflicts and executables");
            Check(Organizer.Preview(home, DateTime.UtcNow.AddMinutes(-2)).Length == 0,"new files wait on scheduled runs");
            File.AppendAllText(PathOf("essay.pdf"),"changed");
            Check(Organizer.Move(home,list).Length == 0, "skip changed files");
            var undo = Organizer.Apply(home,Organizer.Preview(home,DateTime.UtcNow));
            Check(undo.Moves.Length == 1 && undo.CreatedFolders.Single() == PathOf("Documents") &&
                File.ReadAllText(PathOf(@"Documents\essay.pdf")) == "paperchanged" &&
                File.ReadAllText(PathOf(@"Images\photo.jpg")) == "old", "sort without overwrite");
            prefs.FileBatches = [undo];
            prefs.Save(folder.FullName);
            undo = Preferences.Load(folder.FullName).FileBatches.Single();
            File.WriteAllText(PathOf("essay.pdf"), "different");
            undo = Organizer.Undo(undo);
            Check(undo.Moves.Length == 1 && File.ReadAllText(PathOf("essay.pdf")) == "different","undo never overwrites");
            File.Delete(PathOf("essay.pdf"));
            var restored = Organizer.Undo(undo);
            Check(restored.Moves.Length == 0 && restored.CreatedFolders.Length == 0 &&
                File.ReadAllText(PathOf("essay.pdf")) == "paperchanged" && !Directory.Exists(PathOf("Documents")) &&
                Directory.Exists(PathOf("Images")), "exact undo after reload");
            VerifyOrganizerSafety(folder);
            VerifyOrganizerStop(folder);
            foreach (string unsafePath in new[] { @"C:\Windows", @"C:\Program Files", @"D:\", @"\\host\files", AppContext.BaseDirectory, @"D:\wt\Dot\out\data",
                @"D:\wt\Dot", @"D:\wt", @"D:\Ollama", @"D:\ollama_models", PathOf(".."), PathOf(@"..\Inbox"), home + ":stream" })
            {
                try { Organizer.Preview(unsafePath, DateTime.UtcNow); }
                catch (ArgumentException) { continue; }
                throw new Exception("Allowed unsafe folder " + unsafePath);
            }
            // Denied file inside organizer folder is reported in PreviewWithReport, not dropped silently
            string deniedFile = PathOf("denied.txt");
            File.WriteAllText(deniedFile, "denied");
            var me = WindowsIdentity.GetCurrent().User!;
            var denyRule = new FileSystemAccessRule(me, FileSystemRights.Read | FileSystemRights.Delete, AccessControlType.Deny);
            var acl = new FileInfo(deniedFile).GetAccessControl();
            acl.AddAccessRule(denyRule);
            new FileInfo(deniedFile).SetAccessControl(acl);
            try
            {
                var rep = Organizer.PreviewWithReport(home, DateTime.UtcNow.AddMinutes(1));
                Check(rep.DeniedPaths.Contains("denied.txt", StringComparer.OrdinalIgnoreCase),
                    "organizer PreviewWithReport surfaces denied file");
            }
            finally
            {
                var restore = new FileInfo(deniedFile).GetAccessControl();
                restore.RemoveAccessRule(denyRule);
                new FileInfo(deniedFile).SetAccessControl(restore);
            }
        }
        finally
        {
            if (folder.FullName == fixture && fixture.StartsWith(@"D:\wt\DotOrganizerTests-", StringComparison.Ordinal) &&
                (folder.Attributes & FileAttributes.ReparsePoint) == 0) folder.Delete(true);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool CreateHardLinkW(string newFile, string existingFile, nint security);

    static void VerifyOrganizerStop(DirectoryInfo fixture)
    {
        // Keep the hidden-parent fixture under the test root on D:.
        var parent = fixture.CreateSubdirectory("User data");
        parent.Attributes |= FileAttributes.Hidden;
        string home = parent.CreateSubdirectory("Inbox").FullName;
        string At(string name) => Path.Combine(home, name);
        File.WriteAllText(At("note.txt"), "untouched");
        var preview = Organizer.Preview(home, DateTime.UtcNow.AddMinutes(1));
        Check(preview is [{ FileName: "note.txt" }], "user folder with hidden ancestor");
        var stopped = new CancellationToken(canceled: true);
        var skipped = Organizer.Apply(home, preview, stopped);
        Check(skipped.Moves.Length == 0 && skipped.CreatedFolders.Length == 0 &&
            !Directory.Exists(At("Documents")) && File.ReadAllText(At("note.txt")) == "untouched",
            "pre-cancelled move creates neither folders nor inverse entries");
        var batch = Organizer.Apply(home, preview);
        var pending = Organizer.Undo(batch, stopped);
        Check(batch.Moves.Length == 1 && pending.Moves.SequenceEqual(batch.Moves) &&
            pending.CreatedIds[At("Documents")] == batch.CreatedIds[At("Documents")] &&
            File.Exists(At(@"Documents\note.txt")) && !File.Exists(At("note.txt")),
            "pre-cancelled undo preserves every inverse and directory identity");
        File.WriteAllText(At(@"Documents\keep.bak"), "existing");
        var cleanup = Organizer.Undo(pending);
        Check(cleanup.Moves.Length == 0 && cleanup.CreatedFolders.Single() == At("Documents") &&
            File.ReadAllText(At("note.txt")) == "untouched", "failed directory cleanup remains retryable");
        File.Move(At(@"Documents\keep.bak"), At("keep.bak"));
        var retry = Organizer.Undo(cleanup, stopped);
        Check(retry.CreatedFolders.Single() == At("Documents") && Directory.Exists(At("Documents")),
            "pre-cancelled cleanup preserves an empty Dot-created folder");
        var complete = Organizer.Undo(retry);
        Check(complete.CreatedFolders.Length == 0 && !Directory.Exists(At("Documents")) &&
            File.ReadAllText(At("keep.bak")) == "existing", "retry only the remaining cleanup");
        Console.WriteLine("PASS organizer Stop before move, undo and cleanup, retained identities and retry");
    }

    static void VerifyOrganizerSafety(DirectoryInfo fixture)
    {
        string home = fixture.CreateSubdirectory("Organizer safety").FullName;
        string At(string name) => Path.Combine(home, name);
        SortMove[] Preview() => Organizer.Preview(home, DateTime.UtcNow);
        MoveBatch Apply(SortMove[] list) => Organizer.Apply(home, list);
        void Write(string name, string value = "paper") => File.WriteAllText(At(name), value);

        Write("sensitive.pdf");
        File.SetAttributes(At("sensitive.pdf"), FileAttributes.Hidden);
        Write("system.txt");
        File.SetAttributes(At("system.txt"), FileAttributes.System);
        Write("linked.txt");
        Check(CreateHardLinkW(At("linked copy.txt"), At("linked.txt"), 0), "synthetic hardlink");
        Write("review.txt");
        var before = Preview();
        Check(before.Length == 1 && before[0].FileName == "review.txt", "exclude links and hidden or system files");
        using (var writer = new FileStream(At("review.txt"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            Check(Preview().Length == 0 && Apply(before).Moves.Length == 0, "active writers prevent moves");
        File.Move(At("review.txt"), At("old.bak"));
        Write("review.txt");
        File.SetLastWriteTimeUtc(At("review.txt"), before[0].Modified);
        Check(Preview()[0].FileId != before[0].FileId && Apply(before).Moves.Length == 0, "same metadata replacement");
        before = Preview();
        System.Threading.Thread.Sleep(20);
        Write("review.txt", "other");
        File.SetLastWriteTimeUtc(At("review.txt"), before[0].Modified);
        Check(Apply(before).Moves.Length == 0, "in-place edit despite restored modification time");

        // A previously absent folder that appeared since preview is user-owned.
        before = Preview();
        Directory.CreateDirectory(At("Documents"));
        Check(Apply(before).Moves.Length == 0, "directory appeared after review");
        before = Preview();
        Write(@"Documents\review.txt", "user file");
        Check(Apply(before).Moves.Length == 0 && File.ReadAllText(At(@"Documents\review.txt")) == "user file", "late collision");
        File.Move(At(@"Documents\review.txt"), At("archive.bak"));
        var sorted = Apply(Preview());
        Check(sorted.Moves.Length == 1 && sorted.CreatedFolders.Length == 0, "existing folder used without ownership");
        var restored = Organizer.Undo(sorted);
        Check(restored.Moves.Length == 0 && Directory.Exists(At("Documents")) && File.Exists(At("review.txt")), "keep user's empty folder");
        File.Move(At("review.txt"), At("review.bak"));

        Write("first.jpg");
        Write("second.png");
        sorted = Apply(Preview());
        Check(sorted.Moves.Length == 2 && sorted.CreatedFolders.Single() == At("Images"), "one category for multiple files");
        Write(@"Images\unrelated.bak", "leave this alone");
        restored = Organizer.Undo(sorted);
        Check(restored.Moves.Length == 0 && restored.CreatedFolders.Single() == At("Images") &&
            File.ReadAllText(At(@"Images\unrelated.bak")) == "leave this alone", "nonempty directory is retained");
        Directory.Move(At("Images"), At("User folder"));
        Directory.CreateDirectory(At("Images"));
        restored = Organizer.Undo(restored);
        Check(Directory.Exists(At("Images")) && restored.CreatedFolders.Length == 0, "replacement directory is never removed");

        sorted = Apply(Preview());
        var changed = sorted.Moves.Single(m => m.FileName == "first.jpg");
        File.Move(At(@"Images\first.jpg"), At("retained.bak"));
        Write(@"Images\first.jpg");
        File.SetLastWriteTimeUtc(At(@"Images\first.jpg"), changed.Modified);
        restored = Organizer.Undo(sorted);
        Check(restored.Moves.Single() == changed && File.Exists(At("second.png")) &&
            !File.Exists(At("first.jpg")) && File.Exists(At(@"Images\first.jpg")), "retry only skipped identity on partial undo");
    }
}
