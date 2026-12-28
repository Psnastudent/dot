using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Dot.Skydive;

internal sealed record NoteExport(string Path, string Text);

// A separate per-user notebook keeps dictation out of ordinary notes, memories and activity logs.
internal sealed class LiveNotebook(string directory)
{
    private readonly string baseDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    internal string DirectoryPath { get; } = Path.Combine(Path.GetFullPath(directory), "live-notes");
    private string Exports => Path.Combine(DirectoryPath, "exports");
    private string FileFor(Guid id) => Path.Combine(DirectoryPath, id.ToString("N") + ".dat");

    private void CheckDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(baseDirectory) || baseDirectory.Length <= 3 ||
            !char.IsAsciiLetter(baseDirectory[0]) || baseDirectory[1..3] != @":\" ||
            baseDirectory.Contains('/') || baseDirectory.IndexOf(':', 2) >= 0 ||
            new DriveInfo(baseDirectory[..3]).DriveType != DriveType.Fixed)
            throw new IOException("Live Notes requires a dedicated folder on a fixed drive (C: or D:), not a drive root.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length <= 3) throw new IOException("Live Notes requires a dedicated folder, not a drive root.");
        string root = full[..3];
        string[] blocked = [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(root, "Windows"), Path.Combine(root, "Program Files"),
            Path.Combine(root, "Program Files (x86)"), Path.Combine(root, "ProgramData"),
            Path.Combine(root, "WindowsApps")
        ];
        if (blocked.Where(b => !string.IsNullOrEmpty(b)).Any(b =>
            (full + @"\").StartsWith(Path.TrimEndingDirectorySeparator(b) + @"\", StringComparison.OrdinalIgnoreCase) ||
            (Path.TrimEndingDirectorySeparator(b) + @"\").StartsWith(full + @"\", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Live Notes cannot use Windows or program folders.");
        for (var d = new DirectoryInfo(full); d != null; d = d.Parent)
            if (d.Exists && (d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException("Live Notes cannot use linked folders.");
    }

    internal void Save(LiveNote note)
    {
        CheckDirectory(DirectoryPath);
        Directory.CreateDirectory(DirectoryPath);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(note);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }

        var path = FileFor(note.Id);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".new";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(encrypted);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
    }

    internal List<LiveNote> Search(string term, CancellationToken ct, int offset = 0)
    {
        ct.ThrowIfCancellationRequested();
        CheckDirectory(DirectoryPath);
        if (!Directory.Exists(DirectoryPath)) return [];
        var hits = new List<LiveNote>();
        var files = new DirectoryInfo(DirectoryPath).EnumerateFiles("*.dat").OrderByDescending(f => f.LastWriteTimeUtc);
        string query = term.Trim();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var id) ||
                (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 ||
                file.Length is <= 0 or > 16_000_000) continue;
            try
            {
                byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(file.FullName), null, DataProtectionScope.CurrentUser);
                LiveNote? note;
                try { note = JsonSerializer.Deserialize<LiveNote>(plain); }
                finally { CryptographicOperations.ZeroMemory(plain); }
                if (note == null || note.Id != id ||
                    !new[] { note.Title, note.Outline, note.Transcript, note.Summary }
                        .Any(s => s.Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                if (offset-- > 0) continue;
                hits.Add(note);
                if (hits.Count >= 11) break;
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or FileNotFoundException)
            {
                // An unreadable entry remains on disk and cannot prevent opening other recordings.
            }
        }
        return hits;
    }

    internal NoteExport PrepareExport(LiveNote note, string extension)
    {
        if (extension is not ("txt" or "md" or "pdf")) throw new ArgumentException("Unknown export type.");
        CheckDirectory(Exports);
        string target = Path.Combine(Exports, $"Notes-{note.Started:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.{extension}");
        string title = extension == "md" ? "# " : "";
        string section = extension == "md" ? "## " : "";
        // Keep arbitrary dictation inert in Markdown, including links, HTML and image references.
        string Plain(string value) => extension == "md"
            ? string.Join('\n', value.ReplaceLineEndings("\n").Split('\n').Select(line => "    " + line))
            : value;
        string text = title + "Live Notes\n\n" + Plain(note.Title) + "\n\n" +
            section + "Notes\n\n" + Plain(note.Outline) + "\n\n" +
            (note.Summary.Length == 0 ? "" : section + "Local AI summary\n\n" + Plain(note.Summary) + "\n\n") +
            section + "Transcript\n\n" + Plain(note.Transcript) + "\n";
        return new NoteExport(target, text);
    }

    internal void Export(NoteExport preview)
    {
        CheckDirectory(Exports);
        var ext = Path.GetExtension(preview.Path);
        if (Path.GetDirectoryName(preview.Path) != Exports || ext is not (".txt" or ".md" or ".pdf"))
            throw new IOException("Invalid export destination.");
        Directory.CreateDirectory(Exports);
        using var stream = new FileStream(preview.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (ext == ".pdf") LiveNotePdf.Write(stream, preview.Text);
        else stream.Write(Encoding.UTF8.GetBytes(preview.Text));
    }
}
