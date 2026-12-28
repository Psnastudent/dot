using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Dot;

internal record SortMove(string FileName, string Category, long Size, DateTime Modified, bool Undo = false)
{
    public string FolderId { get; init; } = "";
    public string CategoryId { get; init; } = "";
    public string FileId { get; init; } = "";
    public long ChangeTime { get; init; }
}

internal record MoveBatch(string Folder, SortMove[] Moves, string[] CreatedFolders)
{
    public string FolderId { get; init; } = "";
    public Dictionary<string, string> CreatedIds { get; init; } = [];
    public string[] CreatedFolders { get; init; } = CreatedFolders ?? [];
}

internal sealed record SortPreviewReport(SortMove[] Moves, string[] DeniedPaths);

internal static class Organizer
{
    const FileAttributes Risky = FileAttributes.System | FileAttributes.Hidden | FileAttributes.ReparsePoint |
        FileAttributes.Offline | FileAttributes.Temporary | (FileAttributes)0x40000 | (FileAttributes)0x400000;
    internal const int Limit = 100;
    static string? Category(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".heic" or ".bmp" or ".tiff" => "Images",
        ".pdf" or ".doc" or ".docx" or ".txt" or ".rtf" or ".odt" or ".epub" => "Documents",
        ".csv" or ".xls" or ".xlsx" or ".ods" => "Spreadsheets",
        ".ppt" or ".pptx" or ".odp" => "Presentations",
        ".mp3" or ".wav" or ".aac" or ".flac" or ".m4a" or ".ogg" => "Audio",
        ".mp4" or ".mkv" or ".webm" or ".avi" or ".mov" => "Videos",
        ".zip" or ".7z" or ".rar" => "Archives",
        _ => null
    };

    static bool Inside(string folder, string parent) =>
        (Path.TrimEndingDirectorySeparator(folder) + @"\").StartsWith(Path.TrimEndingDirectorySeparator(parent) + @"\", StringComparison.OrdinalIgnoreCase);

    static bool NameAllowed(string name) => !string.IsNullOrEmpty(name) && !name.EndsWith(' ') && !name.EndsWith('.') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !name.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format);

    static bool Skip(Exception e) => e is ArgumentException or IOException or UnauthorizedAccessException;

    // Keep the entire path open without delete sharing while using it. A link or a
    // replacement directory must never redirect a reviewed move to another folder.
    sealed class Root : IDisposable
    {
        readonly List<Node> parents = [];
        public string Folder { get; }
        public string Id => parents[^1].Id;

        public Root(string input)
        {
            input = Path.TrimEndingDirectorySeparator(input);
            if (input.Length < 4 || !char.IsAsciiLetter(input[0]) || input[1..3] != @":\" ||
                input.Contains('/') || input.IndexOf(':', 2) >= 0 ||
                new DriveInfo(input[..3]).DriveType != DriveType.Fixed || input[3..].Split('\\').Any(part => !NameAllowed(part)))
                throw new ArgumentException("Choose a regular folder on a local drive (C: or D:).");
            Folder = Path.GetFullPath(input);
            string drive = Folder[..3];
            string[] protectedPaths = [
                AppContext.BaseDirectory, @"D:\wt\Dot", @"D:\ollama_models", @"D:\Ollama",
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Path.Combine(drive, "Windows"), Path.Combine(drive, "Program Files"),
                Path.Combine(drive, "Program Files (x86)"), Path.Combine(drive, "ProgramData"),
                Path.Combine(drive, "WindowsApps")
            ];
            if (protectedPaths.Where(p => !string.IsNullOrEmpty(p)).Any(p => Inside(Folder, p) || Inside(p, Folder)))
                throw new ArgumentException("Select a separate folder on C: or D: outside Dot, Windows, applications and models.");
            try
            {
                string path = drive;
                var parts = Folder[3..].Split('\\');
                for (int i = 0; i < parts.Length; i++)
                {
                    path = Path.Combine(path, parts[i]);
                    parents.Add(new Node(path, true, allowHiddenAncestor: i < parts.Length - 1));
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException)
            {
                Dispose();
                throw new UnauthorizedAccessException("Windows denied access to this folder: " + Folder, e);
            }
            catch (Exception e) when (Skip(e))
            {
                Dispose();
                throw new ArgumentException("Choose an accessible local folder on C: or D: without links or online-only files.", e);
            }
        }

        public void Dispose() { foreach (var parent in parents) parent.Dispose(); }
    }

    public static string Validate(string input)
    {
        using var root = new Root(input);
        return root.Folder;
    }

    public static SortMove[] Preview(string input, DateTime before) => PreviewWithReport(input, before).Moves;

    internal static SortPreviewReport PreviewWithReport(string input, DateTime before)
    {
        using var root = new Root(input);
        var list = new List<SortMove>();
        var denied = new List<string>();
        foreach (var file in new DirectoryInfo(root.Folder).EnumerateFiles())
        {
            if (Category(file.Name) is not string group || !NameAllowed(file.Name) || file.Name.StartsWith('~') ||
                (file.Attributes & (Risky | FileAttributes.ReadOnly)) != 0) continue;
            try
            {
                using var source = new Node(file.FullName, false, true);
                if (source.Modified > before) continue;
                var target = Path.Combine(root.Folder, group);
                string categoryId = "";
                if (Path.Exists(target))
                {
                    using var destination = new Node(target, true);
                    if (Path.Exists(Path.Combine(target, file.Name))) continue;
                    categoryId = destination.Id;
                }
                list.Add(new(file.Name, group, source.Size, source.Modified)
                {
                    FolderId = root.Id, CategoryId = categoryId, FileId = source.Id, ChangeTime = source.ChangeTime
                });
                if (list.Count == Limit) break;
            }
            catch (UnauthorizedAccessException) { denied.Add(file.Name); }
            catch (IOException) { denied.Add(file.Name); }
            catch (ArgumentException) { }
        }
        return new(list.ToArray(), denied.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    // Never throw cancellation after a rename. The caller must always receive
    // the exact inverse entries and folder identities for completed operations.
    public static MoveBatch Apply(string folder, SortMove[] preview, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return new(folder, [], []);
        using var root = new Root(folder);
        var created = new Dictionary<string,string>();
        var done = new List<SortMove>();
        foreach (var move in preview.Take(Limit))
        {
            if (ct.IsCancellationRequested) break;
            if (!move.Undo && TryMove(root, move, created) is { } inverse) done.Add(inverse);
        }
        return new(root.Folder, done.ToArray(), created.Keys.ToArray()) { FolderId = root.Id, CreatedIds = created };
    }

    public static MoveBatch Undo(MoveBatch batch, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return batch;
        using var root = new Root(batch.Folder);
        if (root.Id != batch.FolderId) return batch;
        var remaining = new List<SortMove>();
        var created = new Dictionary<string,string>();
        foreach (var move in batch.Moves)
            if (ct.IsCancellationRequested || !move.Undo || TryMove(root, move, created) == null)
                remaining.Add(move);

        // Never enumerate or remove a directory from an arbitrary saved path. Only
        // consider a direct category child with the exact identity we created.
        foreach (string group in new[] { "Images", "Documents", "Spreadsheets", "Presentations", "Audio", "Videos", "Archives" })
        {
            string path = Path.Combine(root.Folder, group);
            if (!batch.CreatedFolders.Contains(path) || !batch.CreatedIds.TryGetValue(path, out string? id)) continue;
            if (ct.IsCancellationRequested || remaining.Any(m => m.Category == group))
            {
                created[path] = id;
                continue;
            }
            try
            {
                using var dir = new Node(path, true, true);
                if (dir.Id != id) continue;
                if (!Directory.EnumerateFileSystemEntries(path).Any() && !ct.IsCancellationRequested &&
                    SetFileInformationByHandle(dir.Handle, 4, [1], 1)) continue; // FileDispositionInfo, empty directory only
            }
            catch (FileNotFoundException) { continue; }
            catch (Exception e) when (Skip(e)) { }
            created[path] = id;
        }
        return new(root.Folder, remaining.ToArray(), created.Keys.ToArray()) { FolderId = root.Id, CreatedIds = created };
    }

    // Compatibility with the original in-memory inverse-only API.
    public static SortMove[] Move(string input, IEnumerable<SortMove> moves)
    {
        using var root = new Root(input);
        var created = new Dictionary<string,string>();
        return moves.Take(Limit).Select(m => TryMove(root, m, created)).OfType<SortMove>().ToArray();
    }

    static SortMove? TryMove(Root root, SortMove move, Dictionary<string,string> created)
    {
        if (move.FolderId != root.Id || !NameAllowed(move.FileName) || move.FileName.StartsWith('~') ||
            Category(move.FileName) is not string category || category != move.Category) return null;
        string child = Path.Combine(root.Folder, category);
        string plain = Path.Combine(root.Folder, move.FileName), sorted = Path.Combine(child, move.FileName);
        try
        {
            using var existing = move.Undo ? new Node(child, true) : null;
            if (existing != null && existing.Id != move.CategoryId) return null;
            using var source = new Node(move.Undo ? sorted : plain, false, true);
            if (source.Id != move.FileId || source.Size != move.Size || source.Modified != move.Modified ||
                source.ChangeTime != move.ChangeTime) return null;

            bool create = !move.Undo && move.CategoryId == "" && !created.ContainsKey(child);
            if (create && !CreateDirectoryW(child, 0)) return null; // exclusive, never adopt an existing folder
            using var destination = move.Undo ? null : new Node(child, true);
            if (create) created[child] = destination!.Id;
            string categoryId = (existing ?? destination!).Id;
            if (categoryId != (move.CategoryId == "" ? created.GetValueOrDefault(child) : move.CategoryId)) return null;
            if (!source.MoveTo(move.Undo ? plain : sorted)) return null;
            return move with { Undo = !move.Undo, CategoryId = categoryId, ChangeTime = source.CurrentChangeTime() };
        }
        catch (Exception ex) when (Skip(ex)) { return null; }
    }

    // Open by name once, refuse links and concurrent writers, then move the same
    // Windows handle. A path-only File.Move could move a replacement after review.
    sealed class Node : IDisposable
    {
        public readonly SafeFileHandle Handle;
        public readonly string Id;
        public readonly DateTime Modified;
        public readonly long ChangeTime, Size;
        public Node(string path, bool directory, bool change = false, bool allowHiddenAncestor = false)
        {
            const uint ReadAttributes = 0x80, Delete = 0x10000, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
            FileAttributes disallowed = allowHiddenAncestor ? (Risky & ~FileAttributes.Hidden) : Risky;
            Handle = CreateFileW(@"\\?\" + path, ReadAttributes | (change ? Delete : 0),
                directory ? FileShare.ReadWrite : FileShare.Read, 0, 3, BackupSemantics | OpenReparsePoint, 0);
            try
            {
                if (Handle.IsInvalid && Marshal.GetLastWin32Error() is 2 or 3) throw new FileNotFoundException();
                if (Handle.IsInvalid && Marshal.GetLastWin32Error() == 5) throw new UnauthorizedAccessException("Access denied: " + path);
                if (Handle.IsInvalid || !Basic(Handle, 0, out var info, Marshal.SizeOf<BasicInfo>()) ||
                    !Standard(Handle, 1, out var standard, Marshal.SizeOf<StandardInfo>()) ||
                    !Identity(Handle, 18, out var identity, Marshal.SizeOf<FileId>()) || identity.Number == Guid.Empty ||
                    info.Attributes.HasFlag(FileAttributes.Directory) != directory || (info.Attributes & disallowed) != 0 ||
                    (!directory && (standard.Links != 1 || info.Attributes.HasFlag(FileAttributes.ReadOnly))))
                    throw new IOException("Unavailable or linked item.");
                var actual = new StringBuilder(path.Length + 6);
                if (GetFinalPathNameByHandleW(Handle, actual, actual.Capacity, 0) == 0 ||
                    !actual.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected path.");
                Id = $"{identity.Volume:X16}-{identity.Number:N}-{info.Created:X16}";
                Size = standard.End;
                Modified = DateTime.FromFileTimeUtc(info.Written);
                ChangeTime = info.Changed;
            }
            catch { Dispose(); throw; }
        }

        public long CurrentChangeTime() => Basic(Handle, 0, out var info, Marshal.SizeOf<BasicInfo>()) ? info.Changed : ChangeTime;

        public bool MoveTo(string target)
        {
            // FILE_RENAME_INFO. The zero ReplaceIfExists field makes collision
            // handling atomic. A handle and its padding precede FileNameLength.
            int lengthOffset = IntPtr.Size * 2;
            byte[] name = Encoding.Unicode.GetBytes(target);
            byte[] buffer = new byte[lengthOffset + 4 + name.Length + 2];
            BitConverter.TryWriteBytes(buffer.AsSpan(lengthOffset), name.Length);
            name.CopyTo(buffer, lengthOffset + 4);
            return SetFileInformationByHandle(Handle, 3, buffer, buffer.Length);
        }

        public void Dispose() => Handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] struct BasicInfo { public long Created, Accessed, Written, Changed; public FileAttributes Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct StandardInfo { public long Allocated, End; public uint Links; public byte Pending, Directory; }
    [StructLayout(LayoutKind.Sequential)] struct FileId { public ulong Volume; public Guid Number; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool CreateDirectoryW(string path, nint security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, int length, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool Basic(SafeFileHandle handle, int type, out BasicInfo info, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool Standard(SafeFileHandle handle, int type, out StandardInfo info, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool Identity(SafeFileHandle handle, int type, out FileId info, int size);
    [DllImport("kernel32.dll")]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, byte[] data, int size);
}
