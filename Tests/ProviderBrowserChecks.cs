using System;
using Dot.Skydive;

namespace Dot;

internal static class ProviderBrowserChecks
{
    public static void Run()
    {
        Check(ProviderBrowserPolicy.HomeUrl("OpenAI") == "https://chatgpt.com/", "ChatGPT home URL");
        Check(ProviderBrowserPolicy.HomeUrl("Gemini") == "https://gemini.google.com/", "Gemini home URL");
        Check(ProviderBrowserPolicy.HomeUrl("Claude") == "https://claude.ai/", "Claude home URL");

        // Allowed provider and auth hosts
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://chatgpt.com/"), "allow chatgpt.com");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://chat.openai.com/c/123"), "allow chat.openai.com");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://auth.openai.com/log-in"), "allow auth.openai.com");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://gemini.google.com/app"), "allow gemini.google.com");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://claude.ai/login"), "allow claude.ai");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://accounts.google.com/v3/signin/"), "allow Google login");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://login.microsoftonline.com/common/oauth2/authorize"), "allow Microsoft login");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://appleid.apple.com/auth/authorize"), "allow Apple login");
        Check(ProviderBrowserPolicy.IsAllowedNavigation("https://challenges.cloudflare.com/turnstile"), "allow Cloudflare challenge");

        // Blocked schemes, external hosts, userinfo, and lookalike suffixes
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("http://chatgpt.com/"), "reject insecure http");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("file:///C:/Windows/win.ini"), "reject file scheme");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("javascript:alert(1)"), "reject javascript scheme");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("data:text/html,<h1>hi</h1>"), "reject data scheme");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("https://www.youtube.com/watch?v=1"), "reject external website");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("https://google.com/search?q=hi"), "reject general google search");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("https://chatgpt.com.evil.example/"), "reject suffix lookalike");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("https://user:pass@chatgpt.com/"), "reject URL userinfo");
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("about:blank"), "reject about:blank from external navigation check");
        Check(ProviderBrowserPolicy.IsAllowedInitialOrBlank("about:blank"), "allow internal about:blank reset");

        // Host badge avoids exposing query parameters
        string badge = ProviderBrowserPolicy.HostBadge("https://accounts.google.com/v3/signin?client_id=secret123");
        Check(badge.Contains("accounts.google.com", StringComparison.Ordinal) && !badge.Contains("secret123", StringComparison.Ordinal),
            "host badge strips query strings");

        // Attach script safely serializes quotes and includes paste, file-input, and drop attachment hooks
        string script = ProviderBrowserPolicy.BuildComposerAttachScript("QUJD", "Line 1\n\"quoted\" </script>");
        Check(script.Contains("QUJD", StringComparison.Ordinal) &&
            script.Contains("\\u0022quoted\\u0022", StringComparison.Ordinal) &&
            script.Contains("attached-paste", StringComparison.Ordinal) &&
            script.Contains("attached-input", StringComparison.Ordinal) &&
            script.Contains("attached-drop", StringComparison.Ordinal),
            "attach script JSON-encodes prompt safely with all attach strategies");

        string imageOnly = ProviderBrowserPolicy.BuildComposerAttachScript("QUJD", null);
        Check(imageOnly.Contains("QUJD", StringComparison.Ordinal) && imageOnly.Contains("dot-screenshot.png", StringComparison.Ordinal),
            "attach script supports direct image-only attachment");

        Console.WriteLine("PASS ProviderBrowserPolicy confinement and script helpers");
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ProviderBrowserChecks failed: " + message);
    }
}
