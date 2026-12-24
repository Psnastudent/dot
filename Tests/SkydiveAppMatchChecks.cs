using System;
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
        Console.WriteLine("PASS Skydive app and window selection, ambiguity and foreground profile picker");
    }
}
