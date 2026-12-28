using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Dot.Skydive;

namespace Dot;

internal static class LiveNotesChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Live Notes check failed: " + label);
        }

        Check(LiveNotesView.IsStartRequest("Skydive, நான் சொல்றதை notes எடுத்துக்கோ.") &&
            LiveNotesView.IsStartRequest("Start taking notes") &&
            LiveNotesView.IsStartRequest("notes eduthuko") &&
            !LiveNotesView.IsStartRequest("Please explain how to start taking notes."), "explicit request only");

        const string sentence = "கூட்டம் Friday, 12 June. Mira will present the demo.";
        const string task = "Todo: send the report on Friday.";
        var note = LiveNote.Create().Append(sentence).Append(task).Append("Open Chrome.");
        Check(note.Transcript == string.Join('\n', sentence, task, "Open Chrome."), "original turns stay verbatim");
        Check(note.Outline.Contains("Key points") && note.Outline.Contains("Action items") &&
            note.Outline.Contains(task) && note.Outline.Contains("Mira"), "outline and tasks");
        Check(!note.Append("My OTP is 123456").Transcript.Contains("123456") &&
            !note.Append("என் கடவுச்சொல் abcdef").Transcript.Contains("abcdef"), "credentials omitted");
        foreach (var (prefix, value) in new[]
        {
            ("my OTP is", "123456"), ("My passphrase is…", "green garden"),
            ("என் ஓ டி பி", "ஒன்று இரண்டு மூன்று நான்கு"),
            ("கடவுச்சொல்", "ரோஜா"), ("என் வங்கிக் கணக்கு எண்", "௧௨௩௪௫௬")
        })
        {
            var started = note.Append(prefix);
            var masked = started.Append(value);
            Check(started.ShouldOmit(value) && !masked.Transcript.Contains(value) &&
                !masked.Outline.Contains(value) && !masked.PendingBatch().Contains(value), "credential split at a pause");
            Check(masked.Append(task).Transcript.EndsWith(task), "resume normal narration after omitted value");
        }
        var split = note.Append("my OTP is").Append("123").Append("four five six").Append("7 8 9");
        Check(!split.Transcript.Contains("123") && !split.Transcript.Contains("four five") &&
            !split.Transcript.Contains("7 8 9"), "code split over several turns");
        Check(!note.Append("654321").Transcript.Contains("654321") &&
            !note.Append("என் ஓ டி பி 909090").Transcript.Contains("909090"), "short codes and Tamil abbreviations omitted");
        Check(note.Append("Meeting on 12 June 2026.").Transcript.EndsWith("Meeting on 12 June 2026."), "normal dates remain");
        var batch = note.PendingBatch();
        var more = note.Append("Second topic.");
        more = more.WithSummary(batch, "Mira will present.");
        Check(more.PendingBatch().Trim() == "Second topic.", "summarize only new turns");
        Check(more.Append(new string('a', 6000)).PendingBatch().Length <= 1200, "bounded batches");

        var folder = Directory.CreateDirectory(
            Path.Combine(AppContext.BaseDirectory, "DotLiveNotes-" + Guid.NewGuid().ToString("N")[..8]));
        try
        {
            var book = new LiveNotebook(folder.FullName);
            book.Save(note);
            var protectedBytes = File.ReadAllBytes(Directory.GetFiles(book.DirectoryPath, "*.dat").Single());
            Check(!Encoding.UTF8.GetString(protectedBytes).Contains("Mira"), "no plaintext transcript");
            var reopened = new LiveNotebook(folder.FullName);
            var saved = reopened.Search("கூட்டம்", default).Single();
            Check(saved == note && reopened.Search("demo", default).Single() == note, "encrypted restart and search");
            reopened.Save(saved with { Title = "Sprint review", Outline = "Revised points" });
            var edited = reopened.Search("SPRINT", default).Single();
            Check(edited.Transcript == note.Transcript && edited.Outline == "Revised points", "edit without changing original");
            Check(!reopened.Search("absent", default).Any(), "filter");

            foreach (var type in new[] { "txt", "md", "pdf" })
            {
                var preview = reopened.PrepareExport(edited, type);
                Check(!File.Exists(preview.Path) && preview.Text.Contains(sentence), "review before writing");
                reopened.Export(preview);
                byte[] first = File.ReadAllBytes(preview.Path);
                if (type == "pdf")
                    Check(Encoding.ASCII.GetString(first, 0, 8) == "%PDF-1.4" && Encoding.ASCII.GetString(first[^6..]).Trim() == "%%EOF", "PDF container");
                else Check(File.ReadAllText(preview.Path) == preview.Text, "preview matches export");
                try { reopened.Export(preview); throw new Exception("Overwrote export"); }
                catch (IOException) { }
                Check(File.ReadAllBytes(preview.Path).SequenceEqual(first), "never overwrite");
            }
            try { reopened.PrepareExport(note, "../escape"); throw new Exception("Accepted unexpected extension"); }
            catch (ArgumentException) { }
            try { reopened.Search("", new CancellationToken(true)); throw new Exception("Search ignored cancellation"); }
            catch (OperationCanceledException) { }
            foreach (string blockedDir in new[] { @"C:\", @"C:\Windows", @"C:\Program Files", @"D:\" })
            {
                try { new LiveNotebook(blockedDir).Save(note); throw new Exception("Blocked dir accepted: " + blockedDir); }
                catch (IOException) { }
            }
            var nested = new LiveNotebook(Path.Combine(folder.FullName, "Custom location"));
            nested.Save(note);
            Check(nested.Search("கூட்டம்", default).Single() == note, "user folder Live Notes save and search");
        }
        finally { folder.Delete(recursive: true); }
        Console.WriteLine("PASS Skydive Live Notes, encrypted restart, multilingual search, tasks, safe exports");
    }
}
