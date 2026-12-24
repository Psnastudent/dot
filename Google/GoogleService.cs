using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Google;

/// <summary>Google sign-in with optional service grants. All credentials belong to the current Windows user.</summary>
public sealed partial class GoogleService
{
    private sealed record LegacyClient(string Id, string Secret);
    private sealed record LegacyAccount(string Email, string Subject, string Refresh, string[] Scopes);
    private sealed record LegacyVault(LegacyClient Client, LegacyAccount[] Accounts);
    private sealed record Client(string Id, string SecretId);
    // Only opaque credential references are stored in google.dat. Empty Refresh means sign-in only.
    private sealed record Account(string Email, string Subject, [property: JsonPropertyName("RefreshId")] string Refresh,
        string[] Scopes, bool WriteConsent = false);
    private sealed record Vault(Client Client, Account[] Accounts);
    private sealed record Token(string Access, DateTimeOffset Expiry, string Refresh, string[] Scopes);

    private static readonly HttpClient Network = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2_000_000 };

    private readonly string _path;
    private readonly ISecretStore _secrets;
    private readonly HttpClient _http;
    private readonly Action<string> _openBrowser;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly Dictionary<string, Token> _cache = new(StringComparer.OrdinalIgnoreCase);
    private Vault? _vault;
    private readonly bool _unreadable;

    public GoogleService(string dataDirectory) : this(dataDirectory, WindowsSecretStore.Instance) { }

    internal GoogleService(string dataDirectory, ISecretStore secrets)
        : this(dataDirectory, Network, url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(), secrets) { }

    internal GoogleService(string dataDirectory, HttpClient http, Action<string> openBrowser, ISecretStore secrets)
    {
        _secrets = secrets;
        _http = http;
        _openBrowser = openBrowser;
        _path = Path.Combine(dataDirectory, "google.dat");
        if (!File.Exists(_path)) return;
        try
        {
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.CurrentUser);
            try
            {
                using var doc = JsonDocument.Parse(clear);
                if (!doc.RootElement.TryGetProperty("Client", out var client)) throw new JsonException();
                if (client.TryGetProperty("Secret", out _))
                {
                    // Preserve earlier read permissions only. Old grants cannot enable writes.
                    var legacy = doc.RootElement.Deserialize<LegacyVault>() ?? throw new JsonException();
                    using var changes = new SecretChanges(_secrets);
                    var migrated = new Client(legacy.Client.Id, changes.Put(null, legacy.Client.Secret));
                    var accounts = legacy.Accounts.Select(a => new Account(a.Email, a.Subject,
                        string.IsNullOrEmpty(a.Refresh) ? "" : changes.Put(null, a.Refresh),
                        a.Scopes.Intersect(Scopes.Values).ToArray())).ToArray();
                    Save(new Vault(migrated, accounts));
                    changes.Commit();
                }
                else _vault = doc.RootElement.Deserialize<Vault>() ?? throw new JsonException();
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // An unavailable vault must not disable the rest of the assistant or be silently overwritten.
            _unreadable = true;
        }
    }

    public bool IsConfigured { get { lock (_gate) return _vault != null; } }

    public IReadOnlyList<string> Accounts
    {
        get { lock (_gate) return _vault?.Accounts.Select(a => a.Email).ToArray() ?? []; }
    }

    public bool CanRead(string email)
    {
        lock (_gate) return Find(email) is { Refresh.Length: > 0 } a && a.Scopes.Intersect(Scopes.Values).Any();
    }

    public void ImportClient(string jsonPath)
    {
        if (_unreadable)
            throw new InvalidOperationException("Windows couldn't unlock or migrate google.dat. Check Windows Credential Manager and restart Dot.");
        string id, secret;
        try
        {
            if (new FileInfo(jsonPath).Length > 65536) throw new JsonException();
            using var file = File.OpenRead(jsonPath);
            using var doc = JsonDocument.Parse(file);
            if (!doc.RootElement.TryGetProperty("installed", out var installed)) throw new JsonException();
            // Never take a token endpoint, browser target or redirect address from the imported file.
            id = Field(installed, "client_id");
            secret = Field(installed, "client_secret");
            if (!id.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(secret)) throw new JsonException();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Choose the Google OAuth client JSON downloaded for a Desktop app.");
        }
        lock (_gate)
        {
            if (_vault is { Accounts.Length: > 0 } && id != _vault.Client.Id)
                throw new InvalidOperationException("Disconnect your Google accounts before switching OAuth clients.");
            using var changes = new SecretChanges(_secrets);
            var client = new Client(id, changes.Put(_vault?.Client.SecretId, secret));
            Save(new Vault(client, _vault?.Accounts ?? []));
            changes.Commit();
        }
    }

    public void Disconnect(string email)
    {
        lock (_gate)
        {
            if (_vault == null || Find(email) is not Account account) return;
            using var changes = new SecretChanges(_secrets);
            if (account.Refresh.Length != 0) changes.Remove(account.Refresh);
            Save(_vault with { Accounts = _vault.Accounts.Where(a => !Matches(a, email)).ToArray() });
            changes.Commit();
            _cache.Remove(email);
        }
    }

    private static bool Matches(Account a, string email) => a.Email.Equals(email, StringComparison.OrdinalIgnoreCase);
    private Account? Find(string email) => _vault?.Accounts.FirstOrDefault(a => Matches(a, email));

    // Only publish the new in-memory state once the encrypted replacement has landed.
    private void Save(Vault updated)
    {
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var clear = JsonSerializer.SerializeToUtf8Bytes(updated);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.WriteAllBytes(temp, ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser));
            File.Move(temp, _path, overwrite: true);
            _vault = updated;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public Task<string> ConnectAsync(CancellationToken ct) => ConnectAsync(true, ct);

    public Task<string> ConnectAsync(bool readServices, CancellationToken ct) =>
        ConnectAsync(readServices, false, false, ct);

    public async Task<string> ConnectAsync(bool readServices, bool sendMail, bool createEvents, CancellationToken ct,
        string? emailHint = null)
    {
        ct.ThrowIfCancellationRequested();
        emailHint = GoogleSignIn.EmailHint(emailHint);
        Client client;
        lock (_gate) client = _vault?.Client ?? throw new InvalidOperationException("Import a Google Desktop app JSON first.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        try
        {
            var requested = new List<string>();
            if (readServices) requested.AddRange(Scopes.Values);
            if (sendMail) requested.Add(MailSendScope);
            if (createEvents) requested.Add(EventCreateScope);
            bool services = requested.Count != 0;
            var grant = await GoogleSignIn.AuthorizeAsync(client.Id, string.Join(' ', requested), emailHint, _openBrowser, timeout.Token);
            var token = await ExchangeAsync(client, new()
            {
                ["grant_type"] = "authorization_code", ["code"] = grant.Code,
                ["code_verifier"] = grant.Verifier, ["redirect_uri"] = grant.Redirect
            }, null, timeout.Token, requireOffline: services);
            var identity = await GetAsync("https://openidconnect.googleapis.com/v1/userinfo", token.Access, timeout.Token);
            string email = Field(identity, "email"), subject = Field(identity, "sub");
            if (email.Length == 0 || subject.Length == 0 ||
                !identity.TryGetProperty("email_verified", out var verified) || verified.ValueKind != JsonValueKind.True)
                throw new InvalidOperationException("Allow Dot to see your verified Google email address and try again.");
            // A hint can prefill Google's form, but cannot authenticate the requested account.
            if (emailHint != null && !email.Equals(emailHint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Google verified a different email. No account was changed in Dot. Use your primary address or leave the field blank.");
            // Google can include old grants. A sign-in replaces Dot's access with just the options selected now.
            token = token with { Scopes = token.Scopes.Intersect(requested).ToArray() };
            if (services && token.Scopes.Length == 0)
                throw new InvalidOperationException("Select at least one Google service when connecting.");

            lock (_gate)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (_vault?.Client != client) throw new InvalidOperationException("The OAuth client changed. Connect again.");
                if (_vault.Accounts.Any(a => Matches(a, email) != (a.Subject == subject)))
                    throw new InvalidOperationException("This account's address changed. Disconnect the old account before reconnecting.");
                using var changes = new SecretChanges(_secrets);
                string? prior = Find(email) is { Refresh.Length: > 0 } old ? old.Refresh : null;
                // Never keep an identity-only token, even if Google returned prior grants.
                if (!services) changes.Remove(prior);
                var account = services
                    ? new Account(email, subject, changes.Put(prior, token.Refresh), token.Scopes, sendMail || createEvents)
                    : new Account(email, subject, "", []);
                var others = _vault.Accounts.Where(a => !Matches(a, email));
                Save(_vault with { Accounts = [.. others, account] });
                changes.Commit();
                if (services) _cache[email] = token with { Refresh = "" };
                else _cache.Remove(email);
            }
            return email;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Google sign-in timed out. Connect again.");
        }
    }

    private async Task<Token> GetTokenAsync(string email, string? requiredScope, CancellationToken ct)
    {
        await _refresh.WaitAsync(ct);
        try
        {
            Account account;
            Client client;
            lock (_gate)
            {
                account = Find(email) ?? throw new InvalidOperationException("Connect this Google account in Dot first.");
                // Reject missing grants locally, before even contacting the token endpoint.
                bool granted = requiredScope == null ? account.Scopes.Intersect(Scopes.Values).Any()
                    : account.Scopes.Contains(requiredScope) &&
                      (requiredScope is not (MailSendScope or EventCreateScope) || account.WriteConsent);
                if (account.Refresh.Length == 0 || !granted)
                    throw new InvalidOperationException("Reconnect your Google account and grant access to this service.");
                if (_cache.TryGetValue(email, out var cached) && cached.Expiry > DateTimeOffset.UtcNow.AddMinutes(1))
                    return cached;
                client = _vault!.Client;
            }
            var refresh = _secrets.Read(account.Refresh) ??
                throw new InvalidOperationException("The stored Google permission is missing. Sign in again.");
            var token = await ExchangeAsync(client, new()
            {
                ["grant_type"] = "refresh_token", ["refresh_token"] = refresh
            }, account, ct);
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                // A concurrent disconnect or new grant must win over this refresh.
                if (!ReferenceEquals(Find(email), account) || client != _vault?.Client)
                    throw new InvalidOperationException("The Google connection changed. Please try again.");
                if (token.Refresh != refresh || !token.Scopes.SequenceEqual(account.Scopes))
                {
                    using var changes = new SecretChanges(_secrets);
                    if (token.Refresh != refresh) changes.Put(account.Refresh, token.Refresh);
                    var updated = account with { Scopes = token.Scopes };
                    Save(_vault with { Accounts = _vault.Accounts.Select(a => a == account ? updated : a).ToArray() });
                    changes.Commit();
                }
                return _cache[email] = token with { Refresh = "" };
            }
        }
        finally { _refresh.Release(); }
    }

    private async Task<Token> ExchangeAsync(Client client, Dictionary<string, string> form, Account? previous,
        CancellationToken ct, bool requireOffline = true)
    {
        form["client_id"] = client.Id;
        form["client_secret"] = _secrets.Read(client.SecretId) ??
            throw new InvalidOperationException("The stored Google client is missing. Import your Desktop client JSON again.");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(form)
        };
        var json = await SendAsync(request, ct);
        string access = Field(json, "access_token"), refresh = Field(json, "refresh_token"), scopes = Field(json, "scope");
        if (refresh.Length == 0) refresh = form.GetValueOrDefault("refresh_token", "");
        if (access.Length == 0 || !json.TryGetProperty("expires_in", out var expiry) ||
            !expiry.TryGetInt32(out var seconds) || seconds <= 0)
            throw new InvalidOperationException("Google didn't return a valid sign-in. Connect again.");
        if (requireOffline && refresh.Length == 0)
            throw new InvalidOperationException("Google didn't grant offline access. Connect again.");
        var granted = scopes.Length == 0 ? previous?.Scopes ?? [] : scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Only an explicit browser sign-in may add permissions to an existing grant.
        if (previous != null) granted = granted.Intersect(previous.Scopes).ToArray();
        return new Token(access, DateTimeOffset.UtcNow.AddSeconds(seconds), refresh, granted);
    }

    private async Task<JsonElement> GetAsync(string uri, string access, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return await SendAsync(request, ct);
    }

    private async Task<JsonElement> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var response = await _http.SendAsync(request, ct);
            ct.ThrowIfCancellationRequested();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(response.StatusCode switch
                {
                    HttpStatusCode.TooManyRequests => "Google's request limit was reached. Try again later.",
                    HttpStatusCode.Forbidden => "Check API access in Google Cloud and reconnect to grant permission.",
                    HttpStatusCode.Unauthorized => "Google access expired. Reconnect this account.",
                    HttpStatusCode.BadRequest when request.RequestUri?.Host == "oauth2.googleapis.com" => "Check your Google client and reconnect this account.",
                    HttpStatusCode.BadRequest when request.Method == HttpMethod.Post => "Google declined the request. Check the details.",
                    HttpStatusCode.BadRequest => "Google couldn't process this query. Check your search terms.",
                    _ => "Google couldn't complete this request. Try again later."
                });
            return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync(ct));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Google timed out. Try again later.");
        }
        catch (HttpRequestException) { throw new InvalidOperationException("Couldn't reach Google. Check your internet connection."); }
        catch (JsonException) { throw new InvalidOperationException("Google sent an unreadable response. Try again."); }
    }

    private static string Field(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
