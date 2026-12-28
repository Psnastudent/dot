using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Dot.Skydive;
using Microsoft.Win32;

namespace Dot;

internal record Run(DateTime At, string Title, string Result);
internal sealed class Preferences
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public string Model { get; set; } = "";
    public string Account { get; set; } = "*";
    public bool Speak { get; set; }
    public bool PrivateMode { get; set; } = true;
    public AppearanceMode Appearance { get; set; }
    public bool VoiceEnabled { get; set; } = true;
    public bool WakeWord { get; set; }
    public int WakeSensitivity { get; set; } = 50;
    public string PreferredProvider { get; set; } = "OpenAI";
    public List<Sequence> Sequences { get; set; } = [];
    public List<MoveBatch> FileBatches { get; set; } = [];
    public bool ComputerControl { get; set; }
    public bool HandsFreeApps { get; set; }
    public Dictionary<string, string> ProviderKeyIds { get; set; } = [];
    internal ISecretStore Secrets { get; private set; } = WindowsSecretStore.Instance;
    private bool migrationBlocked;
    internal string? ReadProviderKey(string provider) =>
        ProviderKeyIds.TryGetValue(provider, out var id) ? Secrets.Read(id) : null;
    public Dictionary<string, string> ProviderModels { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    public List<Run> History { get; set; } = [];
    public SkydiveSettings Skydive { get; set; } = new();

    private static string PathFor(string directory) => Path.Combine(directory, "preferences.dat");

    public static Preferences Load(string directory, ISecretStore? secrets = null)
    {
        Directory.CreateDirectory(directory);
        var path = PathFor(directory);
        secrets ??= WindowsSecretStore.Instance;
        if (!File.Exists(path)) return new() { Secrets = secrets };
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var prefs = doc.RootElement.Deserialize<Preferences>() ?? throw new InvalidDataException("Invalid preferences file.");
            prefs.Secrets = secrets;
            if (!Enum.IsDefined(prefs.Appearance)) prefs.Appearance = AppearanceMode.Windows;
            prefs.Skydive ??= new SkydiveSettings();
            prefs.Skydive.Normalize();
            if (doc.RootElement.TryGetProperty("ProviderKeys", out var previous))
            {
                // Migrate only once. Never serialize the old keys back into preferences.
                try
                {
                    using var changes = new SecretChanges(secrets);
                    var ids = new Dictionary<string, string>();
                    foreach (var item in previous.EnumerateObject())
                        if (item.Value.GetString() is { Length: > 0 } key)
                            ids[item.Name] = changes.Put(null, key);
                    prefs.ProviderKeyIds = ids;
                    prefs.Save(directory);
                    changes.Commit();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException)
                {
                    // Keep local chat available and preserve the original encrypted file for a retry.
                    prefs.ProviderKeyIds.Clear();
                    prefs.migrationBlocked = true;
                }
            }
            return prefs;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save(string directory)
    {
        string path = PathFor(directory);
        if (migrationBlocked)
            throw new InvalidOperationException("Dot couldn't move API keys to Windows Credential Manager. Check access and restart Dot to retry.");
        Skydive ??= new SkydiveSettings();
        Skydive.Normalize();
        var clear = JsonSerializer.SerializeToUtf8Bytes(this);
        try
        {
            var bytes = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path + ".new", bytes);
            File.Move(path + ".new", path, true);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string StartupName = "DotDesktopAssistant";
    public static bool Startup
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
            return key?.GetValue(StartupName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
            if (value) key.SetValue(StartupName, $"\"{Environment.ProcessPath}\" --quiet");
            else key.DeleteValue(StartupName, false);
        }
    }
}
