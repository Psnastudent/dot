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
        Check(SkydivePlanner.ParseModelJson("""{"intent":"chat","reply":""}""") == null,
            "empty chat JSON returns null instead of silent swallow");

        // 8. Real-world failing Chrome profile variants, Local State JSON parsing, and BUADive-style Guide/VisualSettler
        var realPickerSnap = new ScreenSnapshot(200, "chrome", "Who's using Chrome?", false, new Rectangle(0, 0, 1280, 720),
            [
                new ScreenTarget("Open psnacet.edu.in profile", "Button", new Rectangle(40, 200, 120, 140), "UIA"),
                new ScreenTarget("Open rafiq profile", "Button", new Rectangle(180, 200, 120, 140), "UIA"),
                new ScreenTarget("Open Santhosh profile", "Button", new Rectangle(320, 200, 120, 140), "UIA"),
                new ScreenTarget("Open Vengata profile", "Button", new Rectangle(460, 200, 120, 140), "UIA"),
                new ScreenTarget("Guest mode", "Button", new Rectangle(600, 200, 120, 140), "UIA")
            ], "", []);

        foreach (string phrase in new[] { "Santos Profile", "open santhose accounnt", "wapan santos profiling krumm.", "open santhosh kumar profile", "Santhosh account open pannu" })
        {
            var act = SkydiveParser.Parse(phrase, false, false);
            Check(act is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome" } &&
                  SkydiveOrchestrator.FindChromeProfileTarget(realPickerSnap, act.Text)?.Label == "Open Santhosh profile",
                "resolves Chrome profile command: " + phrase);
        }
        Check(SkydiveOrchestrator.FindChromeProfileTarget(realPickerSnap, "Santos Pair")?.Label == "Open Santhosh profile",
            "strips filler 'Pair' cleanly to match Santhosh");
        Check(SkydiveParser.Parse("How do I close my account?", false, false)?.Intent != SkydiveIntent.SignInHelper,
            "question about account does not hijack Chrome profile switcher");

        var localStateTmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dot-local-state-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            System.IO.File.WriteAllText(localStateTmp,
                """{"profile":{"info_cache":{"Default":{"name":"psnacet.edu.in"},"Profile 1":{"name":"Santhosh"},"../evil":{"name":"Malicious"}}}}""");
            var loadedProfiles = ChromeProfiles.LoadProfiles(localStateTmp);
            Check(loadedProfiles.Count == 2 &&
                  ChromeProfiles.ResolveProfile("santhosh kumar", localStateTmp) is { DirectoryName: "Profile 1", DisplayName: "Santhosh" },
                "Chrome Local State loads only safe directories and resolves Santhosh");
        }
        finally
        {
            if (System.IO.File.Exists(localStateTmp)) System.IO.File.Delete(localStateTmp);
        }

        // Duplicate Chrome profile cards and Local State ties must stay distinguishable by number and card target
        var dupPickerSnap = new ScreenSnapshot(201, "chrome", "Who's using Chrome?", false, new Rectangle(0, 0, 1280, 720),
            [
                new ScreenTarget("Open psnacet.edu.in profile", "Button", new Rectangle(40, 200, 120, 140), "UIA"),
                new ScreenTarget("Open psnacet.edu.in profile", "Button", new Rectangle(180, 200, 120, 140), "UIA"),
                new ScreenTarget("Open rafiq profile", "Button", new Rectangle(320, 200, 120, 140), "UIA"),
                new ScreenTarget("Open Santhosh profile", "Button", new Rectangle(460, 200, 120, 140), "UIA"),
                new ScreenTarget("Open Santhosh profile", "Button", new Rectangle(462, 201, 120, 140), "UIA"), // overlapping UIA wrapper node
                new ScreenTarget("Open Santhosh profile", "Button", new Rectangle(600, 200, 120, 140), "UIA"),
                new ScreenTarget("Open Vengata profile", "Button", new Rectangle(740, 200, 120, 140), "UIA"),
                new ScreenTarget("Guest mode", "Button", new Rectangle(880, 200, 120, 140), "UIA")
            ], "", []);
        var dedupedProfiles = SkydiveOrchestrator.GetChromeProfileTargets(dupPickerSnap);
        var santhoshMatches = SkydiveOrchestrator.FindChromeProfileTargets(dupPickerSnap, "Santhosh");
        var numberedAll = SkydiveOrchestrator.FormatNumberedChromeProfiles(dedupedProfiles.Select(p => SkydiveOrchestrator.StripProfileLabel(p.Label)).ToArray());
        var resolvedCard2 = SkydiveOrchestrator.ResolveLiveChromeCardTarget(dupPickerSnap, santhoshMatches, 1);
        Check(dedupedProfiles.Count == 7 &&
              SkydiveOrchestrator.FindChromeProfileTarget(dupPickerSnap, "Santhosh") == null &&
              santhoshMatches.Count == 2 &&
              numberedAll is [
                  "1. psnacet.edu.in (#1)",
                  "2. psnacet.edu.in (#2)",
                  "3. rafiq",
                  "4. Santhosh (#1)",
                  "5. Santhosh (#2)",
                  "6. Vengata",
                  "7. Guest mode"
              ] &&
              resolvedCard2?.Bounds.X == 600,
            "duplicate Chrome profile cards stay deduplicated, numbered 1-to-1, and target exact card index");

        var dupLocalState = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dot-local-dup-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            System.IO.File.WriteAllText(dupLocalState,
                """{"profile":{"info_cache":{"Profile 3":{"name":"Santhosh"},"Profile 9":{"name":"Santhosh"},"Profile 15":{"name":"rafiq"}}}}""");
            var dupMatches = ChromeProfiles.FindMatchingProfiles("Santhosh", dupLocalState);
            Check(ChromeProfiles.ResolveProfile("Santhosh", dupLocalState) == null &&
                  dupMatches.Count == 2 &&
                  dupMatches[0].DirectoryName == "Profile 3" &&
                  dupMatches[1].DirectoryName == "Profile 9" &&
                  ChromeProfiles.ResolveProfile("rafiq", dupLocalState) is { DirectoryName: "Profile 15" },
                "Chrome Local State exposes tied duplicate profiles cleanly while keeping unique resolution strict");
        }
        finally
        {
            if (System.IO.File.Exists(dupLocalState)) System.IO.File.Delete(dupLocalState);
        }

        Check(SkydiveParser.Parse("Show me where Save is", false, false) is { Intent: SkydiveIntent.HighlightTarget, Target: "Save" } &&
              SkydiveParser.Parse("Where is payment due written?", false, false) is { Intent: SkydiveIntent.HighlightTarget, Target: "payment due" } &&
              SkydiveParser.Parse("Where do I click?", false, false) is { Intent: SkydiveIntent.HighlightTarget, Target: "" } &&
              SkydiveParser.Parse("Settings enga irukku", false, false) is { Intent: SkydiveIntent.HighlightTarget, Target: "Settings" },
            "BUADive-style guide mode highlights target without clicking");

        var g1 = new byte[64 * 36];
        var g2 = new byte[64 * 36];
        Array.Fill(g2, (byte)80);
        Check(VisualSettler.GridChangeRatio(g1, g1) == 0.0 && VisualSettler.GridChangeRatio(g1, g2) == 1.0,
            "visual pixel-grid settle comparator detects static vs changed regions");

        // 9. BUADive-inspired ContextSpeechCorrector, non-poisoning frame-0 VAD & dead-tail trim, 96x54 Sobel settle, clock-filtering verify, and FindFiles
        Check(SkydiveContextCorrector.Correct("uh, open? crumb", ["Santhosh", "Chrome"]) == "open Chrome" &&
              SkydiveContextCorrector.Correct("openChrome", ["Chrome"]) == "open Chrome" &&
              SkydiveContextCorrector.Correct("scrawl down") == "scroll down" &&
              SkydiveContextCorrector.Correct("open santos", ["Santhosh"]) == "open Santhosh" &&
              SkydiveContextCorrector.Correct("message Sam saying open crumb later", ["Chrome"]) == "message Sam saying open crumb later" &&
              SkydiveContextCorrector.Correct("type \"calci\" now") == "type \"calci\" now" &&
              SkydiveContextCorrector.Correct("my password is crumb") == "my password is crumb",
            "ContextSpeechCorrector repairs commands while protecting dictated/quoted payloads & credentials");

        var frame0Vad = new VadSegmenter(sampleRate: 16_000, preRollFrames: 8, endSilenceMs: 600, focusMode: 1, adaptive: false);
        var speechBurst = new short[640];
        for (int i = 0; i < speechBurst.Length; i++)
            speechBurst[i] = (short)(5000 * Math.Sin(2.0 * Math.PI * 1000.0 * i / 16000.0));
        var silenceBurst = new short[640];
        VadState fst = VadState.Silent;
        for (int f = 0; f < 6; f++) fst = frame0Vad.Accept(speechBurst);
        Check(fst == VadState.Speaking, "immediate speech on frame 0 is never poisoned into noise calibration");
        for (int s = 0; s < 25 && fst != VadState.Completed; s++) fst = frame0Vad.Accept(silenceBurst);
        Check(fst == VadState.Completed, "frame-0 speech completes after trailing silence");
        float[] trimmed = frame0Vad.TakeFloat32();
        Check(trimmed.Length < (6 + 15) * 640 && trimmed.Length >= 6 * 640,
            $"dead trailing silence trimmed without clipping speech (len={trimmed.Length})");

        var sBase = new VisualSample(new byte[VisualSettler.SampleW * VisualSettler.SampleH],
            new byte[VisualSettler.SampleW * VisualSettler.SampleH], VisualSettler.SampleW, VisualSettler.SampleH);
        var sShiftLuma = (byte[])sBase.Luma.Clone();
        for (int i = 0; i < sShiftLuma.Length; i += 2) sShiftLuma[i] = 180;
        var sChanged = new VisualSample(sShiftLuma, VisualSettler.ComputeEdges(sShiftLuma, VisualSettler.SampleW, VisualSettler.SampleH),
            VisualSettler.SampleW, VisualSettler.SampleH);
        Check(VisualSettler.Compare(sBase, sBase).IsSettled && VisualSettler.Compare(sBase, sChanged).IsVisualChange,
            "96x54 Sobel/tile comparator distinguishes settled vs changed visual frames");

        Check(VisualSettler.IsClockLikeText("12:34") && VisualSettler.IsClockLikeText("04:19 / 12:00") &&
              !VisualSettler.IsClockLikeText("Error 404"),
            "clock filter ignores timers but keeps real UI text");

        var snapBase = new ScreenSnapshot(10, "app", "Player", false, new Rectangle(0, 0, 400, 300),
            [new ScreenTarget("01:23", "Text", new Rectangle(10, 10, 40, 20), "UIA"),
             new ScreenTarget("Pause", "Button", new Rectangle(60, 10, 60, 30), "UIA")], "", []);
        var snapClockTick = snapBase with { Controls = [snapBase.Controls[0] with { Label = "01:24" }, snapBase.Controls[1]] };
        var snapRealPlay = snapBase with { Controls = [snapBase.Controls[0], snapBase.Controls[1] with { Label = "Play" }] };
        Check(!VisualSettler.HasMeaningfulUiChange(snapBase, snapClockTick) &&
              VisualSettler.HasMeaningfulUiChange(snapBase, snapRealPlay) &&
              VisualSettler.VerifyStepOutcome(new SkydiveAction(SkydiveIntent.ClickTarget, "Pause"), snapBase, snapRealPlay, default).Status == StepVerificationStatus.Verified,
            "UIA settle verification ignores ticking clocks and confirms real UI state transitions");

        Check(SkydiveParser.Parse("find report in downloads", false, false) is { Intent: SkydiveIntent.FindFiles, Target: "Downloads", Text: "report" } &&
              SkydiveParser.Parse("find budget file", false, false) is { Intent: SkydiveIntent.FindFiles, Target: "All", Text: "budget" } &&
              SkydiveParser.Parse("find invoice on my pc", false, false) is { Intent: SkydiveIntent.FindFiles, Target: "All", Text: "invoice" } &&
              SkydiveParser.Parse("documents la budget thedu", false, false) is { Intent: SkydiveIntent.FindFiles, Target: "Documents", Text: "budget" } &&
              SkydiveParser.Parse("bookmyshow chrome la search pannu", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "bookmyshow", Provider: "Chrome" } &&
              SkydiveParser.Parse("leo trailer youtube la thedu", false, false) is { Intent: SkydiveIntent.WebSearch, Target: "YouTube", Text: "leo trailer" } &&
              SkydiveParser.Parse("Patu Nerothu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" } &&
              SkydiveParser.Parse("பாட்டினிருத்து.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" } &&
              SkydiveParser.Parse("பாட்டி நிருத்து.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" } &&
              SkydiveParser.Parse("பாட்டுபோடு.", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" } &&
              SkydiveParser.Parse("குறும் திரை.", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Chrome" },
            "FindFiles and measured Tamil/Tanglish ASR variants resolve accurately");

        Check(SkydiveParser.Parse("close Calculator", false, false) is { Intent: SkydiveIntent.CloseApp, Target: "Calculator" } &&
              SkydiveParser.Parse("close the Calculator window", false, false) is { Intent: SkydiveIntent.CloseApp, Target: "Calculator" } &&
              SkydiveParser.Parse("close the window", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "close_window" } &&
              SkydiveParser.Parse("close the news tab", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "news", Provider: "" } &&
              SkydiveParser.Parse("close the news tab in Chrome", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "news", Provider: "Chrome" } &&
              SkydiveParser.Parse("news tab close pannu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "news" } &&
              SkydiveParser.Parse("tab close pannu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "" } &&
              SkydivePlanner.ParseModelJson("""{"intent":"close_app","target":"the Calculator window"}""") is { Intent: SkydiveIntent.CloseApp, Target: "Calculator" } &&
              SkydivePlanner.ParseModelJson("""{"intent":"close_app","target":"news tab"}""") is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "news" },
            "window close vs named/Tanglish browser tab close phrasings stay cleanly separated");

        // Conversational Tanglish suite + ordinals + session context binding
        Check(SkydiveOrchestrator.ChoiceIndex("Third account") == 2 &&
              SkydiveOrchestrator.ChoiceIndex("3rd account") == 2 &&
              SkydiveOrchestrator.ChoiceIndex("Number three") == 2 &&
              SkydiveOrchestrator.ChoiceIndex("The second one") == 1 &&
              SkydiveOrchestrator.ChoiceIndex("The second result") == -1,
            "ChoiceIndex maps natural ordinal account selections accurately");

        var multiNotepadType = SkydiveParser.TryParseMultiStep("Notepad la type pannu AliSharjeell/BUADive", false, false);
        Check(SkydiveParser.Parse("Chrome open pannu", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Chrome" } &&
              SkydiveParser.Parse("BookMyShow search pannu", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "BookMyShow" } &&
              SkydiveParser.Parse("Third account ah open pannu", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Third" } &&
              SkydiveParser.Parse("Intha tab ah close pannu", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "" } &&
              SkydiveParser.Parse("Konjam keela scroll pannu", false, false) is { Intent: SkydiveIntent.Scroll, Amount: < 0 } &&
              SkydiveParser.Parse("Notepad la type pannu", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Notepad" } &&
              multiNotepadType is [{ Intent: SkydiveIntent.SwitchWindow, Target: "Notepad" }, { Intent: SkydiveIntent.TypeText, Text: "AliSharjeell/BUADive" }],
            "natural Tanglish commands preserve case/payloads and parse intended desktop actions");

        var session = new SkydiveSessionContext();
        session.SetSelectedChromeProfile(new ChromeProfileInfo("Profile 9", "Santhosh"), 0);
        Check(session.ResolveImpliedBrowser("") == "Chrome" &&
              session.Snapshot().SelectedChromeProfile?.DirectoryName == "Profile 9",
            "session context preserves selected Chrome profile identity across turns");
        session.SetActiveApplication("Microsoft Edge");
        Check(session.Snapshot().SelectedChromeProfile == null && session.ResolveImpliedBrowser("") == "Microsoft Edge",
            "switching browser clears stale Chrome profile binding cleanly");

        Check(SkydivePlanner.ParseModelJson("""{"intent":"open_url","target":"github.com","provider":"Chrome"}""") is { Intent: SkydiveIntent.OpenUrl, Target: "https://github.com/", Provider: "Chrome" } &&
              SkydivePlanner.ParseModelJson("""{"intent":"browser_control","target":"open_result"}""") is { Intent: SkydiveIntent.BrowserControl, Target: "open_result", Amount: 1 } &&
              SkydivePlanner.ParseModelJson("""{"intent":"window_control","target":"minimize","text":"Chrome"}""") is { Intent: SkydiveIntent.WindowControl, Target: "minimize", Text: "Chrome" } &&
              SkydivePlanner.ParseModelJson("""{"intent":"paint_draw","target":"house","provider":"Paint"}""") is { Intent: SkydiveIntent.PaintDraw, Target: "house", Provider: "Paint" } &&
              SkydiveParser.Parse("cancel pannu", false, false) is { Intent: SkydiveIntent.Cancel } &&
              SkydiveParser.Parse("vendam", false, false) is { Intent: SkydiveIntent.Cancel } &&
              SkydiveParser.Parse("veedu varai", false, false) is { Intent: SkydiveIntent.PaintDraw, Target: "house" },
            "Stage 2 planner allowlist accepts validated browser, URL, window, and paint_draw controls alongside Tanglish cancel/draw");

        Console.WriteLine("PASS Skydive Tamil slang, phonetic matching, VAD speech normalization, and model options");
    }
}
