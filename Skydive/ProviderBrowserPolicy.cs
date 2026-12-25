using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Dot.Skydive;

internal static class ProviderBrowserPolicy
{
    static readonly string[] GoogleAuthHosts =
    [
        "accounts.google.com",
        "myaccount.google.com",
        "accounts.youtube.com",
        "consent.google.com",
        "gds.google.com"
    ];

    static readonly string[] ExternalSsoHosts =
    [
        "login.live.com",
        "account.live.com",
        "login.microsoftonline.com",
        "login.microsoft.com",
        "appleid.apple.com",
        "idmsa.apple.com",
        "challenges.cloudflare.com",
        "openai.us.auth0.com"
    ];

    internal static string HomeUrl(string provider) => provider switch
    {
        "OpenAI" => "https://chatgpt.com/",
        "Gemini" => "https://gemini.google.com/",
        "Claude" => "https://claude.ai/",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unsupported virtual browser provider.")
    };

    internal static string? ProviderForHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        string normalized = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (MatchesDomain(normalized, "chatgpt.com") ||
            MatchesExact(normalized, "chat.openai.com", "auth.openai.com", "auth0.openai.com", "platform.openai.com"))
            return "OpenAI";
        if (MatchesExact(normalized, "gemini.google.com", "aistudio.google.com", "makersuite.google.com"))
            return "Gemini";
        if (MatchesDomain(normalized, "claude.ai") ||
            MatchesDomain(normalized, "claude.com") ||
            MatchesExact(normalized, "console.anthropic.com", "auth.anthropic.com"))
            return "Claude";
        return null;
    }

    internal static bool IsAuthHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        string normalized = host.Trim().TrimEnd('.').ToLowerInvariant();
        return ContainsHost(GoogleAuthHosts, normalized) || ContainsHost(ExternalSsoHosts, normalized);
    }

    internal static bool IsAllowedHost(string? host) => ProviderForHost(host) != null || IsAuthHost(host);

    internal static bool IsAllowedNavigation(string? rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri)) return false;
        if (!Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (uri.UserInfo.Length > 0) return false;
        return !string.IsNullOrWhiteSpace(uri.IdnHost) && IsAllowedHost(uri.IdnHost);
    }

    internal static bool IsAllowedInitialOrBlank(string? rawUri) =>
        string.Equals(rawUri?.Trim(), "about:blank", StringComparison.OrdinalIgnoreCase) || IsAllowedNavigation(rawUri);

    internal static string HostBadge(string? rawUri)
    {
        if (!Uri.TryCreate(rawUri?.Trim(), UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(uri.IdnHost))
            return "Protected";
        string host = uri.IdnHost.ToLowerInvariant();
        if (IsAuthHost(host)) return "Sign-in · " + host;
        return ProviderForHost(host) != null ? "Protected · " + host : "Blocked host";
    }

    internal static string BuildComposerAttachScript(string base64Png, string? questionText)
    {
        string encodedImage = JsonSerializer.Serialize(base64Png ?? "");
        string encodedPrompt = JsonSerializer.Serialize(questionText ?? "");
        return $$"""
(() => {
  const b64 = {{encodedImage}};
  const promptText = {{encodedPrompt}};
  const findComposer = () => {
    const selectors = [
      '#prompt-textarea',
      'rich-textarea [contenteditable="true"]',
      'div.ProseMirror[contenteditable="true"]',
      '[contenteditable="true"][role="textbox"]',
      'textarea'
    ];
    for (const sel of selectors) {
      const el = document.querySelector(sel);
      if (el) return el;
    }
    return null;
  };
  let attached = false;
  if (b64) {
    const raw = atob(b64);
    const bytes = new Uint8Array(raw.length);
    for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
    const file = new File([bytes], 'dot-screen.png', { type: 'image/png' });
    const dt = new DataTransfer();
    dt.items.add(file);
    const inputs = Array.from(document.querySelectorAll('input[type="file"]'));
    for (const input of inputs) {
      try {
        input.files = dt.files;
        input.dispatchEvent(new Event('change', { bubbles: true }));
        attached = true;
        break;
      } catch {}
    }
    const target = findComposer() || document.activeElement;
    if (!attached && target) {
      try {
        target.focus();
        const paste = new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData: dt });
        target.dispatchEvent(paste);
        attached = true;
      } catch {}
    }
  }
  const composer = findComposer();
  if (promptText && composer) {
    composer.focus();
    if (composer.tagName === 'TEXTAREA') {
      const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')?.set;
      if (setter) setter.call(composer, promptText);
      else composer.value = promptText;
      composer.dispatchEvent(new Event('input', { bubbles: true }));
    } else {
      document.execCommand('selectAll', false);
      document.execCommand('insertText', false, promptText);
      composer.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: promptText }));
    }
    return attached ? 'attached-and-filled' : 'filled';
  }
  if (attached) return 'attached';
  return composer ? 'no-image' : 'no-composer';
})();
""";
    }

    static bool MatchesDomain(string host, string domain) =>
        string.Equals(host, domain, StringComparison.Ordinal) ||
        host.EndsWith("." + domain, StringComparison.Ordinal);

    static bool MatchesExact(string host, params string[] domains)
    {
        foreach (string d in domains)
            if (string.Equals(host, d, StringComparison.Ordinal))
                return true;
        return false;
    }

    static bool ContainsHost(IEnumerable<string> hosts, string candidate)
    {
        foreach (string host in hosts)
            if (string.Equals(host, candidate, StringComparison.Ordinal))
                return true;
        return false;
    }
}
