using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Dot.Skydive;

internal static class SkydiveVoiceUpgradeChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("Skydive voice upgrade check failed: " + detail);
        }

        // 1. Whisper phonetic & Tamil/Tanglish speech normalization
        Check(SkydivePhonetics.NormalizeTranscript("Open Santos Propine").Contains("profile", StringComparison.OrdinalIgnoreCase),
            "normalize propine to profile");
        Check(SkydivePhonetics.NormalizeTranscript("Open this sportify").Contains("spotify", StringComparison.OrdinalIgnoreCase),
            "normalize sportify to spotify");
        Check(SkydivePhonetics.NormalizeTranscript("part two podu").Equals("pattu podu", StringComparison.OrdinalIgnoreCase),
            "normalize English Whisper mishearing of pattu podu");
        Check(SkydivePhonetics.NormalizeTranscript("chrome open panno").Equals("chrome open pannu", StringComparison.OrdinalIgnoreCase),
            "normalize panno to pannu");
        Check(SkydivePhonetics.NormalizeTranscript("அடுத்த பாட்டு").Contains("adutha pattu", StringComparison.OrdinalIgnoreCase),
            "map Tamil Unicode command script");
        Check(SkydivePhonetics.NormalizeTranscript("Sanga playpane.").Contains("song", StringComparison.OrdinalIgnoreCase),
            "normalize Sanga playpane");
        Check(SkydivePhonetics.NormalizeTranscript("Song pe pane.").Contains("song play pannu", StringComparison.OrdinalIgnoreCase),
            "normalize Song pe pane");

        // 2. Phonetic name matching for Indian English & Tamil names
        Check(SkydivePhonetics.ScoreNameMatch("Santhosh", "Santos") >= 85, "Santos -> Santhosh");
        Check(SkydivePhonetics.ScoreNameMatch("Vidya Dharnis", "Bithya Dharmis") >= 78, "Bithya Dharmis -> Vidya Dharnis");
        Check(SkydivePhonetics.ScoreNameMatch("Spotify", "Sportify") >= 85, "Sportify -> Spotify");

        // 3. Tamil slang & Tanglish command parsing
        Check(SkydiveParser.Parse("Dei spotify open pannu da", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Spotify" },
            "Tanglish SOV open spotify");
        Check(SkydiveParser.Parse("chrome moodu machan", false, false) is { Intent: SkydiveIntent.CloseApp, Target: "Chrome" },
            "Tanglish close chrome");
        Check(SkydiveParser.Parse("open this Spotify", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Spotify" },
            "strip demonstrative 'this' before Spotify");
        Check(SkydiveParser.Parse("santhosh profile open pannu", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome" },
            "Tanglish Chrome profile open");
        Check(SkydiveParser.Parse("Open Santos profying", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Santos" },
            "misheard profile phrase still routes cleanly");

        Check(SkydiveParser.Parse("Kanamma pattu podu", false, false) is { Intent: SkydiveIntent.PlaySpotify, Text: "Kanamma" },
            "Tanglish play Tamil song");
        Check(SkydiveParser.Parse("spotify la Pradeep songs podu", false, false) is { Intent: SkydiveIntent.PlaySpotify, Text: "Pradeep" },
            "Tanglish artist songs on Spotify");
        Check(SkydiveParser.Parse("pattu podu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
            "Tanglish play media");
        Check(SkydiveParser.Parse("Sanga playpane.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
            "real voice slip: Sanga playpane");
        Check(SkydiveParser.Parse("Patu play pannu.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
            "real voice slip: Patu play pannu");
        Check(SkydiveParser.Parse("Songa play pannu.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
            "real voice slip: Songa play pannu");
        Check(SkydiveParser.Parse("Song pe pane.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
            "real voice slip: Song pe pane");
        Check(SkydiveParser.Parse("spotify la pattu podu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
            "Tanglish generic song on Spotify plays media");
        Check(SkydiveParser.Parse("vera song podu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_next" },
            "Tanglish another song -> next track");
        Check(SkydiveParser.Parse("sanga stop pannu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" },
            "Tanglish songa stop -> pause");
        Check(SkydiveParser.Parse("Off pannu.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" },
            "real voice slip: Off pannu pauses instead of playing");
        Check(SkydiveParser.Parse("Off, pannu.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" },
            "real voice slip: Off, pannu pauses cleanly");
        Check(SkydiveParser.Parse("Spotify off pannu.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" },
            "Spotify off pannu pauses playback");
        Check(SkydiveParser.Parse("Song of play pannu.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
            "real voice slip: Song of play pannu still plays");
        Check(SkydiveParser.Parse("Sangah pannu.", false, false)?.Target != "media_next",
            "Sangah pannu must not skip to next track");
        Check(SkydiveParser.Parse("Next is Angpo.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_next" },
            "real voice slip: Next is Angpo -> next track");
        Check(SkydiveParser.Parse("Next, the song.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_next" },
            "Next, the song -> next track");
        Check(SkydiveParser.Parse("Next to song.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_next" },
            "Next to song -> next track");
        Check(SkydiveParser.Parse("São nde kore.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "volume_down" },
            "real voice slip: Sao nde kore -> volume down");
        Check(SkydiveParser.Parse("previous song quote.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_prev" } &&
              SkydiveParser.Parse("Previous song poem.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_prev" },
            "previous song with trailing noise stays previous track");
        Check(SkydiveParser.Parse("Have fun, man!", false, false) == null,
            "casual noise phrase never triggers playback");
        Check(WhisperSpeechEngine.IsLikelyNoiseHallucination("그가가 넸요.", 0.80f, 0.10f, commandMode: true),
            "command mode filters Hangul Whisper noise hallucinations");
        Check(SkydiveParser.Parse("chrome ah open pannu", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Chrome" },
            "Tanglish accusative -ah app open");
        Check(SkydiveParser.Parse("keezha thallu", false, false) is { Intent: SkydiveIntent.Scroll, Amount: < 0 },
            "Tanglish keezha thallu scroll down");
        Check(SkydiveParser.Parse("volume kammi", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "volume_down" },
            "Tanglish short volume kammi");
        Check(SkydiveParser.Parse("adutha pattu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_next" },
            "Tanglish next song");
        Check(SkydiveParser.Parse("munnadi pattu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_prev" },
            "Tanglish previous song");
        Check(SkydiveParser.Parse("pattu niruthu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" },
            "Tanglish pause song");
        Check(SkydiveParser.Parse("sound kora", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "volume_down" },
            "Tanglish volume down");
        Check(SkydiveParser.Parse("volume athigam pannu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "volume_up" },
            "Tanglish volume up");
        Check(SkydiveParser.Parse("mute pannu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "volume_mute" },
            "Tanglish mute");
        Check(SkydiveParser.Parse("niruthu", false, false) is { Intent: SkydiveIntent.Stop },
            "Tanglish stop");
        Check(SkydiveParser.Parse("ama send pannu", false, true) is { Intent: SkydiveIntent.Confirm },
            "Tanglish confirm pending action");
        Check(SkydiveParser.Parse("vendam", false, true) is { Intent: SkydiveIntent.Cancel },
            "Tanglish cancel pending action");

        var waTanglish = SkydiveParser.Parse("Vidya ku whatsapp anuppu naanum varen da", false, false);
        Check(waTanglish is { Intent: SkydiveIntent.WhatsAppSend, Recipient: "Vidya", Body: "naanum varen da", RequiresConfirmation: true },
            "Tanglish WhatsApp send preserves message body and confirmation");

        Check(SkydiveParser.Parse("Vidya ku chat open pannu", false, false) is { Intent: SkydiveIntent.WhatsAppOpen, Recipient: "Vidya" },
            "Tanglish open WhatsApp chat");
        Check(SkydiveParser.Parse("email paaru", false, false) is { Intent: SkydiveIntent.EmailRead }, "Tanglish email read");
        Check(SkydiveParser.Parse("calendar paaru", false, false) is { Intent: SkydiveIntent.CalendarRead }, "Tanglish calendar read");
        Check(SkydiveParser.Parse("enna error ithu", false, false) is { Intent: SkydiveIntent.ExplainScreen }, "Tanglish screen question");
        Check(SkydiveParser.Parse("Next button click pannu", false, false) is { Intent: SkydiveIntent.ClickTarget, Target: "Next" }, "Tanglish click");
        Check(SkydiveParser.Parse("keezha scroll pannu", false, false) is { Intent: SkydiveIntent.Scroll, Amount: < 0 }, "Tanglish scroll down");
        Check(SkydiveParser.Parse("mela po", false, false) is { Intent: SkydiveIntent.Scroll, Amount: > 0 }, "Tanglish scroll up");
        Check(SkydiveParser.Parse("type pannu vanakkam da", false, false) is { Intent: SkydiveIntent.TypeText, Text: "vanakkam da" }, "Tanglish type");
        Check(SkydiveParser.Parse("pattu podu", true, false) is { Intent: SkydiveIntent.TypeText, Text: "pattu podu" },
            "dictation mode keeps typing instead of running commands");
        Check(SkydiveParser.Parse("typing niruthu", true, false) is { Intent: SkydiveIntent.StopDictation },
            "Tanglish stop dictation");

        // 4. App, Chrome profile, and WhatsApp phonetic contact resolution
        Check(AppCatalog.NormalizeAppAlias("this Spotify") == "Spotify", "strip this before Spotify");
        Check(AppCatalog.NormalizeAppAlias("indha chrome") == "Chrome", "strip Tanglish article before Chrome");

        var chromeSnap = new ScreenSnapshot(100, "chrome", "Who's using Chrome?", false, new Rectangle(0, 0, 1000, 700),
            [
                new ScreenTarget("Open Santhosh profile", "Button", new Rectangle(120, 200, 140, 140), "UIA"),
                new ScreenTarget("Open Vidya Dharnis profile", "Button", new Rectangle(300, 200, 140, 140), "UIA"),
                new ScreenTarget("Guest mode", "Button", new Rectangle(480, 200, 140, 140), "UIA")
            ], "", []);
        Check(SkydiveOrchestrator.FindChromeProfileTarget(chromeSnap, "Santos")?.Label == "Open Santhosh profile",
            "phonetic Chrome profile Santos -> Santhosh");
        Check(SkydiveOrchestrator.FindChromeProfileTarget(chromeSnap, "Bithya Dharmis")?.Label == "Open Vidya Dharnis profile",
            "phonetic Chrome profile Bithya Dharmis -> Vidya Dharnis");

        var contacts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Vidya Dharnis"] = "+919876543210",
            ["Santhosh"] = "+919811112222"
        };
        var waMatches = WhatsAppBridge.FindRecipients("Bithya", contacts);
        Check(waMatches.Count == 1 && waMatches[0].DisplayName == "Vidya Dharnis", "phonetic contact match Bithya -> Vidya Dharnis");

        // 5. VAD speech gain clarity normalization on quiet laptop mic speech
        var vad = new VadSegmenter(sampleRate: 16_000, preRollFrames: 8, endSilenceMs: 400, focusMode: 1);
        var silence = new short[640];
        for (int i = 0; i < 4; i++) vad.Accept(silence);
        var quietVoice = new short[640];
        for (int i = 0; i < quietVoice.Length; i++)
            quietVoice[i] = (short)(1500 * Math.Sin(2.0 * Math.PI * 1100.0 * i / 16000.0)); // ~0.032 RMS quiet voice (-30 dBFS)
        VadState state = VadState.Silent;
        for (int f = 0; f < 10; f++) state = vad.Accept(quietVoice);
        Check(state == VadState.Speaking, "quiet speech accepted above floor");
        for (int s = 0; s < 12; s++) state = vad.Accept(silence);
        Check(state == VadState.Completed, "trailing silence completes utterance");
        float[] normalized = vad.TakeFloat32();
        float rms = MathF.Sqrt(normalized.Select(x => x * x).Average());
        float peak = normalized.Max(MathF.Abs);
        Check(rms >= 0.06f && peak <= 0.96f, $"quiet speech amplified cleanly without clipping (rms={rms:F3}, peak={peak:F3})");

        // 6. Whisper prompt bias & model options
        string prompt = WhisperSpeechEngine.BuildContextPrompt(contacts, ["Vidya Dharnis"]);
        Check(prompt.Contains("pattu", StringComparison.OrdinalIgnoreCase) &&
              prompt.Contains("Santhosh", StringComparison.OrdinalIgnoreCase),
            "Whisper prompt includes Tamil command cues and contacts");
        Check(WhisperSpeechEngine.IsEnglishOnlyModel("ggml-base.en-q5_1.bin") &&
              !WhisperSpeechEngine.IsEnglishOnlyModel("ggml-base-q5_1.bin"),
            "detect multilingual vs English-only Whisper model");

        // 7. Mixed-DPI negative-origin coordinate mapping, snapshot freshness, multi-step parsing & planner intents
        var mapped = OverlayWindow.MapTargetToCanvas(
            new Rectangle(-1360, 300, 150, 45),
            new Rectangle(-2560, 0, 2560, 1440),
            dpiScaleX: 1.5, dpiScaleY: 1.5);
        Check(Math.Abs(mapped.X - 800.0) < 0.01 && Math.Abs(mapped.Y - 200.0) < 0.01 &&
              Math.Abs(mapped.Width - 100.0) < 0.01 && Math.Abs(mapped.Height - 30.0) < 0.01,
            "mixed-DPI negative monitor origin maps cleanly to canvas DIUs");

        var freshSnap = new ScreenSnapshot(1, "Notepad", "Untitled", false, new Rectangle(0, 0, 800, 600), [], "", [], DateTimeOffset.UtcNow);
        var staleSnap = freshSnap with { CapturedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3) };
        Check(UiInspector.IsFresh(freshSnap) && !UiInspector.IsFresh(staleSnap), "screen snapshot freshness rejects >1.5s frames");

        var multi = SkydiveParser.TryParseMultiStep("open Notepad, write Leave Letter and save it", false, false);
        Check(multi is { Count: 3 } &&
              multi[0] is { Intent: SkydiveIntent.OpenApp, Target: "Notepad" } &&
              multi[1] is { Intent: SkydiveIntent.TypeText, Text: "Leave Letter" } &&
              multi[2] is { Intent: SkydiveIntent.KeyAction, Target: "save" },
            "multi-step deterministic parsing for Open Notepad, write text, and save");
        Check(SkydiveParser.TryParseMultiStep("message Sam saying hi and see you soon", false, false) == null,
            "outbound WhatsApp message keeps 'and' inside message body");
        Check(SkydiveParser.TryParseMultiStep("play Kanamma and Munbe Vaa", false, false) == null,
            "song phrase keeps 'and' inside title");

        Check(SkydivePlanner.ParseModelJson("""{"intent":"media_next"}""") is { Intent: SkydiveIntent.KeyAction, Target: "media_next" },
            "planner parses media_next");
        Check(SkydivePlanner.ParseModelJson("""{"intent":"volume_down"}""") is { Intent: SkydiveIntent.KeyAction, Target: "volume_down" },
            "planner parses volume_down");
        Check(SkydivePlanner.ParseModelJson("""{"intent":"switch_profile","text":"Santhosh"}""") is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Santhosh" },
            "planner parses Chrome profile switch");
        Check(SkydivePlanner.ParseModelJson("""{"intent":"play_spotify","text":"Kanamma"}""") is { Intent: SkydiveIntent.PlaySpotify, Text: "Kanamma" },
            "planner parses Spotify play intent");
        Check(SkydivePlanner.ParseModelJson("""{"intent":"key_action","target":"format_c"}""") == null,
            "planner rejects unapproved key targets");

        var plannedSteps = SkydivePlanner.ParseModelSteps("""{"steps":[{"intent":"open_app","target":"Notepad"},{"intent":"type_text","text":"Hi"},{"intent":"key_action","target":"save"}]}""");
        Check(plannedSteps is { Count: 3 } &&
              plannedSteps[0] is { Intent: SkydiveIntent.OpenApp, Target: "Notepad" } &&
              plannedSteps[2] is { Intent: SkydiveIntent.KeyAction, Target: "save" },
            "planner parses bounded multi-step plan");
        Check(SkydivePlanner.ParseModelSteps("""{"steps":[{"intent":"chat","reply":"1"},{"intent":"chat","reply":"2"},{"intent":"chat","reply":"3"},{"intent":"chat","reply":"4"},{"intent":"chat","reply":"5"},{"intent":"chat","reply":"6"}]}""") == null,
            "planner rejects multi-step plans above MaxSteps");

        Console.WriteLine("PASS Skydive Tamil slang, phonetic matching, VAD speech normalization, and model options");
    }
}
