using System;
using Dot.Skydive;

namespace Dot;

internal static class LocalDeskChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Local desk check failed: " + label);
        }
        foreach (string request in new[] { "Organize my files", "please organise a folder.", "undo organization",
            "files organize பண்ணு", "என் கோப்புகளை ஒழுங்குபடுத்து", "show my memories", "Edit memory",
            "delete a memory", "Remember that I study Tamil", "நினைவில் வை என் பெயர் ரவி" })
            Check(LocalDeskView.IsRequest(request), request);
        foreach (string request in new[] { "explain how to organize my files", "organize files then launch Chrome",
            @"sort files in D:\somewhere", "show someone else's memory", "remember", "do you remember me?" })
            Check(!LocalDeskView.IsRequest(request), request);
        Check(LocalDeskView.ValidateFact("நான் தமிழ் படிக்கிறேன்") == "நான் தமிழ் படிக்கிறேன்", "Tamil fact");
        foreach (string secret in new[] { "password is secret", "என் கடவுச்சொல் கருப்பு", "என் வங்கி கணக்கு", "ஓடிபி ஒன்று",
            "ஓ டி பி ஒன்று", "Account number two", "OTP 981736", "என் ஏடிஎம் பின் எண்", "API key abc" })
        {
            try { LocalDeskView.ValidateFact(secret); throw new Exception("A credential was accepted"); }
            catch (ArgumentException) { }
        }
        var test = new SortMove("paper.pdf", "Documents", 9, DateTime.UtcNow);
        string preview = LocalDeskView.DescribeBatch(@"D:\Fixture", [test], null);
        string undo = LocalDeskView.DescribeBatch(@"D:\Fixture", [test with { Undo = true }], [@"D:\Fixture\Documents"]);
        Check(preview.Contains(@"D:\Fixture\paper.pdf") && preview.Contains(@"D:\Fixture\Documents\paper.pdf"), "review full paths");
        Check(undo.IndexOf(@"Documents\paper", StringComparison.Ordinal) < undo.IndexOf(@"Fixture\paper", StringComparison.Ordinal) &&
            undo.Contains("empty"), "review reverse move and folder cleanup");
        Console.WriteLine("PASS local desk routing, Tamil sensitive facts and file review direction");
    }
}
