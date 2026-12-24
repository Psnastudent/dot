using System;
using System.Drawing;
using Dot.Capture;

namespace Dot;

internal static class ScreenSafetyChecks
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("Screen protection check failed: " + name);
    }

    // No calls to the desktop, real browser windows, accessibility services or screen capture.
    internal static void Run()
    {
        static bool Unexpected() => throw new InvalidOperationException("Unexpected browser metadata lookup");
        foreach (var app in new[] { "KeePassXC", "Bitwarden.exe", "1Password", "LastPass", "CredentialUIBroker",
            "Microsoft.CredentialUIBroker", "LogonUI", "HDFCBank", "pwsafe", "Proton Pass", "Authy", "torbrowser" })
            Check(!ScreenSafety.Allowed(app, "Untitled", Unexpected), "protected process");
        foreach (var title in new[] { "Online Banking", "HDFC NetBanking", "State Bank of India", "YONO SBI", "Chase",
            "Google Password Manager", "Windows Security", "Credential Manager", "Enter your password",
            "Private Browsing — Mozilla Firefox", "Accounts - InPrivate", "Incognito", "Private Window - Brave",
            "Private tab", "Navigation privée", "विंडो गुप्त", "மறைநிலை" })
            Check(!ScreenSafety.Allowed("chrome", title, Unexpected), "protected title");
        foreach (var label in new[] { "Incognito (2)", "2 InPrivate windows", "Private", "Privates Fenster", "シークレット" })
            Check(ScreenSafety.PrivateLabel(label), "browser mode label");
        foreach (var app in new[] { "chrome", "msedge", "firefox", "opera", "brave", "vivaldi" })
        {
            Check(!ScreenSafety.Allowed(app, "Course material", () => false), "unverified browser mode");
            Check(!ScreenSafety.Allowed(app, "", Unexpected), "untitled browser");
            Check(ScreenSafety.Allowed(app, "Course material", () => true), "verified regular browser");
        }
        Check(ScreenSafety.Allowed("notepad", "Class notes", Unexpected), "ordinary editor");
        Check(!ScreenSafety.Allowed("browser", "Class notes - Google Chrome", () => false), "browser title without a matching process name");
        Check(!ScreenSafety.Allowed("", "Class notes", Unexpected), "unverified app");

        var area = new Rectangle(-1850, 200, 400, 200);
        var covered = new ScreenSafety.Layer(area, true, Unexpected);
        var sensitive = new ScreenSafety.Layer(area, true, () => false);
        var left = new ScreenSafety.Layer(new Rectangle(-1850, 200, 200, 200), true, () => true);
        var right = new ScreenSafety.Layer(new Rectangle(-1650, 200, 200, 200), true, () => true);
        var middle = new ScreenSafety.Layer(new Rectangle(-1700, 250, 100, 100), true, () => true);
        Check(ScreenSafety.Allowed(area, [left, right, covered]), "two opaque foreground windows hide a lower window");
        Check(!ScreenSafety.Allowed(area, [left, sensitive]), "partially visible private window");
        Check(!ScreenSafety.Allowed(area, [left, right with { Opaque = false }, sensitive]), "transparent overlays do not hide content");
        Check(!ScreenSafety.Allowed(area, [middle, sensitive]), "exposed edges count");
        Check(ScreenSafety.Allowed(area, [middle, covered with { Bounds = middle.Bounds }]), "hidden inset not inspected");
        Check(ScreenSafety.Allowed(area, [covered with { Bounds = new Rectangle(-1450, 230, 5, 5) }]), "adjacent area");
        Check(!ScreenSafety.Allowed(area, [sensitive with { Bounds = new Rectangle(-1451, 230, 5, 5) }]), "one visible pixel");
        Check(!ScreenSafety.Allowed(Rectangle.Empty, []), "empty selection");
        Check(ScreenSafety.IsChromeProfilePickerClass("ProfilePickerView") &&
              ScreenSafety.IsChromeProfilePickerClass("ProfilePickerToolbar") &&
              !ScreenSafety.IsChromeProfilePickerClass("IncognitoWindow"), "recognizes Chrome profile picker views safely");
    }
}
