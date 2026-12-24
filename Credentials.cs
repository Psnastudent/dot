using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Dot;

internal interface ISecretStore
{
    string? Read(string id);
    void Write(string id, string value);
    void Delete(string id);
}

// Only access Dot's own opaque, per-install credential references. No enumeration.
internal sealed class WindowsSecretStore : ISecretStore
{
    internal static readonly WindowsSecretStore Instance = new();
    const uint Generic = 1, LocalMachine = 2;
    const int Missing = 1168, MaxBytes = 5 * 512;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public uint Flags, Type;
        public string? Target;
        public nint Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint Size;
        public nint Blob;
        public uint Persist, AttributeCount;
        public nint Attributes, Alias;
        public string? User;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool CredReadW(string target, uint type, uint flags, out nint value);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool CredWriteW([In] ref Credential credential, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern void CredFree(nint buffer);

    static string Target(string id) => Guid.TryParseExact(id, "N", out var guid)
        ? $"Dot.Desktop/{guid:N}" : throw new InvalidOperationException("Invalid Dot credential reference.");
    static InvalidOperationException Failure() => new("Windows Credential Manager could not access this Dot credential.");

    public string? Read(string id)
    {
        if (!CredReadW(Target(id), Generic, 0, out var buffer))
        {
            if (Marshal.GetLastWin32Error() == Missing) return null;
            throw Failure();
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(buffer);
            if (credential.Blob == 0 || credential.Size is 0 or > MaxBytes) throw Failure();
            int length = (int)credential.Size;
            try { return Marshal.PtrToStringUTF8(credential.Blob, length); }
            finally { Marshal.Copy(new byte[length], 0, credential.Blob, length); }
        }
        finally { CredFree(buffer); }
    }

    public void Write(string id, string value)
    {
        if (Encoding.UTF8.GetByteCount(value) is 0 or > MaxBytes)
            throw new InvalidOperationException("This value does not fit in Windows Credential Manager.");
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var credential = new Credential
            {
                Type = Generic, Persist = LocalMachine, Target = Target(id), User = "Dot",
                Size = (uint)bytes.Length, Blob = pinned.AddrOfPinnedObject()
            };
            if (!CredWriteW(ref credential, 0)) throw Failure();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            pinned.Free();
        }
    }

    public void Delete(string id)
    {
        if (!CredDeleteW(Target(id), Generic, 0) && Marshal.GetLastWin32Error() != Missing) throw Failure();
    }
}

// Keep the prior credentials recoverable if the DPAPI metadata commit fails.
internal sealed class SecretChanges(ISecretStore secrets) : IDisposable
{
    readonly Stack<(string Id, string? Old)> rollback = new();

    internal string Put(string? id, string value)
    {
        var old = id == null ? null : secrets.Read(id);
        id ??= Guid.NewGuid().ToString("N");
        if (value == old) return id;
        secrets.Write(id, value);
        rollback.Push((id, old));
        return id;
    }

    internal void Remove(string? id)
    {
        if (id == null || secrets.Read(id) is not string old) return;
        secrets.Delete(id);
        rollback.Push((id, old));
    }

    internal void Commit() => rollback.Clear();

    public void Dispose()
    {
        bool failed = false;
        while (rollback.TryPop(out var item))
        {
            try
            {
                if (item.Old == null) secrets.Delete(item.Id);
                else secrets.Write(item.Id, item.Old);
            }
            catch (InvalidOperationException) { failed = true; }
        }
        if (failed) throw new InvalidOperationException("Windows could not restore a Dot credential. Please reconnect.");
    }
}
