using System;
using System.Collections.Generic;
using Dot.Skydive;

internal static class SkydiveAppMatchChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("Skydive app match failed: " + detail);
        }

        static void Ambiguous(Action action, string hint = "full")
        {
            try { action(); }
            catch (InvalidOperationException ex) when (ex is not AppNotFoundException &&
                ex.Message.Contains(hint, StringComparison.OrdinalIgnoreCase)) { return; }
            throw new InvalidOperationException("Expected a clarification without screen fallback.");
        }

        var music = new AppEntry("Studio Music", "music", false);
        var code = new AppEntry("Studio Code", "code", true);
        var studio = new AppEntry("Studio", "studio", false);
        Ambiguous(() => AppCatalog.MatchEntry("Studio", [music, code]));
        Ambiguous(() => AppCatalog.MatchEntry("Studio", [code, music]));
        Ambiguous(() => AppCatalog.MatchEntry("tudio", [code, music]));
        Check(AppCatalog.MatchEntry("STUDIO", [code, music, studio]) == studio, "unique exact name wins");
        Check(AppCatalog.MatchEntry("Music", [code, music]) == music, "unique partial name works");
        Check(AppCatalog.MatchEntry("Missing", [code, music]) == null, "unknown name has no match");

        var article = new AppWindow(10, "notepad", "Chrome");
        var chrome = new AppWindow(20, "chrome", "Example - Google Chrome");
        var picker = new AppWindow(30, "chrome", "Who's using Chrome?");
        Check(AppCatalog.MatchWindow("Chrome", [article, chrome], 10) == 20, "process wins over title");
        Check(AppCatalog.MatchWindow("Google Chrome", [chrome, picker], 30) == 30, "active profile picker wins");
        Ambiguous(() => AppCatalog.MatchWindow("Chrome", [chrome, picker], 10));
        Ambiguous(() => AppCatalog.MatchWindow("Chrome", [picker, chrome], 10));
        Ambiguous(() => AppCatalog.MatchWindow("Chrome", [chrome, picker], 30, closing: true), "manually");
        Check(AppCatalog.MatchWindow("Chrome", [article], 10, closing: true) == 0, "never close by article title");
        Check(AppCatalog.MatchWindow("Chrome", [article, chrome], 10, closing: true) == 20, "close unique process only");
        Check(AppCatalog.MatchWindow("Edge", [new AppWindow(40, "msedge", "Example")], 0, closing: true) == 40,
            "known process aliases also work for close");
        Check(AppCatalog.MatchWindow("WhatsApp", [new AppWindow(40, "msedge", "WhatsApp - Edge")], 0) == 40,
            "single browser title fallback");
        Check(AppCatalog.MatchWindow("Music", [article, picker], 0) == 0, "unknown window has no match");

        // UWP ApplicationFrameHost hosted process matching & safety isolation
        var calcUwp = new AppWindow(50, "ApplicationFrameHost", "Calculator", 500, HostedProcessName: "CalculatorApp");
        var calcArticle = new AppWindow(51, "notepad", "Calculator", 501);
        Check(AppCatalog.MatchWindow("Calculator", [calcArticle, calcUwp], 51, closing: true) == 50,
            "closing Calculator resolves hosted CalculatorApp inside ApplicationFrameHost, ignoring Notepad title");
        Check(AppCatalog.MatchWindow("Calculator", [calcArticle], 51, closing: true) == 0,
            "never close Notepad titled Calculator");
        var secondCalcUwp = new AppWindow(52, "ApplicationFrameHost", "Calculator", 502, HostedProcessName: "CalculatorApp");
        Ambiguous(() => AppCatalog.MatchWindow("Calculator", [calcUwp, secondCalcUwp], 50, closing: true), "manually");

        // Missing vs ambiguous window & separate browser tab resolution
        static void ThrowsExact<TEx>(Action act, string expectedSubstring) where TEx : Exception
        {
            try { act(); }
            catch (TEx ex) when (ex.Message.Contains(expectedSubstring, StringComparison.OrdinalIgnoreCase)) { return; }
            throw new InvalidOperationException($"Expected {typeof(TEx).Name} containing '{expectedSubstring}'.");
        }

        var chromeNews = new AppWindow(60, "chrome", "BBC News - Google Chrome", 600);
        var chromeGit = new AppWindow(61, "chrome", "GitHub - Google Chrome", 601);
        var edgeOther = new AppWindow(62, "msedge", "Local Docs - Edge", 602);
        var fakeNewsTabDoc = new AppWindow(63, "notepad", "news tab", 603);
        var allWins = new[] { calcArticle, calcUwp, chromeNews, chromeGit, edgeOther, fakeNewsTabDoc };

        // Missing target -> WindowNotFoundException (never conflated with 'Several windows match' or 'couldn't identify a single')
        ThrowsExact<WindowNotFoundException>(() => AppCatalog.ResolveCloseFromWindows(
            new SkydiveAction(SkydiveIntent.CloseApp, Target: "Spotify"),
            allWins, () => 60, () => 60, _ => { }, _ => []), "No open Spotify window");
        ThrowsExact<WindowNotFoundException>(() => AppCatalog.ResolveCloseFromWindows(
            new SkydiveAction(SkydiveIntent.CloseApp, Target: "Calculator"),
            [calcArticle], () => 51, () => 51, _ => { }, _ => []), "No open Calculator window");

        // Unique hosted Calculator close
        var resolvedCalc = AppCatalog.ResolveCloseFromWindows(
            new SkydiveAction(SkydiveIntent.CloseApp, Target: "Calculator"),
            allWins, () => 51, () => 51, _ => { }, _ => []);
        Check(resolvedCalc.Handle == 50 && resolvedCalc.HostedProcessName == "CalculatorApp",
            "ResolveClose resolves unique UWP Calculator handle and HostedProcessName");
        Check(AppCatalog.FormatCloseLabel(resolvedCalc, "Display 2/2 (1920x1080)") ==
              "CalculatorApp · Calculator · Display 2/2 (1920x1080)",
            "close preview label formats hosted process and display cleanly");

        // Ambiguous Chrome across two monitors/windows
        ThrowsExact<InvalidOperationException>(() => AppCatalog.ResolveCloseFromWindows(
            new SkydiveAction(SkydiveIntent.CloseApp, Target: "Chrome"),
            allWins, () => 60, () => 60, _ => { }, _ => []), "Several windows match");

        // Named browser tab resolution ("close the news tab")
        var tabsByHwnd = new System.Collections.Generic.Dictionary<nint, WindowTabInfo[]>
        {
            [60] = [new("BBC News", "10.1", true, false), new("Weather", "10.2", false, false)],
            [61] = [new("GitHub", "20.1", true, false)],
            [62] = [new("Local Docs", "30.1", true, false)],
            [63] = []
        };
        var newsAction = SkydiveParser.Parse("close the news tab", false, false)!;
        Check(newsAction is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "news" },
            "close the news tab routes to close_tab with tab query, never CloseApp");
        var resolvedNews = AppCatalog.ResolveCloseFromWindows(
            newsAction, allWins, () => 63, () => 63, _ => { }, h => tabsByHwnd.GetValueOrDefault(h, []));
        Check(resolvedNews.Handle == 60 && resolvedNews.TabId == "10.1" && resolvedNews.TabTitle == "BBC News",
            "unique active news tab closes only that exact verified TabId/window");

        // Inactive/background news tab must NOT close active tab or whole Chrome window
        var bgTabsByHwnd = new System.Collections.Generic.Dictionary<nint, WindowTabInfo[]>
        {
            [60] = [new("Gmail", "10.1", true, false), new("BBC News", "10.2", false, false)],
            [61] = [new("GitHub", "20.1", true, false)],
            [62] = [new("Local Docs", "30.1", true, false)]
        };
        ThrowsExact<InvalidOperationException>(() => AppCatalog.ResolveCloseFromWindows(
            newsAction,
            [new AppWindow(60, "chrome", "Gmail - Google Chrome", 600), chromeGit, edgeOther],
            () => 60, () => 60, _ => { }, h => bgTabsByHwnd.GetValueOrDefault(h, [])),
            "background, not active");

        // Missing news tab -> TabNotFoundException
        ThrowsExact<TabNotFoundException>(() => AppCatalog.ResolveCloseFromWindows(
            newsAction, [chromeGit, edgeOther, fakeNewsTabDoc], () => 61, () => 61, _ => { },
            h => tabsByHwnd.GetValueOrDefault(h, [])),
            "No open tab matching");

        // Multiple open news tabs -> ambiguous refusal
        var multiNewsTabs = new System.Collections.Generic.Dictionary<nint, WindowTabInfo[]>
        {
            [60] = [new("BBC News", "10.1", true, false)],
            [62] = [new("Hacker News", "30.1", true, false)]
        };
        ThrowsExact<InvalidOperationException>(() => AppCatalog.ResolveCloseFromWindows(
            newsAction,
            [chromeNews, new AppWindow(62, "msedge", "Hacker News - Edge", 602)],
            () => 60, () => 60, _ => { }, h => multiNewsTabs.GetValueOrDefault(h, [])),
            "Several tabs match");

        // Safety gate on restricted tab window is never bypassed or misclassified as missing
        ThrowsExact<InvalidOperationException>(() => AppCatalog.ResolveCloseFromWindows(
            newsAction, [chromeNews], () => 60, () => 60,
            _ => throw new InvalidOperationException("Skydive paused because a private, banking, or password window is focused."),
            _ => throw new Exception("Unsafe window tabs must not be inspected")),
            "private, banking, or password");

        // Multi-display monitor description across negative left, primary, and right screens
        var displays = new[]
        {
            new System.Drawing.Rectangle(-1920, 0, 1920, 1080),
            new System.Drawing.Rectangle(0, 0, 1920, 1080)
        };
        Check(Dot.Capture.ScreenPicker.DescribeDisplay(new System.Drawing.Rectangle(-1500, 100, 400, 500), displays) ==
              "Display 1/2 (1920x1080)" &&
              Dot.Capture.ScreenPicker.DescribeDisplay(new System.Drawing.Rectangle(200, 100, 400, 500), displays) ==
              "Display 2/2 (1920x1080)" &&
              Dot.Capture.ScreenPicker.DescribeDisplay(new System.Drawing.Rectangle(200, 100, 400, 500), [displays[1]]) == "",
            "multi-display monitor resolution handles negative-origin and single-screen cleanly");

        Console.WriteLine("PASS Skydive app and window selection, ambiguity and foreground profile picker");
    }
}
