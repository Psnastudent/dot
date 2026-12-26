using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;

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
        "challenges.cloudflare.com"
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
            MatchesExact(normalized, "chat.openai.com", "auth.openai.com", "auth0.openai.com", "platform.openai.com", "openai.us.auth0.com"))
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
        if (uri.UserInfo.Length > 0 || uri.Port != 443) return false;
        return !string.IsNullOrWhiteSpace(uri.IdnHost) && IsAllowedHost(uri.IdnHost);
    }

    internal static bool IsAllowedInitialOrBlank(string? rawUri) =>
        string.Equals(rawUri?.Trim(), "about:blank", StringComparison.OrdinalIgnoreCase) || IsAllowedNavigation(rawUri);

    internal static bool CanNavigate(string provider, string? rawUri)
    {
        if (provider is not ("OpenAI" or "Gemini" or "Claude") || !IsAllowedInitialOrBlank(rawUri)) return false;
        if (string.Equals(rawUri?.Trim(), "about:blank", StringComparison.OrdinalIgnoreCase)) return true;
        string host = new Uri(rawUri!).IdnHost;
        return ProviderForHost(host) == provider || IsAuthHost(host);
    }

    // Sign-in redirects, other provider properties and account management pages
    // can appear in the browser but must never receive reviewed screenshot bytes.
    internal static bool CanAttach(string provider, string? url)
    {
        if (!IsAllowedNavigation(url)) return false;
        var uri = new Uri(url!);
        if (uri.Fragment.Length > 0 || uri.AbsolutePath.Length > 512) return false;
        var query = HttpUtility.ParseQueryString(uri.Query);
        foreach (string key in new[] { "code", "state", "access_token", "id_token", "redirect_uri", "login_hint", "client_id" })
            if (query[key] != null) return false;
        string? pattern = (provider, uri.IdnHost) switch
        {
            ("OpenAI", "chatgpt.com") => @"\A/(?:c/[a-zA-Z0-9_-]+/?)?\z",
            ("Gemini", "gemini.google.com") => @"\A/(?:u/[0-9]+/)?(?:app(?:/[a-zA-Z0-9_-]+)?/?)?\z",
            ("Claude", "claude.ai") => @"\A/(?:(?:new|chat/[a-zA-Z0-9_-]+)/?)?\z",
            _ => null
        };
        return pattern != null && Regex.IsMatch(uri.AbsolutePath, pattern, RegexOptions.CultureInvariant);
    }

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

    internal static string BuildComposerAttachScript(string provider, string currentUrl, string base64Png, string? questionText)
    {
        if (!CanAttach(provider, currentUrl)) throw new InvalidOperationException("Open a chat with the selected provider.");
        string selector = provider switch
        {
            "OpenAI" => "#prompt-textarea[contenteditable=true], textarea#prompt-textarea",
            "Gemini" => "rich-textarea [contenteditable=true]",
            "Claude" => "div.ProseMirror[contenteditable=true], [data-testid=chat-input][contenteditable=true]",
            _ => throw new InvalidOperationException()
        };
        string origin = JsonSerializer.Serialize(new Uri(currentUrl).GetLeftPart(UriPartial.Authority));
        string href = JsonSerializer.Serialize(currentUrl);
        string encodedImage = JsonSerializer.Serialize(base64Png ?? "");
        string encodedPrompt = JsonSerializer.Serialize(questionText ?? "");
        return $$"""
(() => {
  const pageMatches = () => window === window.top && location.origin === {{origin}} && location.href === {{href}};
  if (!pageMatches()) return 'page-changed';
  // Sign-in can be a modal on top of the normal chat route.
  const visible = el => el.getClientRects().length && getComputedStyle(el).visibility === 'visible';
  const blockers = 'dialog[open], [aria-modal=true], [type=password], [autocomplete=one-time-code]';
  if (Array.from(document.querySelectorAll(blockers)).some(visible)) return 'dialog-open';
  const rawMatches = Array.from(document.querySelectorAll({{JsonSerializer.Serialize(selector)}}))
    .filter(el => !el.disabled && !el.readOnly && el.getAttribute('aria-disabled') !== 'true' &&
      !el.closest('[inert], [aria-hidden=true]') && visible(el));
  const candidates = rawMatches.filter(el => !rawMatches.some(other => other !== el && el.contains(other)));
  if (candidates.length !== 1) return 'no-composer';
  const composer = candidates[0];
  const promptText = {{encodedPrompt}};
  const hasDraft = () => (composer.value ?? composer.textContent ?? '').trim().length > 0;
  if (promptText && hasDraft()) return 'draft-exists';
  composer.focus();
  if (!pageMatches() || document.activeElement !== composer || (promptText && hasDraft())) return 'unavailable';
  const b64 = {{encodedImage}};
  let status = '';
  if (b64) {
    const raw = atob(b64);
    const bytes = new Uint8Array(raw.length);
    for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
    const file = new File([bytes], 'dot-screenshot.png', { type: 'image/png' });
    try {
      const dtPaste = new DataTransfer();
      dtPaste.items.add(file);
      const pasteEv = new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData: dtPaste });
      if (pasteEv.clipboardData?.files.length && !composer.dispatchEvent(pasteEv)) status = 'attached-paste';
    } catch {}
    if (!status && pageMatches() && composer.isConnected) {
      try {
        const dtDrop = new DataTransfer();
        dtDrop.items.add(file);
        for (const name of ['dragenter', 'dragover', 'drop']) {
          if (!pageMatches() || !composer.isConnected) break;
          const handled = !composer.dispatchEvent(new DragEvent(name, { bubbles: true, cancelable: true, dataTransfer: dtDrop }));
          if (name === 'drop' && handled) status = 'attached-drop';
        }
      } catch {}
    }
    if (!status) return 'unconfirmed';
  }
  if (promptText) {
    if (!pageMatches() || !composer.isConnected || hasDraft()) return 'draft-changed';
    composer.focus();
    if (document.activeElement !== composer || hasDraft() || !pageMatches()) return 'draft-changed';
    if (composer.tagName === 'TEXTAREA') {
      const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')?.set;
      if (setter) setter.call(composer, promptText);
      else composer.value = promptText;
      composer.dispatchEvent(new Event('input', { bubbles: true }));
    } else {
      if (!document.execCommand('insertText', false, promptText)) return 'draft-unconfirmed';
    }
    return status ? status + '-and-filled' : 'filled';
  }
  return status || 'no-image';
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
