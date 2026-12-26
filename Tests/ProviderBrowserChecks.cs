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
        Check(!ProviderBrowserPolicy.IsAllowedNavigation("https://gemini.google.com:8443/app"), "reject wrong port");
        Check(ProviderBrowserPolicy.CanNavigate("OpenAI", "https://auth.openai.com/log-in") &&
            ProviderBrowserPolicy.CanNavigate("Claude", "https://accounts.google.com/o/oauth2/auth") &&
            ProviderBrowserPolicy.CanNavigate("Gemini", "https://accounts.google.com/"), "allow sign-in redirects");
        Check(!ProviderBrowserPolicy.CanNavigate("OpenAI", "https://gemini.google.com/app") &&
            !ProviderBrowserPolicy.CanNavigate("Gemini", "https://claude.ai/login") &&
            !ProviderBrowserPolicy.CanNavigate("Claude", "https://auth.openai.com/") &&
            !ProviderBrowserPolicy.CanNavigate("", "https://accounts.google.com/"), "stay on selected provider");

        foreach (var (provider, url) in new[]
        {
            ("OpenAI", "https://chatgpt.com/"), ("OpenAI", "https://chatgpt.com/c/1-2-3?model=test"),
            ("Gemini", "https://gemini.google.com/app"), ("Gemini", "https://gemini.google.com/u/1/app/123"),
            ("Claude", "https://claude.ai/new"), ("Claude", "https://claude.ai/chat/ab-cd")
        })
        {
            Check(ProviderBrowserPolicy.CanAttach(provider, url), "approved chat route");
            Check(!ProviderBrowserPolicy.CanAttach(provider == "Claude" ? "OpenAI" : "Claude", url), "cross-provider image blocked");
        }
        foreach (var url in new[]
        {
            "https://chatgpt.com/auth/login", "https://claude.ai/login", "https://gemini.google.com/signin",
            "https://claude.ai/oauth/callback", "https://chatgpt.com/?code=fake", "https://chatgpt.com/#login",
            "https://accounts.google.com/", "https://auth.openai.com/", "https://console.anthropic.com/",
            "https://claude.com/", "https://files.chatgpt.com/", "https://gemini.google.com:8080/app",
            "https://aistudio.google.com/", "https://chatgpt.com.evil.example/", "http://chatgpt.com/",
            "https://user@claude.ai/", "about:blank"
        })
            foreach (string provider in new[] { "OpenAI", "Gemini", "Claude" })
                Check(!ProviderBrowserPolicy.CanAttach(provider, url), "no image on sign-in, external, or non-chat page");

        // Host badge avoids exposing query parameters
        string badge = ProviderBrowserPolicy.HostBadge("https://accounts.google.com/v3/signin?client_id=secret123");
        Check(badge.Contains("accounts.google.com", StringComparison.Ordinal) && !badge.Contains("secret123", StringComparison.Ordinal),
            "host badge strips query strings");

        string script = ProviderBrowserPolicy.BuildComposerAttachScript("OpenAI", "https://chatgpt.com/c/123", "QUJD", "Line 1\n\"quoted\" </script>");
        Check(script.Contains("QUJD", StringComparison.Ordinal) &&
            script.Contains("\\u0022quoted\\u0022", StringComparison.Ordinal) &&
            script.Contains("attached-paste", StringComparison.Ordinal) &&
            script.Contains("attached-drop", StringComparison.Ordinal),
            "attach script JSON-encodes the prompt");
        Check(script.Contains("location.origin", StringComparison.Ordinal) && script.Contains("location.href", StringComparison.Ordinal) &&
            script.Contains("https://chatgpt.com/c/123", StringComparison.Ordinal) &&
            script.IndexOf("draft-exists", StringComparison.Ordinal) < script.IndexOf("QUJD", StringComparison.Ordinal) &&
            script.Contains("draft-exists", StringComparison.Ordinal) && script.Contains("no-composer", StringComparison.Ordinal) &&
            script.Contains("dialog-open", StringComparison.Ordinal) &&
            !script.Contains("input[type", StringComparison.Ordinal) && !script.Contains(".click(", StringComparison.Ordinal) &&
            !script.Contains("submit", StringComparison.Ordinal), "require exact page and empty chat draft before attachment, never send");

        string imageOnly = ProviderBrowserPolicy.BuildComposerAttachScript("Gemini", "https://gemini.google.com/app", "QUJD", null);
        Check(imageOnly.Contains("QUJD", StringComparison.Ordinal) && imageOnly.Contains("dot-screenshot.png", StringComparison.Ordinal),
            "attach script supports direct image-only attachment");

        using var browser = new ProviderBrowser(new System.Windows.Controls.Grid(), _ => { }, _ => { }, _ => { })
            { EmbeddedBrowserEnabled = false };
        browser.ShowProviderAsync("Claude").GetAwaiter().GetResult();
        browser.Leave();
        Check(browser.CurrentProvider == "" && browser.CurrentUrl == "" && !browser.IsReady &&
            !browser.SendToPageAsync("QUJD", null).GetAwaiter().GetResult(), "offline browser leaves no active target");

        var m1 = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var m2 = new System.Drawing.Rectangle(1920, 0, 1920, 1080);
        Check(Dot.Capture.ScreenPicker.MatchMonitor(m2, [m1, m2]) == m2 &&
              Dot.Capture.ScreenPicker.MatchMonitor(new System.Drawing.Rectangle(2000, 100, 200, 200), [m1, m2]) == m2 &&
              Dot.Capture.ScreenPicker.MatchMonitor(new System.Drawing.Rectangle(-5000, 0, 100, 100), [m1, m2]) == m1,
            "full-screen capture targets active display monitor");
        Console.WriteLine("PASS provider sign-in boundaries, chat destination and draft checks");
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ProviderBrowserChecks failed: " + message);
    }
}
