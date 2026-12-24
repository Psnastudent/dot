using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dot.Google;

namespace Dot;

// Per-test, in-memory only. No account or provider test touches the Windows credential set.
internal sealed class FakeSecretStore : ISecretStore
{
    internal readonly Dictionary<string, string> Values = new();
    internal int WritesBeforeFailure = int.MaxValue;
    public string? Read(string id) => Values.GetValueOrDefault(id);
    public void Write(string id, string value)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new Exception("Non-opaque credential ID");
        if (WritesBeforeFailure-- <= 0) throw new InvalidOperationException("Synthetic write failure");
        Values[id] = value;
    }
    public void Delete(string id) => Values.Remove(id);
}

internal static class CredentialChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Credential check failed: " + reason);
    }

    internal static string ClearMetadata(string path) => Encoding.UTF8.GetString(
        ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));

    static void Legacy(string path, string text) =>
        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    internal static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("DotSecrets");
        try
        {
            string dir = folder.FullName, settings = Path.Combine(dir, "preferences.dat"), google = Path.Combine(dir, "google.dat");
            const string oldPrefs = """
                {"ProviderKeys":{"OpenAI":"synthetic-key-1","Gemini":"synthetic-key-2"},"ProviderModels":{"OpenAI":"test-model"},"Speak":true}
                """;
            Legacy(settings, oldPrefs);
            var store = new FakeSecretStore { WritesBeforeFailure = 1 };
            var unavailable = Preferences.Load(dir, store);
            Check(unavailable.Speak && unavailable.ProviderKeyIds.Count == 0 && store.Values.Count == 0, "failed migration rolls back new credentials");
            bool blocked = false;
            try { unavailable.Save(dir); }
            catch (InvalidOperationException) { blocked = true; }
            Check(blocked && ClearMetadata(settings) == oldPrefs, "legacy file preserved for retry");
            store.WritesBeforeFailure = int.MaxValue;
            var prefs = Preferences.Load(dir, store);
            Check(prefs.ReadProviderKey("OpenAI") == "synthetic-key-1" && prefs.ReadProviderKey("Gemini") == "synthetic-key-2" &&
                prefs.ProviderModels["OpenAI"] == "test-model" && prefs.Speak, "migrated keys and preferences");
            string migrated = ClearMetadata(settings);
            Check(!migrated.Contains("synthetic-key") && !migrated.Contains("ProviderKeys") && migrated.Contains("ProviderKeyIds"), "no embedded API keys");
            var loaded = Preferences.Load(dir, store);
            Check(store.Values.Count == 2 && loaded.ReadProviderKey("OpenAI") == "synthetic-key-1", "idempotent migration");
            Check(Preferences.Load(dir, new FakeSecretStore()).ReadProviderKey("OpenAI") == null, "missing key cannot fall back to file");
            using (var staged = new SecretChanges(store))
            {
                staged.Put(prefs.ProviderKeyIds["OpenAI"], "temporary-key");
                staged.Remove(prefs.ProviderKeyIds["Gemini"]);
            }
            Check(loaded.ReadProviderKey("OpenAI") == "synthetic-key-1" && loaded.ReadProviderKey("Gemini") == "synthetic-key-2", "key change rollback");

            const string oldGoogle = """
                {"Client":{"Id":"test.apps.googleusercontent.com","Secret":"synthetic-client"},"Accounts":[
                {"Email":"alex@example.test","Subject":"1","Refresh":"synthetic-grant","Scopes":["https://www.googleapis.com/auth/gmail.readonly","https://www.googleapis.com/auth/gmail.send"]},
                {"Email":"kim@example.test","Subject":"2","Refresh":"","Scopes":[]}]}
                """;
            Legacy(google, oldGoogle);
            var credentials = new FakeSecretStore { WritesBeforeFailure = 1 };
            var failed = new GoogleService(dir, credentials);
            Check(!failed.IsConfigured && ClearMetadata(google) == oldGoogle && credentials.Values.Count == 0, "Google migration rollback");
            credentials.WritesBeforeFailure = int.MaxValue;
            var service = new GoogleService(dir, credentials);
            Check(service.IsConfigured && service.Accounts.Count == 2 && service.CanRead("alex@example.test") &&
                !service.CanRead("kim@example.test") && !service.CanWrite("alex@example.test", true), "legacy read grants without write escalation");
            Check(credentials.Values.Values.Contains("synthetic-client") && credentials.Values.Values.Contains("synthetic-grant") &&
                !ClearMetadata(google).Contains("synthetic-"), "no embedded client secret or refresh token");
            var reopened = new GoogleService(dir, credentials);
            Check(credentials.Values.Count == 2 && reopened.CanRead("alex@example.test"), "Google migration idempotent");
            reopened.Disconnect("alex@example.test");
            Check(credentials.Values.Values.SequenceEqual(["synthetic-client"]), "account disconnect deletes only its refresh credential");
        }
        finally { folder.Delete(recursive: true); }
    }
}
