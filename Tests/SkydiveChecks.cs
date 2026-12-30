using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dot;
using Dot.Google;
using Dot.Online;
using Dot.Skydive;

internal static class SkydiveChecks
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Skydive check failed: " + label);
    }

    internal static void Run()
    {
        var defaults = new SkydiveSettings();
        Check(!defaults.Enabled, "Skydive starts opt-in disabled");
        Check(defaults.SpeakReplies, "Skydive speaks replies by default when used");
        Check(defaults.ConfirmExternalActions, "external sends confirm by default");
        Check(defaults.AllowDesktopControl, "desktop control enabled inside Skydive");
        Check(!defaults.ContinuousMode, "continuous mode off by default");
        Check(defaults.SpeechRate == 0, "default speech rate");
        Check(defaults.VoiceFocus == 1, "default voice focus filters background noise");
        Check(defaults.WhisperModelName == "ggml-base.en-q5_1.bin", "i3-compatible quantized Whisper model default");

        defaults.SpeechRate = 99;
        defaults.VoiceFocus = 99;
        defaults.WhisperModelName = "../evil.bin";
        defaults.Contacts["  Mom "] = " +91 98765-43210 ";
        defaults.Normalize();
        Check(defaults.SpeechRate == 10, "clamp speech rate upper bound");
        Check(defaults.VoiceFocus == 2, "clamp voice focus upper bound");
        Check(defaults.WhisperModelName == "ggml-base.en-q5_1.bin", "reject invalid model filename");
        Check(defaults.Contacts["Mom"] == "+91 98765-43210", "trimmed contact key and value");

        var temp = Directory.CreateTempSubdirectory("DotSkydivePrefs");
        try
        {
            var secrets = new FakeSecretStore();
            var prefs = Preferences.Load(temp.FullName, secrets);
            Check(prefs.Skydive != null, "Preferences always initializes Skydive");
            prefs.Skydive!.Enabled = true;
            prefs.Skydive.Contacts["mom"] = "+919999999999";
            prefs.Skydive.NameCorrections["  Anna  Ya "] = "Ananyasri";
            prefs.Skydive.NameCorrections["unsafe"] = "select all; send";
            prefs.Save(temp.FullName);
            var reloaded = Preferences.Load(temp.FullName, secrets);
            Check(reloaded.Skydive.Enabled, "Skydive persisted");
            Check(reloaded.Skydive.Contacts["mom"] == "+919999999999", "Skydive contact persisted");
            var names = reloaded.Skydive;
            Check(names.NameCorrections.Count == 1 && names.CorrectName("anna, ya.") == "Ananyasri",
                "manually taught spelling persists, rejects command punctuation");
            var draft = SkydiveParser.Parse("Message Anna Ya saying Anna Ya", false, false)!;
            Check(names.CorrectAction(draft) is { Recipient: "Ananyasri", Body: "Anna Ya" },
                "name corrections affect the recipient only");
            Check(names.CorrectAction(SkydiveParser.Parse("open Anna Ya profile", false, false)!).Text == "Ananyasri",
                "correction targets Chrome profile name");
            Check(names.CorrectAction(SkydiveParser.Parse("type Anna Ya", false, false)!).Text == "Anna Ya",
                "typed content is never rewritten");
            Check(names.CorrectName("Anna Ya Junior") == "Anna Ya Junior", "no partial substitutions");
            var hints = WhisperSpeechEngine.BuildContextPrompt(names.Contacts, names.NameCorrections.Values);
            Check(hints.Contains("Ananyasri") && !hints.Contains("Anna") && !hints.Contains("999999"),
                "only the corrected spelling, never the phone or mistaken text, goes to Whisper");
            var busyBook = new Dictionary<string, string> { ["+15550123"] = "not a name", ["alex@example.test"] = "email" };
            foreach (var name in new[] { "Alice", "Kate", "Jim", "Vikram", "John", "Daniel", "Mary", "Sneha" })
                busyBook[name + " From University"] = "+15550123";
            string busyHints = WhisperSpeechEngine.BuildContextPrompt(busyBook, names.NameCorrections.Values);
            Check(busyHints.Length <= 260 && busyHints.Contains("Ananyasri") && !busyHints.Contains("1555") && !busyHints.Contains('@'),
                "prioritize taught names and avoid numbers or emails in a full vocabulary");
        }
        finally
        {
            temp.Delete(true);
        }

        Console.WriteLine("PASS Skydive settings and encrypted preferences persistence");

        RunSpeechTests();
    }

    static void RunSpeechTests()
    {
        var vad = new VadSegmenter(sampleRate: 16000);
        short[] silenceFrame = new short[640]; // 40ms at 16kHz
        for (int i = 0; i < 30; i++)
            Check(vad.Accept(silenceFrame) == VadState.Silent, "pure silence stays silent");
        Check(vad.TakeFloat32().Length == 0, "no utterance extracted from silence");

        short[] toneFrame = new short[640];
        for (int i = 0; i < toneFrame.Length; i++)
            toneFrame[i] = (short)(8000 * Math.Sin(2 * Math.PI * 800 * i / 16000.0));

        // Calibrate on 80Hz fan rumble (0.04 amplitude) — low-frequency hum must NOT trigger speech
        short[] fanFrame = new short[640];
        for (int i = 0; i < fanFrame.Length; i++)
            fanFrame[i] = (short)(1600 * Math.Sin(2 * Math.PI * 80 * i / 16000.0));
        var noiseVad = new VadSegmenter(sampleRate: 16000, focusMode: 1);
        for (int i = 0; i < 30; i++)
            Check(noiseVad.Accept(fanFrame) == VadState.Silent, "low-frequency 80Hz fan hum stays rejected");

        // Single 40ms transient tap must not trigger speech
        Check(noiseVad.Accept(toneFrame) == VadState.Silent, "single 40ms transient click stays silent");
        Check(noiseVad.Accept(silenceFrame) == VadState.Silent, "resets after transient");

        // Feed leading silence (calibration + pre-roll), 480ms voice-band speech, then 1000ms trailing silence -> Completed
        for (int i = 0; i < 10; i++) vad.Accept(silenceFrame);
        bool sawSpeaking = false;
        for (int i = 0; i < 12; i++)
        {
            if (vad.Accept(toneFrame) == VadState.Speaking) sawSpeaking = true;
        }
        Check(sawSpeaking, "speech onset detected");

        VadState last = VadState.Speaking;
        for (int i = 0; i < 30 && last != VadState.Completed; i++)
            last = vad.Accept(silenceFrame);
        Check(last == VadState.Completed, "trailing silence completes utterance");

        float[] audio = vad.TakeFloat32();
        Check(audio.Length >= 640 * 12, "utterance retains pre-roll and speech samples");

        Check(WhisperSpeechEngine.IsLikelyNoiseHallucination("Thank you.", 0.35f, 0.7f), "rejects low-confidence Whisper noise hallucination");
        Check(!WhisperSpeechEngine.IsLikelyNoiseHallucination("open chrome", 0.85f, 0.05f), "keeps confident real speech command");

        var missingPath = Path.Combine(Path.GetTempPath(), "missing-whisper-" + Guid.NewGuid().ToString("N") + ".bin");
        using var missingEngine = new WhisperSpeechEngine(missingPath);
        Check(!missingEngine.IsModelReady, "missing model reported cleanly");
        bool threwExpected = false;
        try
        {
            missingEngine.TranscribeAsync(audio, null, default).GetAwaiter().GetResult();
        }
        catch (InvalidOperationException)
        {
            threwExpected = true;
        }
        Check(threwExpected, "missing model throws user-facing InvalidOperationException");

        const string wavPath = @"D:\wt\Dot\.build\wake\test.wav";
        string modelPath = WhisperSpeechEngine.ResolveModelPath(SkydiveSettings.DefaultWhisperModel);
        if (File.Exists(wavPath) && WhisperSpeechEngine.IsValidModelFile(modelPath))
        {
            using var reader = new NAudio.Wave.WaveFileReader(wavPath);
            var pcm = new byte[reader.Length];
            reader.ReadExactly(pcm);
            var floats = new float[pcm.Length / 2];
            for (int i = 0; i < floats.Length; i++)
                floats[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
            using var liveWhisper = new WhisperSpeechEngine(modelPath);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string text = liveWhisper.TranscribeAsync(floats, null, default).GetAwaiter().GetResult();
            sw.Stop();
            Check((text.Contains("one", StringComparison.OrdinalIgnoreCase) || text.Contains("1")) &&
                  (text.Contains("zero", StringComparison.OrdinalIgnoreCase) || text.Contains("0")),
                "Whisper transcribed real audio sample, got: [" + text + "]");
            Console.WriteLine($"PASS Whisper base.en-q5_1 real audio transcription ({sw.ElapsedMilliseconds} ms): {text}");
        }

        Console.WriteLine("PASS Skydive VAD segmentation and Whisper engine model checks");

        RunSpeakerTests();
    }

    static void RunSpeakerTests()
    {
        Check(SkydiveSpeaker.CleanForSpeech("   ") == "", "blank text stays silent");
        Check(SkydiveSpeaker.CleanForSpeech("**Hello** `world`!") == "Hello world!", "strips markdown emphasis and inline code");
        string codeText = "Here is a fix:\n```csharp\nConsole.WriteLine(1);\n```\nDone.";
        string cleanedCode = SkydiveSpeaker.CleanForSpeech(codeText);
        Check(!cleanedCode.Contains("Console.WriteLine") && cleanedCode.Contains("code shown on screen"), "replaces fenced code blocks for speech");
        string urlText = "Check https://example.com/some/very/long/path?x=1 now.";
        Check(SkydiveSpeaker.CleanForSpeech(urlText) == "Check the link now.", "replaces raw URL for speech");

        string spokenPayload = "";
        int events = 0;
        using var speaker = new SkydiveSpeaker((text, _, _, ct) =>
        {
            spokenPayload = text;
            return System.Threading.Tasks.Task.CompletedTask;
        });
        speaker.SpeakingChanged += _ => events++;
        speaker.SpeakAsync("**Hi** there", null, 0, default).GetAwaiter().GetResult();
        Check(spokenPayload == "Hi there" && !speaker.IsSpeaking && events >= 2, "speaker cleans text and toggles state");
        Check(SkydiveSpeaker.InstalledVoices().Count > 0, "at least one Windows voice available");
        Console.WriteLine("PASS Skydive speech normalization, voices and playback state");

        RunDesktopControlTests();
    }

    static void RunDesktopControlTests()
    {
        SkydiveAppMatchChecks.Run();
        var snap = new ScreenSnapshot(
            WindowHandle: 123,
            ProcessName: "chrome",
            WindowTitle: "Gmail - Google Chrome",
            IsSensitive: false,
            WindowBounds: new System.Drawing.Rectangle(0, 0, 1280, 720),
            Controls:
            [
                new ScreenTarget("Send feedback", "Button", new System.Drawing.Rectangle(20, 20, 100, 30), "UIA"),
                new ScreenTarget("Send", "Button", new System.Drawing.Rectangle(400, 600, 80, 32), "UIA"),
                new ScreenTarget("Message Body", "Edit", new System.Drawing.Rectangle(100, 200, 500, 300), "UIA")
            ],
            OcrText: "Inbox Compose Starred",
            OcrWords:
            [
                new ScreenTarget("Compose", "OCR", new System.Drawing.Rectangle(18, 95, 72, 24), "OCR")
            ]);

        var sendMatch = UiInspector.FindTarget(snap, "Send");
        var duplicate = snap.Controls[1] with { Bounds = new System.Drawing.Rectangle(730, 580, 100, 32) };
        Check(UiInspector.FindActionTarget(snap with { Controls = [snap.Controls[1], duplicate] }, "Send") == null,
            "duplicate controls in different locations cannot be clicked by chance");
        Check(UiInspector.FindActionTarget(snap, "Send") == snap.Controls[1], "exact button outranks Send feedback");
        Check(UiInspector.FindActionTarget(snap, "compose")?.Source == "OCR", "exact unique OCR label supported");
        Check(UiInspector.FindActionTarget(snap with { OcrWords = [snap.OcrWords[0], duplicate with { Label = "Compose", Source = "OCR" }] }, "compose") == null,
            "duplicate OCR words cannot be clicked by chance");
        Check(InputDriver.SameWindow(123, 123) && !InputDriver.SameWindow(123, 234) && !InputDriver.SameWindow(0, 0),
            "focus and point checks require the original live window");
        Check(sendMatch != null && sendMatch.Bounds.X == 400, "exact UIA label beats partial match");
        var ocrMatch = UiInspector.FindTarget(snap, "compose");
        Check(ocrMatch != null && ocrMatch.Source == "OCR" && ocrMatch.Bounds.X == 18, "OCR fallback matches visible word");

        string summary = UiInspector.SummarizeForModel(snap);
        Check(summary.Contains("Gmail") && summary.Contains("Send") && summary.Length <= 1800, "compact UI summary");

        var sensitiveSnap = snap with { IsSensitive = true };
        Check(UiInspector.SummarizeForModel(sensitiveSnap).Contains("blocked"), "sensitive screen hides UI details");
        Check(!InputDriver.IsWindowSafe("keepass", "Passwords - KeePass"), "blocks password managers");
        Check(!InputDriver.IsWindowSafe("chrome", "InPrivate browsing - Microsoft Edge"), "blocks private browsing");
        Check(InputDriver.IsWindowSafe("notepad", "notes.txt - Notepad"), "allows normal apps");

        var packets = InputDriver.BuildUnicodePackets("Hi\n");
        Check(packets.Length == 6, "2 unicode chars (down+up each) plus Return (down+up)");

        foreach (string sample in new[] { "AliSharjeell/BUADive", "tyyybhdjhiahdlihcjzchchi;hcci" })
        {
            var charBatches = InputDriver.BuildUnicodeBatches(sample);
            Check(charBatches.Length == sample.Length, $"one atomic SendInput batch per typed character for {sample}");
            for (int idx = 0; idx < sample.Length; idx++)
            {
                Check(charBatches[idx].Length == 2 &&
                      charBatches[idx][0].Data.Keyboard.Scan == sample[idx] &&
                      charBatches[idx][1].Data.Keyboard.Scan == sample[idx],
                    $"batch {idx} preserves exact character '{sample[idx]}' without VK_PACKET overwrite");
            }
            Check(SkydiveParser.Parse("type " + sample, false, false) is { Intent: SkydiveIntent.TypeText, Text: var parsed } && parsed == sample,
                $"type parser preserves '{sample}' verbatim");
        }
        var surrogateBatches = InputDriver.BuildUnicodeBatches("a😀b");
        Check(surrogateBatches.Length == 3 && surrogateBatches[1].Length == 4,
            "surrogate pair stays grouped in one atomic batch");

        Check(AppCatalog.ResolveWebUrl("youtube.com") == "https://youtube.com/", "upgrades bare domain to https");
        Check(AppCatalog.ResolveWebUrl("https://example.com/path?q=1") == "https://example.com/path?q=1", "preserves valid https path");
        Check(AppCatalog.ResolveWebUrl("javascript:alert(1)") == null, "blocks unsafe URI schemes");
        Check(AppCatalog.ResolveWebUrl(@"file:///C:/Windows/System32/cmd.exe") == null, "blocks file URI");

        var catalog = new AppEntry[]
        {
            new("Antigravity", "shell:AppsFolder\\electron.app.Antigravity", true),
            new("Claude", "shell:AppsFolder\\Claude_pzs8sxrjxfjjc!Claude", true)
        };
        var found = AppCatalog.MatchEntry("antigravity", catalog);
        Check(found != null && found.LaunchTarget.Contains("Antigravity"), "matches discovered Start app");
        // Multi-word OCR match must only join words on the same horizontal line
        var multilineSnap = snap with
        {
            OcrWords =
            [
                new ScreenTarget("New", "OCR", new System.Drawing.Rectangle(10, 10, 40, 20), "OCR"),
                new ScreenTarget("File", "OCR", new System.Drawing.Rectangle(10, 200, 40, 20), "OCR")
            ]
        };
        Check(UiInspector.FindTarget(multilineSnap, "New File") == null, "OCR multi-word ignores vertically separated lines");

        // C4: InputDriver must support real browser verification callback
        Check(!InputDriver.IsWindowSafe("chrome", "Regular Title", () => false), "browser verification failure blocks window");
        Check(InputDriver.IsWindowSafe("chrome", "Regular Title", () => true), "verified regular browser allowed");
        Check(InputDriver.IsSelfOrEmptyTarget(0, Environment.ProcessId), "rejects zero HWND");
        Check(InputDriver.IsSelfOrEmptyTarget(1234, Environment.ProcessId), "rejects Dot own PID");
        Check(InputDriver.IsGlobalMediaKey("media_play_pause") && InputDriver.IsGlobalMediaKey("volume_up") &&
              InputDriver.IsGlobalMediaKey("media_next") && InputDriver.IsGlobalMediaKey("media_prev") &&
              InputDriver.IsGlobalMediaKey("media_pause") && !InputDriver.IsGlobalMediaKey("enter"),
              "media keys run globally without foreground app");
        var mediaPacket = InputDriver.BuildExtendedKeyPacket(InputDriver.VkMediaNextTrack, keyUp: false);
        Check((mediaPacket.Data.Keyboard.Flags & 0x0001u) == 0x0001u, "media packets set KEYEVENTF_EXTENDEDKEY");
        Check(InputDriver.IsShellDesktopClass("Progman") && InputDriver.IsShellDesktopClass("Shell_TrayWnd") &&
              !InputDriver.IsShellDesktopClass("Chrome_WidgetWin_1"), "identifies desktop shell classes to skip in Z-order scan");

        // Fuzzy matching for Whisper song/name spellings ("Kanamma" -> "Play Kannamma by ...")
        var spotifySnap = new ScreenSnapshot(
            WindowHandle: 999,
            ProcessName: "Spotify",
            WindowTitle: "Spotify Free",
            IsSensitive: false,
            WindowBounds: new System.Drawing.Rectangle(0, 0, 1920, 1080),
            Controls:
            [
                new ScreenTarget("Play", "Button", new System.Drawing.Rectangle(945, 915, 45, 45), "UIA"),
                new ScreenTarget("Playlists", "Button", new System.Drawing.Rectangle(300, 120, 80, 30), "UIA"),
                new ScreenTarget("Play Mogathirai - From \"Pizza\" by Santhosh Narayanan, Pradeep Kumar", "Button", new System.Drawing.Rectangle(384, 704, 23, 23), "UIA"),
                new ScreenTarget("Play Kannamma by Pradeep Kumar,Dhee,Ananthu", "Button", new System.Drawing.Rectangle(384, 781, 23, 23), "UIA")
            ],
            OcrText: "Top result Songs Playlists",
            OcrWords: []);
        var kanammaBtn = MediaBridge.FindSpotifyPlayButton(spotifySnap, "Kanamma");
        Check(kanammaBtn != null && kanammaBtn.Label.Contains("Kannamma") && kanammaBtn.Bounds.Y == 781,
            "fuzzy matches Play Kannamma track button over generic Play/Playlists");

        Console.WriteLine("PASS Skydive UIA/OCR target matching, safety checks, input packets and app catalog");

        RunPlannerTests();
    }

    static void RunPlannerTests()
    {
        foreach (string fragment in new[] { "Tooska, Finn.", "Rana Liz.", "with Amy, Davis", "open", "send", "uh..." })
            Check(SkydiveParser.IsUnclearSpeech(fragment), $"retry unparsed voice fragment {fragment}");
        foreach (string question in new[] { "What is RAM?", "Why?", "Explain gravity", "hello", "How are you?", "can you explain neural networks" })
            Check(!SkydiveParser.IsUnclearSpeech(question), $"preserve short question or greeting {question}");
        // Confirmation & cancellation gates (both pending and standalone)
        Check(SkydiveParser.Parse("yes send it", false, true)?.Intent == SkydiveIntent.Confirm, "confirm pending");
        Check(SkydiveParser.Parse("go ahead", false, true)?.Intent == SkydiveIntent.Confirm, "confirm phrase");
        Check(SkydiveParser.Parse("cancel", false, true)?.Intent == SkydiveIntent.Cancel, "cancel pending");
        Check(SkydiveParser.Parse("cancel", false, false)?.Intent == SkydiveIntent.Cancel, "standalone cancel outside pending state");
        Check(SkydiveParser.Parse("never mind", false, false)?.Intent == SkydiveIntent.Cancel &&
              SkydiveParser.Parse("abort", false, false)?.Intent == SkydiveIntent.Cancel,
            "standalone abort and never mind parse to Cancel");
        Check(SkydiveParser.Parse("cancel", true, false) is { Intent: SkydiveIntent.TypeText, Text: "cancel" },
            "dictation mode still types literal cancel");
        Check(SkydiveParser.Parse("stop", false, false)?.Intent == SkydiveIntent.Stop, "global stop");

        // Paint launching & multi-step drawing checks
        var paintHousePlan = SkydiveParser.TryParseMultiStep("open paint and draw a house", false, false);
        Check(paintHousePlan is [{ Intent: SkydiveIntent.OpenApp, Target: "Paint" }, { Intent: SkydiveIntent.PaintDraw, Target: "house" }],
            "open paint and draw a house splits cleanly into OpenApp(Paint) + PaintDraw(house)");
        Check(SkydiveParser.Parse("draw a circle around Settings", false, false) is { Intent: SkydiveIntent.ScreenAnnotate, Target: "circle", Text: "Settings" } &&
              SkydiveParser.Parse("draw a house in paint", false, false) is { Intent: SkydiveIntent.PaintDraw, Target: "house", Provider: "Paint" } &&
              AppCatalog.MatchEntry("paint and draw a house", [new AppEntry("Paint", "shell:AppsFolder\\Microsoft.Paint_8wekyb3d8bbwe!App", true)]) == null &&
              AppCatalog.MatchEntry("Paint", [new AppEntry("Paint", "shell:AppsFolder\\Microsoft.Paint_8wekyb3d8bbwe!App", true)]) != null,
            "AppCatalog rejects compound phrase truncation and preserves Paint drawing vs overlay annotation");
        var testCanvas = new System.Drawing.Rectangle(100, 100, 600, 400);
        var houseStrokes = PaintDrawer.BuildCanvasStrokes("house", testCanvas);
        Check(houseStrokes.Count >= 6 &&
              houseStrokes.All(st => st.Length >= 2 && st.All(pt => testCanvas.Contains(pt))),
            "PaintDrawer house geometry produces multiple bounded canvas strokes strictly within canvas bounds");

        // Dictation mode vs single typing
        Check(SkydiveParser.Parse("start dictation mode", false, false)?.Intent == SkydiveIntent.StartDictation, "start dictation");
        Check(SkydiveParser.Parse("stop dictation", true, false)?.Intent == SkydiveIntent.StopDictation, "stop dictation");
        var dictated = SkydiveParser.Parse("Hello team, meeting at 3.", true, false);
        Check(dictated?.Intent == SkydiveIntent.TypeText && dictated.Text == "Hello team, meeting at 3.", "dictation passes verbatim text");
        var dictateSave = SkydiveParser.Parse("save", true, false);
        Check(dictateSave?.Intent == SkydiveIntent.TypeText && dictateSave.Text == "save", "dictation types ordinary words like save instead of triggering shortcut");
        var typed = SkydiveParser.Parse("hey dot, please type my email is test@example.com", false, false);
        Check(typed?.Intent == SkydiveIntent.TypeText && typed.Text == "my email is test@example.com", "single voice type command");

        // Mouse, keyboard, apps, web
        Check(SkydiveParser.Parse("click Send", false, false) is { Intent: SkydiveIntent.ClickTarget, Target: "Send" }, "click target");
        Check(SkydiveParser.Parse("click this Send button", false, false) is { Intent: SkydiveIntent.ClickTarget, Target: "Send" }, "click target strips determiner");
        Check(SkydiveParser.Parse("scroll down", false, false) is { Intent: SkydiveIntent.Scroll, Amount: < 0 }, "scroll down");
        Check(SkydiveParser.Parse("press enter", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "enter" }, "press enter");
        Check(SkydiveParser.Parse("open WhatsApp", false, false) is { Intent: SkydiveIntent.WhatsAppOpen }, "open WhatsApp");
        Check(SkydiveParser.Parse("open the Spotify.", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Spotify" }, "open the Spotify strips article");
        Check(SkydiveParser.Parse("Open this Spotify.", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Spotify" }, "open this Spotify strips demonstrator");
        Check(SkydiveParser.Parse("open up the spotify", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Spotify" }, "open up the spotify strips filler");
        Check(SkydiveParser.Parse("open that chrome", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Chrome" }, "open that chrome strips demonstrator");
        Check(AppCatalog.NormalizeAppAlias("this Spotify.") == "Spotify", "NormalizeAppAlias strips determiners and punctuation");
        Check(AppCatalog.NormalizeAppAlias("this PC") == "File Explorer", "NormalizeAppAlias preserves This PC");
        Check(SkydiveParser.Parse("close the ChatGPT app", false, false) is { Intent: SkydiveIntent.CloseApp, Target: "ChatGPT" }, "close the ChatGPT app strips article and suffix");
        Check(SkydiveParser.Parse("open Antigravity", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Antigravity" }, "open Antigravity");
        Check(SkydiveParser.Parse("search google for weather in chennai", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "weather in chennai", Provider: "" }, "web search");
        Check(SkydiveParser.Parse("search bookmy show", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "bookmy show", Provider: "" },
            "bare search phrase without 'for' parses to WebSearch");
        Check(SkydiveParser.Parse("search bookmyshow in chrome", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "bookmyshow", Provider: "Chrome" },
            "search with Chrome qualifier parses query and Chrome provider");
        Check(SkydiveParser.Parse("search for Python tutorials", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "Python tutorials", Provider: "" } &&
              SkydiveParser.Parse("google artificial intelligence", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "artificial intelligence", Provider: "" } &&
              SkydiveParser.Parse("find a website about satellite technology", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "satellite technology", Provider: "" } &&
              SkydiveParser.Parse("search github for whisper.net", false, false) is { Intent: SkydiveIntent.WebSearch, Target: "GitHub", Text: "whisper.net" } &&
              SkydiveParser.Parse("search headphones on flipkart", false, false) is { Intent: SkydiveIntent.WebSearch, Target: "Flipkart", Text: "headphones" },
            "generalized web & site search parsing strips prefixes/engines cleanly while preserving case");
        Check(SkydiveParser.Parse("search in chrome for bookmyshow", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "bookmyshow", Provider: "Chrome" },
            "search in chrome for <query> extracts query and provider");
        Check(SkydiveParser.Parse("search leo trailer on youtube", false, false) is { Intent: SkydiveIntent.WebSearch, Target: "YouTube", Text: "leo trailer" },
            "search on YouTube targets YouTube search");
        Check(SkydiveParser.Parse("find bookmyshow", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "bookmyshow" } &&
              SkydiveParser.Parse("find bookmyshow in chrome", false, false) is { Intent: SkydiveIntent.WebSearch, Text: "bookmyshow", Provider: "Chrome" },
            "non-file find phrases fall back cleanly to WebSearch");
        Check(SkydiveParser.TryParseMultiStep("search Tom and Jerry", false, false) == null,
            "single search query containing 'and' is not split into multi-step actions");

        // Exact literal payload preservation on typing commands + verification logic
        Check(SkydiveParser.Parse("type AliSharjeell/BUADive", false, false) is { Intent: SkydiveIntent.TypeText, Text: "AliSharjeell/BUADive" } &&
              SkydiveParser.Parse("type tyyybhdjhiahdlihcjzchchi;hcci", false, false) is { Intent: SkydiveIntent.TypeText, Text: "tyyybhdjhiahdlihcjzchchi;hcci" } &&
              SkydiveParser.Parse("type https://github.com/Psnastudent/dot?tab=1", false, false) is { Intent: SkydiveIntent.TypeText, Text: "https://github.com/Psnastudent/dot?tab=1" } &&
              SkydiveParser.Parse("type The dog clawed Chrome and sanga 🚀 தமிழ்", false, false) is { Intent: SkydiveIntent.TypeText, Text: "The dog clawed Chrome and sanga 🚀 தமிழ்" },
            "typing commands never lowercase, strip punctuation, or apply phonetic normalization to literal text");
        Check(TextInputService.VerifyInsertedText("", "AliSharjeell/BUADive", "AliSharjeell/BUADive") &&
              TextInputService.VerifyInsertedText("prev\r\n", "prev\r\nAliSharjeell/BUADive", "AliSharjeell/BUADive") &&
              !TextInputService.VerifyInsertedText("AliSharjeell/BUADive", "AliSharjeell/BUADive", "AliSharjeell/BUADive") &&
              !TextInputService.VerifyInsertedText("", "AliSharjeell/eeeeeee", "AliSharjeell/BUADive"),
            "text readback verification confirms new exact occurrences and catches mangled or missing typing");
        Check(BrowserControlService.BuildSearchUrl("Python tutorials", "Google").StartsWith("https://www.google.com/search?q=Python%20tutorials") &&
              BrowserControlService.BuildSearchUrl("whisper.net", "GitHub") == "https://github.com/search?q=whisper.net" &&
              BrowserControlService.BuildSearchUrl("leo trailer", "YouTube") == "https://www.youtube.com/results?search_query=leo%20trailer",
            "encoded search URLs target requested engine safely");
        Check(SkydiveParser.Parse("open github.com", false, false) is { Intent: SkydiveIntent.OpenUrl, Target: "https://github.com/" } &&
              SkydiveParser.Parse("open the first result", false, false) is { Intent: SkydiveIntent.BrowserControl, Target: "open_result", Amount: 1 } &&
              SkydiveParser.Parse("go back", false, false) is { Intent: SkydiveIntent.BrowserControl, Target: "back" } &&
              SkydiveParser.Parse("refresh page", false, false) is { Intent: SkydiveIntent.BrowserControl, Target: "refresh" } &&
              SkydiveParser.Parse("find budget on page", false, false) is { Intent: SkydiveIntent.BrowserControl, Target: "find_in_page", Text: "budget" } &&
              SkydiveParser.Parse("minimize window", false, false) is { Intent: SkydiveIntent.WindowControl, Target: "minimize" } &&
              SkydiveParser.Parse("maximize Chrome", false, false) is { Intent: SkydiveIntent.WindowControl, Target: "maximize", Text: "Chrome" } &&
              SkydiveParser.Parse("open downloads folder", false, false) is { Intent: SkydiveIntent.FileAction, Target: "open_folder", Text: "Downloads" } &&
              SkydiveParser.Parse("show numbers", false, false) is { Intent: SkydiveIntent.ScreenAnnotate, Target: "numbers" } &&
              SkydiveParser.Parse("draw arrow to Settings", false, false) is { Intent: SkydiveIntent.ScreenAnnotate, Target: "arrow", Text: "Settings" },
            "browser controls, URL navigation, window controls, folder opens, and screen annotations parse cleanly");
        Check(SkydiveParser.Parse("what is on my screen", false, false)?.Intent == SkydiveIntent.ExplainScreen, "explain screen");

        // WhatsApp natural phrasings
        var wa1 = SkydiveParser.Parse("send a whatsapp message to Mom saying I reached safely", false, false);
        Check(wa1 is { Intent: SkydiveIntent.WhatsAppSend, Recipient: "Mom", Body: "I reached safely", RequiresConfirmation: true }, "whatsapp phrasing 1");
        var wa2 = SkydiveParser.Parse("text Rahul on whatsapp call me back", false, false);
        Check(wa2 is { Intent: SkydiveIntent.WhatsAppSend, Recipient: "Rahul", Body: "call me back", RequiresConfirmation: true }, "whatsapp phrasing 2");
        Check(SkydiveParser.Parse("WhatsApp Ananya Sri", false, false) is { Intent: SkydiveIntent.WhatsAppOpen, Recipient: "Ananya Sri" }, "multiword name is not split into name and message");
        Check(SkydiveParser.Parse("WhatsApp Ananya Sri: hello", false, false) is { Intent: SkydiveIntent.WhatsAppSend, Recipient: "Ananya Sri", Body: "hello" }, "colon clearly separates name and message");

        // Email & Google setup
        Check(SkydiveParser.Parse("connect google", false, false)?.Intent == SkydiveIntent.GoogleLogin, "google login voice trigger");
        Check(SkydiveParser.Parse("read my unread emails", false, false)?.Intent == SkydiveIntent.EmailRead, "email read");
        Check(SkydiveParser.Parse("what's on my calendar today", false, false)?.Intent == SkydiveIntent.CalendarRead, "calendar read");
        var mail1 = SkydiveParser.Parse("send an email to alex@example.com about project update saying we are ready", false, false);
        Check(mail1 is { Intent: SkydiveIntent.EmailSend, Recipient: "alex@example.com", Subject: "project update", Body: "we are ready", RequiresConfirmation: true }, "email full extraction");
        var mail2 = SkydiveParser.Parse("draft an email to boss@example.com about leave tomorrow", false, false);
        Check(mail2 is { Intent: SkydiveIntent.EmailSend, Recipient: "boss@example.com", Subject: "leave tomorrow", Body: "", RequiresConfirmation: true }, "email draft extraction");

        // Claude / ChatGPT / Antigravity voice bridge
        var askClaude = SkydiveParser.Parse("ask claude how async await works", false, false);
        Check(askClaude is { Intent: SkydiveIntent.AskAiProvider, Provider: "Claude", Text: "how async await works" }, "ask Claude");
        var askGpt = SkydiveParser.Parse("ask chatgpt for a two line bio", false, false);
        Check(askGpt is { Intent: SkydiveIntent.AskAiProvider, Provider: "ChatGPT", Text: "for a two line bio" }, "ask ChatGPT");
        var askAnti = SkydiveParser.Parse("ask antigravity why the build failed", false, false);
        Check(askAnti is { Intent: SkydiveIntent.AskAiProvider, Provider: "Antigravity", Text: "why the build failed" }, "ask Antigravity");
        var readAnti = SkydiveParser.Parse("read what antigravity said", false, false);
        Check(readAnti is { Intent: SkydiveIntent.ReadAiApp, Provider: "Antigravity" }, "read Antigravity");
        var dictClaude = SkydiveParser.Parse("type this prompt into claude explain docker", false, false);
        Check(dictClaude is { Intent: SkydiveIntent.DictateToAiApp, Provider: "Claude", Text: "explain docker" }, "dictate to Claude");

        // App closing, media control & sign-in phrasing
        var closeGpt = SkydiveParser.Parse("close chat gpt", false, false);
        Check(closeGpt is { Intent: SkydiveIntent.CloseApp, Target: "ChatGPT" }, "close chat gpt parses to CloseApp");
        var stopSpotify = SkydiveParser.Parse("stop spotify", false, false);
        Check(stopSpotify is { Intent: SkydiveIntent.CloseApp, Target: "Spotify" }, "stop spotify parses to CloseApp");
        var pauseSpotify = SkydiveParser.Parse("pause spotify", false, false);
        Check(pauseSpotify is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" }, "pause spotify parses to media_pause");
        Check(SkydiveParser.Parse("stop the song", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" }, "stop the song parses to media_pause");
        Check(SkydiveParser.Parse("stop this song", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_pause" }, "stop this song parses to media_pause");
        Check(SkydiveParser.Parse("play", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" }, "play parses to media_play");
        Check(SkydiveParser.Parse("go to next song", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_next" }, "go to next song parses to media_next");
        Check(SkydiveParser.Parse("change the song", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_next" }, "change the song parses to media_next");
        Check(SkydiveParser.Parse("mute", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "volume_mute" }, "mute parses to volume_mute");
        Check(SkydiveParser.Parse("go to previous song", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_prev" }, "go to previous song parses to media_prev");
        var playSong = SkydiveParser.Parse("play blinding lights on spotify", false, false);
        Check(playSong is { Intent: SkydiveIntent.PlaySpotify, Text: "blinding lights" }, "play song on spotify");
        var playBare = SkydiveParser.Parse("Play Kanamma.", false, false);
        Check(playBare is { Intent: SkydiveIntent.PlaySpotify, Text: "Kanamma" }, "play song name without 'on spotify'");
        Check(SkydiveParser.Parse("play this Kanamma", false, false) is { Intent: SkydiveIntent.PlaySpotify, Text: "Kanamma" }, "play song strips determiner");
        var playArtist = SkydiveParser.Parse("Play the Pradeep Kumar songs.", false, false);
        Check(playArtist is { Intent: SkydiveIntent.PlaySpotify, Text: "Pradeep Kumar" }, "play artist songs strips filler");
        Check(SkydiveParser.Parse("login to my google id", false, false)?.Intent == SkydiveIntent.GoogleLogin, "login to my google id");
        var loginId = SkydiveParser.Parse("login to my id", false, false);
        Check(loginId?.Intent == SkydiveIntent.SignInHelper, "login to my id parses to SignInHelper");
        Check(SkydiveParser.Parse("login to chrome", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome" }, "login to chrome routes to SignInHelper");
        Check(SkydiveParser.Parse("open Shakthi profile", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Shakthi" }, "open profile routes to SignInHelper");
        Check(SkydiveParser.Parse("Go to Anna Ya profile.", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Anna Ya" }, "go to profile routes to SignInHelper");
        Check(SkydiveParser.Parse("Open Sakti Propine.", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Sakti" }, "handles Whisper profile variant Propine");
        Check(SkydiveParser.Parse("Open Sakti Profying.", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Sakti" }, "handles Whisper profile variant Profying");
        Check(SkydiveParser.Parse("Message with Reon.", false, false) is { Intent: SkydiveIntent.WhatsAppOpen, Recipient: "Reon" }, "message with recipient opens WhatsApp chat");
        var msgSay = SkydiveParser.Parse("message Vidya saying hello", false, false);
        Check(msgSay is { Intent: SkydiveIntent.WhatsAppSend, Recipient: "Vidya", Body: "hello", RequiresConfirmation: true }, "message recipient saying body parses to WhatsAppSend");

        var pickerSnap = new ScreenSnapshot(
            WindowHandle: 555,
            ProcessName: "chrome",
            WindowTitle: "Google Chrome",
            IsSensitive: false,
            WindowBounds: new System.Drawing.Rectangle(0, 0, 1280, 720),
            Controls:
            [
                new ScreenTarget("Open Jordan profile", "Button", new System.Drawing.Rectangle(100, 300, 180, 200), "UIA"),
                new ScreenTarget("Open Shakthi profile", "Button", new System.Drawing.Rectangle(320, 300, 180, 200), "UIA")
            ],
            OcrText: "Who's using Chrome? Jordan Shakthi",
            OcrWords:
            [
                new ScreenTarget("Shakthi", "OCR", new System.Drawing.Rectangle(380, 440, 60, 20), "OCR")
            ]);
        var profileMatch = SkydiveOrchestrator.FindChromeProfileTarget(pickerSnap, "Shakthi");
        Check(profileMatch != null && profileMatch.Label == "Open Shakthi profile", "matches named Chrome profile button");
        Check(SkydiveParser.Parse("open Santhosh chrome profile", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Santhosh" } &&
              SkydiveParser.Parse("open guest mode", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Guest mode" } &&
              SkydiveParser.Parse("guest mode", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Guest mode" } &&
              SkydiveParser.Parse("3rd account", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "3rd" } &&
              SkydiveParser.Parse("open 2nd profile", false, false) is { Intent: SkydiveIntent.SignInHelper, Target: "Chrome", Text: "2nd" },
            "Chrome profile parser handles chrome prefix, guest mode, and ordinals");
        Check(SkydiveOrchestrator.ChoiceIndex("3rd account") == 2 &&
              SkydiveOrchestrator.ChoiceIndex("1st profile") == 0 &&
              SkydiveOrchestrator.ChoiceIndex("second one") == 1 &&
              SkydiveOrchestrator.ChoiceIndex("open number 4") == 3 &&
              SkydiveOrchestrator.ChoiceIndex("meet at 5") == -1 &&
              SkydiveOrchestrator.ChoiceIndex("call Sam 2 times") == -1,
            "ChoiceIndex accepts ordinals and account nouns while ignoring non-choice numbers");
        var saktiMatch = SkydiveOrchestrator.FindChromeProfileTarget(pickerSnap, "Sakti");
        var samA = pickerSnap.Controls[0] with { Label = "Open Sam A profile" };
        var samB = pickerSnap.Controls[1] with { Label = "Open Sam B profile" };
        var similarPicker = pickerSnap with { Controls = [samA, samB] };
        Check(SkydiveOrchestrator.FindChromeProfileTarget(similarPicker, "Sam") == null &&
            SkydiveOrchestrator.FindChromeProfileTarget(similarPicker with { Controls = [samB, samA] }, "Sam") == null,
            "no arbitrary selection of ambiguous profiles");
        Check(SkydiveOrchestrator.FindChromeProfileTarget(similarPicker, "Sam B") == samB, "full profile wins");
        Check(SkydiveOrchestrator.FindChromeProfileTarget(pickerSnap with { IsSensitive = true }, "Shakthi") == null,
            "private picker cannot be controlled");
        Console.WriteLine("PASS Skydive duplicate controls, OCR, profiles and focus changes");
        Check(saktiMatch != null && saktiMatch.Label == "Open Shakthi profile", "matches Sakti phonetic spelling to Shakthi Chrome profile");

        // Model JSON validation
        var parsedJson = SkydivePlanner.ParseModelJson(
            """```json{"intent":"whatsapp_send","recipient":"Mom","body":"Running late","reply":"Sending to Mom"}```""");
        Check(parsedJson is { Intent: SkydiveIntent.WhatsAppSend, Recipient: "Mom", Body: "Running late", RequiresConfirmation: true }, "model JSON parsing");
        Check(SkydivePlanner.ParseModelJson("not json") == null, "rejects non-JSON");
        Check(SkydivePlanner.ParseModelJson("""{"intent":"rm_rf","text":"*"}""") == null, "rejects unknown intent");
        string leaked = SkydivePlanner.FormatUnparsedModelReply("""{"intent":"type_text","target":"","recipient":"","subject":"","body":"","text":"","provider":"","reply":""}""", "Message with Reon");
        Check(!leaked.TrimStart().StartsWith('{'), "never exposes raw planner JSON to user");

        Console.WriteLine("PASS Skydive hybrid NLP parser and structured JSON planner");

        RunBridgeTests();
    }

    sealed class StubAiHandler : HttpMessageHandler
    {
        public string LastUri = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastUri = request.RequestUri?.ToString() ?? "";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"content":[{"type":"text","text":"LINQ lets you query collections cleanly."}]}""")
            });
        }
    }

    static void RunBridgeTests()
    {
        // WhatsApp bridge
        WhatsAppTargetChecks.Run();
        var contacts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Mom"] = "+91 98765-43210",
            ["Riyon"] = "+91 91234-56789"
        };
        var mom = WhatsAppBridge.ResolveRecipient("Mom", contacts);
        Check(mom.DisplayName == "Mom" && mom.PhoneDigits == "919876543210", "resolves contact phone digits");
        var reon = WhatsAppBridge.ResolveRecipient("Reon", contacts);
        Check(reon.DisplayName == "Riyon" && reon.PhoneDigits == "919123456789", "fuzzy resolves Whisper name to saved contact");
        string promptHint = WhisperSpeechEngine.BuildContextPrompt(contacts, ["Open Shakthi profile"]);
        Check(promptHint.Contains("Riyon") && promptHint.Contains("Shakthi"), "builds Whisper vocabulary bias prompt from contacts and controls");
        var unknown = WhatsAppBridge.ResolveRecipient("Rahul", contacts);
        Check(unknown.DisplayName == "Rahul" && unknown.PhoneDigits == "", "falls back to contact name search");
        var similar = new Dictionary<string, string> { ["Sam B"] = "+1 555 0102", ["Sam A"] = "+1 555 0101", ["Sam C"] = "sam1234567@example.test" };
        var candidates = WhatsAppBridge.FindRecipients("Sam", similar);
        Check(candidates is [{ DisplayName: "Sam A" }, { DisplayName: "Sam B" }], "ambiguous contacts are sorted and email digits are excluded");
        Check(WhatsAppBridge.FindRecipients("Sam A", similar) is [{ PhoneDigits: "15550101" }], "exact name wins");
        Check(WhatsAppBridge.FindRecipients("Sam C", similar) is [{ DisplayName: "Sam C", PhoneDigits: "" }], "email is not a phone number");
        Check(WhatsAppBridge.FindRecipients("+1 555 0199", similar) is [{ PhoneDigits: "15550199" }], "direct phone takes priority");
        Check(WhatsAppBridge.FindRecipients("Sam", new Dictionary<string, string> { ["Sam A"] = "+15550101", ["Sam B"] = "+15550102" }) is
            [{ DisplayName: "Sam A" }, { DisplayName: "Sam B" }], "choices independent of dictionary order");
        Check(WhatsAppBridge.BuildWebSendUrl(mom.PhoneDigits, "Hi Mom") == "https://web.whatsapp.com/send?phone=919876543210&text=Hi%20Mom", "builds WhatsApp web send URL");
        Check(WhatsAppBridge.BuildWebSendUrl("", "Hi") == null, "no URL without phone digits");

        // Skydive Google bridge + integrated OAuth
        var temp = Directory.CreateTempSubdirectory("DotSkydiveGoogle");
        try
        {
            var fakeGoogle = new GoogleWriteChecks.FakeGoogle();
            using var http = new HttpClient(fakeGoogle);
            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            var secrets = new FakeSecretStore();
            string loginUrl = "";
            var google = new GoogleService(temp.FullName, http, url => loginUrl = url, secrets);
            var initial = SkydiveGoogleBridge.GetStatus(google);
            Check(!initial.IsConfigured && !initial.CanSendAny, "unconfigured Google reported");

            string jsonPath = Path.Combine(temp.FullName, "client.json");
            File.WriteAllText(jsonPath, """{"installed":{"client_id":"skydive.apps.googleusercontent.com","client_secret":"fixture"}}""");
            google.ImportClient(jsonPath);
            var pending = google.ConnectAsync(readServices: true, sendMail: true, createEvents: true, default);
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(loginUrl).Query);
            var redirect = new Uri(query["redirect_uri"]!);
            browser.GetAsync(redirect + "?code=fixture&state=" + query["state"]).GetAwaiter().GetResult();
            string connectedEmail = pending.GetAwaiter().GetResult();
            Check(connectedEmail == "alex@example.test", "Skydive Google sign-in returns verified address");

            var readyStatus = SkydiveGoogleBridge.GetStatus(google);
            Check(readyStatus.IsConfigured && readyStatus.CanSendAny && readyStatus.CanReadAny, "connected status reflects read + send");

            bool sent = SkydiveGoogleBridge.SendEmailAsync(google, null, "bob@example.test", "Hello", "Test body", default)
                .GetAwaiter().GetResult();
            Check(sent && fakeGoogle.Writes == 1, "sends Gmail via GoogleService");
            int gate = 0;
            try
            {
                SkydiveGoogleBridge.SendEmailAsync(google, connectedEmail, "bob@example.test", "Hello", "Test body", default,
                    () => { if (++gate == 2) throw new InvalidOperationException("expired after token"); }).GetAwaiter().GetResult();
                throw new Exception("expired draft reached Google");
            }
            catch (InvalidOperationException ex) when (ex.Message == "expired after token") { }
            Check(gate == 2 && fakeGoogle.Writes == 1, "late Gmail expiry stops the final write");
            try
            {
                SkydiveGoogleBridge.SendEmailAsync(google, "missing@example.test", "bob@example.test",
                    "Hello", "Test body", default).GetAwaiter().GetResult();
                throw new Exception("sender silently replaced");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("sender changed")) { }
            Check(fakeGoogle.Writes == 1, "an absent sender never falls back to another connected account");

            string gmailWeb = SkydiveGoogleBridge.BuildGmailWebComposeUrl("bob@example.test", "Hello", "Test body");
            Check(gmailWeb.StartsWith("https://mail.google.com/mail/?view=cm&fs=1", StringComparison.Ordinal) &&
                  gmailWeb.Contains("to=bob%40example.test"), "builds Gmail web compose fallback URL");
        }
        finally
        {
            temp.Delete(true);
        }

        // AI App Bridge (API + UI reply diffing)
        var prefsTemp = Directory.CreateTempSubdirectory("DotSkydiveAi");
        try
        {
            var prefs = Preferences.Load(prefsTemp.FullName, new FakeSecretStore());
            using var changes = new SecretChanges(prefs.Secrets);
            prefs.ProviderKeyIds["Claude"] = changes.Put(null, "test-claude-api-key");
            changes.Commit();
            var stub = new StubAiHandler();
            using var api = new TextProvider(stub);
            var request = new SkydiveAction(SkydiveIntent.AskAiProvider, Provider: "Claude", Text: "Explain LINQ", UseApi: true,
                ApiModel: AiAppBridge.PrepareApi("Claude", "Explain LINQ", prefs).Model,
                CredentialId: prefs.ProviderKeyIds["Claude"], KeyVersion: AiAppBridge.KeyVersion(prefs.ReadProviderKey("Claude")));
            var stamp = ApprovalStamp.Create(request);
            string answer = AiAppBridge.AskViaApiAsync(request, prefs, api, default,
                () => ActionPolicy.ValidateApproval(request, stamp)).GetAwaiter().GetResult();
            Check(answer.Contains("LINQ") && stub.LastUri.Contains("anthropic.com"), "routes Claude voice query to Anthropic API");
            Check(AiAppBridge.MapApiProvider("ChatGPT") == "OpenAI", "maps ChatGPT to OpenAI provider");

            string diff = AiAppBridge.ExtractNewReply(
                "Ask a question\nExplain LINQ",
                "Ask a question\nExplain LINQ\nLINQ is Language Integrated Query in C#.\nCopy",
                "Explain LINQ");
            Check(diff.Contains("Language Integrated Query") && !diff.Contains("Ask a question"), "extracts only newly added response text");
        }
        finally
        {
            prefsTemp.Delete(true);
        }

        Console.WriteLine("PASS Skydive WhatsApp, Google OAuth/Gmail and AI provider bridges");
    }

    internal static void CheckPanel(PanelWindow panel, Preferences prefs, GoogleService google, Func<string> url, Action<string> snap)
    {
        void Click(System.Windows.Controls.Button b) => b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        void Pump(Func<bool> ready)
        {
            if (ready()) return;
            var frame = new System.Windows.Threading.DispatcherFrame();
            var start = DateTime.UtcNow;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            timer.Tick += (_, _) => { if (ready() || DateTime.UtcNow - start > TimeSpan.FromSeconds(5)) frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();
            Check(ready(), "timed out waiting for Skydive panel step");
        }

        Click(panel.TabSkydive);
        Check(panel.SkydiveView.Visibility == System.Windows.Visibility.Visible, "Skydive tab activates SkydiveView");
        Check(panel.SkydiveView.FindName("SkydiveGoogleSection") == null &&
            panel.SkydiveView.FindName("VoiceFocusPicker") == null,
            "Google setup and Voice & automation moved out of Skydive tab");
        Check(panel.ModeText.Text == "Local", "Skydive preserves Local badge without enabling classic GoogleSwitch");
        snap("Skydive");
        var skydive = panel.SkydiveView;
        skydive.HeardName.Text = "Anna Ya";
        skydive.CorrectName.Text = "Ananyasri";
        Click(skydive.SaveName);
        Check(prefs.Skydive.CorrectName("Anna Ya") == "Ananyasri" && skydive.NameList.Children.Count == 1,
            "save a spelling from the Skydive panel without a phone number");
        skydive.NameList.BringIntoView();
        snap("SkydiveNames");

        // Verify Skydive Conversation UI wiring & Tamil/Tanglish persistence
        skydive.ConversationModeCheck.IsChecked = true;
        skydive.ConversationModeCheck.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(skydive.Orchestrator.ConversationMode && prefs.Skydive.ConversationMode &&
            skydive.ConversationLanguagePicker.Visibility == System.Windows.Visibility.Visible,
            "Skydive Conversation UI switch activates conversation mode and language picker");
        skydive.ConversationLanguagePicker.SelectedIndex = 2; // Tanglish
        Check(skydive.Orchestrator.ReplyLanguage == Dot.Assistant.ConversationLanguage.Tanglish &&
            prefs.Skydive.ConversationLanguageName == "Tanglish",
            "Conversation language selector persists Tanglish choice");
        skydive.Orchestrator.SimulateUtteranceAsync("vanakkam").GetAwaiter().GetResult();
        Check(skydive.TranscriptBox.Text.Contains("Skydive:", StringComparison.Ordinal),
            "Conversation UI produces local reply without invoking desktop actions");
        skydive.ConversationModeCheck.IsChecked = false;
        skydive.ConversationModeCheck.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        skydive.TranscriptBox.Clear();
        Check(!skydive.Orchestrator.ConversationMode && !prefs.Skydive.ConversationMode &&
            skydive.ConversationLanguagePicker.Visibility != System.Windows.Visibility.Visible,
            "Turning off Conversation UI cleanly restores command mode");

        // Verify Skydive settings category inside Settings hosts Google/Gmail setup and Voice & automation
        Click(panel.TabSettings);
        var skydiveSettings = panel.SkydiveSettingsView;
        Check(panel.SettingsView.Visibility == System.Windows.Visibility.Visible &&
            skydiveSettings.Visibility == System.Windows.Visibility.Visible,
            "Settings tab hosts Skydive settings category");
        skydiveSettings.RevealGoogleSection();
        panel.UpdateLayout();
        snap("SkydiveSettings");

        panel.SettingsView.ScrollToEnd();
        panel.UpdateLayout();
        Check(skydiveSettings.PreviewEnglish.IsVisible && skydiveSettings.PreviewTamil.IsVisible,
            "voice sample controls in the protected panel");
        if (KittenVoice.IsInstalled)
            Check(KittenVoice.Names.All(skydiveSettings.VoicePicker.Items.Contains), "all local English voices listed");
        snap("VoiceSettings");
        if (prefs.PrivateMode || WindowPrivacy.Enabled)
        {
            Click(skydiveSettings.PreviewEnglish);
            Check(skydiveSettings.VoiceStatus.Text.Contains("Private mode"), "private preview stays silent");
        }
        skydiveSettings.RevealGoogleSection();
        panel.UpdateLayout();

        int prevFocus = prefs.Skydive.VoiceFocus;
        skydiveSettings.VoiceFocusPicker.SelectedIndex = 2;
        skydiveSettings.ContinuousCheck.IsChecked = true;
        skydiveSettings.ContinuousCheck.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(prefs.Skydive.VoiceFocus == 2 && prefs.Skydive.ContinuousMode, "Skydive voice & automation options save from Settings");
        skydiveSettings.VoiceFocusPicker.SelectedIndex = prevFocus;
        skydiveSettings.ContinuousCheck.IsChecked = false;
        skydiveSettings.ContinuousCheck.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        // Test integrated Google sign-in from Settings -> Skydive settings with Read + Gmail Send + Calendar
        skydiveSettings.GoogleReadCheck.IsChecked = true;
        skydiveSettings.GoogleMailCheck.IsChecked = true;
        skydiveSettings.GoogleCalendarCheck.IsChecked = true;
        Click(skydiveSettings.GoogleSignInButton);
        var authUri = new Uri(url());
        var query = System.Web.HttpUtility.ParseQueryString(authUri.Query);
        var redirect = new Uri(query["redirect_uri"]!);
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        var callback = browser.GetAsync(redirect + "?code=fixture&state=" + query["state"]);
        Pump(() => callback.IsCompleted && google.CanWrite("alex@example.test", true));
        Check(google.CanRead("alex@example.test") && google.CanWrite("alex@example.test", true) && google.CanWrite("alex@example.test", false),
            "Skydive integrated Google sign-in granted Read + Send + Calendar");
        Check(skydiveSettings.GoogleAccountSummary.Text.Contains("alex@example.test"), "Skydive Google card in Settings shows connected account");
        Check(!panel.GoogleSwitch.IsChecked!.Value && panel.SkydiveView.MicButton.IsEnabled, "Skydive voice stays enabled after integrated Google sign-in");
        Click(panel.TabSkydive);

        // Test simulated voice command -> confirmation gate -> voice cancel
        panel.SkydiveView.Orchestrator.SimulateUtteranceAsync("send a whatsapp message to Mom saying hi").GetAwaiter().GetResult();
        Pump(() => panel.SkydiveView.PendingCard.Visibility == System.Windows.Visibility.Visible);
        panel.SkydiveView.Orchestrator.SimulateUtteranceAsync("cancel").GetAwaiter().GetResult();
        Pump(() => panel.SkydiveView.PendingCard.Visibility != System.Windows.Visibility.Visible);

        // Check the actual pending card, using only fictitious contacts and no device access.
        var engine = skydive.Orchestrator;
        void Hear(string text) => engine.SimulateUtteranceAsync(text).GetAwaiter().GetResult();
        var states = new List<SkydiveState>();
        void RecordState(SkydiveState s, string _) => states.Add(s);
        engine.StateChanged += RecordState;
        Hear("Rana Liz.");
        Hear("Tooska, Finn.");
        Check(states is [SkydiveState.Idle, SkydiveState.Idle] && skydive.StatusLine.Text.Contains("try again", StringComparison.OrdinalIgnoreCase),
            "unclear voice never enters screen reading, local inference or execution");
        Check(engine.PreviewVoice("open Chrome").Contains("Chrome") &&
            engine.PreviewVoice("message Anna Ya saying hello").Contains("Ananyasri") &&
            engine.PendingAction == null && states.Count == 2, "Skydive mic check previews only, including corrected contact");
        engine.StateChanged -= RecordState;
        Console.WriteLine("PASS Skydive immediate retry and no-action voice preview");
        prefs.Skydive.Contacts["Sam A"] = "+15550101";
        prefs.Skydive.Contacts["Sam B"] = "+15550102";
        prefs.Skydive.ConfirmExternalActions = false; // legacy settings must not bypass the preview
        prefs.Skydive.AllowDesktopControl = false; // no desktop interaction even on a failing test
        Hear("Message Sam saying meet at five");
        snap("SkydiveChoices");
        Check(skydive.ChoiceList.Children.Count == 2 && !skydive.PendingApproveButton.IsVisible, "choose before approval");
        Hear("send");
        Check(engine.PendingAction?.Choices?.Count == 2, "send cannot select the first choice");
        Hear("two");
        snap("SkydivePreview");
        Check(engine.PendingAction is { Destination.PhoneDigits: "15550102", Body: "meet at five" } &&
            skydive.PendingSummaryText.Text.Contains("Sam B") && skydive.PendingSummaryText.Text.Contains("15550102"),
            "choice produces frozen preview, never a send");
        prefs.Skydive.Contacts["Sam B"] = "+15550000";
        Hear("send it");
        Check(engine.PendingAction?.Intent == SkydiveIntent.WhatsAppSend, "voice cannot send a WhatsApp draft");
        Hear("message Sam A saying a different message");
        Check(engine.PendingAction is { Destination.PhoneDigits: "15550102", Body: "meet at five" }, "no retargeting under approval");
        try
        {
            engine.ConfirmPendingAsync().GetAwaiter().GetResult();
            throw new Exception("stale recipient was accepted");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("contact changed")) { }
        Check(engine.PendingAction == null, "stale recipient invalidated before launch");
        Hear("message Anna Ya saying hi");
        Check(engine.PendingAction?.Destination?.DisplayName == "Ananyasri", "taught spelling in real preview");
        Hear("cancel");
        Hear("message Sam");
        Check(engine.PendingAction?.Choices?.Count == 2, "open chat also requires a unique name");
        Hear("cancel");
        Check(engine.PendingAction == null && skydive.PendingCard.Visibility != System.Windows.Visibility.Visible, "cancellation clears candidates");
        Hear("email alex@example.test about project update saying all done");
        Check(engine.PendingAction is { Sender: "alex@example.test", Recipient: "alex@example.test" }, "Gmail preview locks sender and recipient");
        Hear("send it");
        Check(engine.PendingAction?.Intent == SkydiveIntent.EmailSend, "Gmail waits for the approval button");
        skydive.PendingSummaryText.Text = "Different draft";
        Click(skydive.PendingApproveButton);
        Check(engine.PendingAction == null && skydive.StatusLine.Text.Contains("preview changed"), "a tampered card cancels the action");
        Hear("cancel");
        Hear("ask Claude explain gravity");
        Check(engine.PendingAction is { Intent: SkydiveIntent.AskAiProvider, RequiresConfirmation: true, UseApi: false } &&
            skydive.PendingSummaryText.Text.Contains("Claude") && skydive.PendingSummaryText.Text.Contains("explain gravity"),
            "preview exact prompt and service before external AI requests");
        Hear("send it");
        Check(engine.PendingAction?.Intent == SkydiveIntent.AskAiProvider, "provider requests require a button click");
        Hear("cancel");
        Hear("search google for weather in chennai");
        Check(engine.PendingAction is { Intent: SkydiveIntent.WebSearch, Text: "weather in chennai" }, "preview web search without opening browser");
        Hear("cancel");
        Hear("search bookmyshow in chrome");
        Check(engine.PendingAction is { Intent: SkydiveIntent.WebSearch, Text: "bookmyshow", Provider: "Chrome" } &&
              skydive.PendingSummaryText.Text.Contains("bookmyshow", StringComparison.OrdinalIgnoreCase) &&
              skydive.PendingSummaryText.Text.Contains("Chrome", StringComparison.OrdinalIgnoreCase),
            "preview Chrome-targeted web search cleanly without executing prematurely");
        Hear("cancel");
        Check(AiAppBridge.MatchesDestination("ChatGPT", "chrome", "https://chatgpt.com/") &&
            !AiAppBridge.MatchesDestination("Claude", "chrome", "https://claude.ai/login") &&
            !AiAppBridge.MatchesDestination("Gemini", "chrome", "https://gemini.google.com/app?code=fixture") &&
            !AiAppBridge.MatchesDestination("ChatGPT", "chrome", "https://chatgpt.com.example.test/") &&
            !AiAppBridge.MatchesDestination("ChatGPT", "Codex", null) &&
            AiAppBridge.MatchesDestination("Claude", "claude", null), "do not send to another app or lookalike domain");
        Console.WriteLine("PASS Skydive AI prompts and Google searches require approval");
        prefs.Skydive.ConfirmExternalActions = true;
        prefs.Skydive.AllowDesktopControl = true;
        Console.WriteLine("PASS Skydive spelling, contact disambiguation and frozen send approval");

        // C1: Typed command errors must be caught cleanly inside SkydiveView without crashing Dispatcher
        panel.SkydiveView.CommandInput.Text = "open NonExistentApp99999";
        Click(panel.SkydiveView.RunCommandButton);
        Pump(() => panel.SkydiveView.StatusLine.Text.Contains("Could not find", StringComparison.OrdinalIgnoreCase) &&
                   panel.SkydiveView.TranscriptBox.Text.Contains("Could not find", StringComparison.OrdinalIgnoreCase));

        // C5: Rapid StopAll + Dispose cycles must never throw ObjectDisposedException
        for (int i = 0; i < 5; i++)
        {
            panel.SkydiveView.Orchestrator.StopAll();
            Check(!panel.SkydiveView.Orchestrator.IsBusy, "StopAll leaves IsBusy false");
        }

        // I3: Header voice mute blocks Skydive microphone
        Click(panel.SoundButton);
        Check(!prefs.VoiceEnabled && !panel.SkydiveView.MicButton.IsEnabled && !skydive.TestMicButton.IsEnabled, "master voice mute disables Skydive mic and test");
        Click(panel.SoundButton);
        Check(prefs.VoiceEnabled && panel.SkydiveView.MicButton.IsEnabled, "unmuting restores Skydive mic");

        // v1.12.2 regressions: notes ambiguity candidates, compose & type vs literal typing, quick local math/time,
        // WhatsApp "send <msg> message to <to>", built-in Paint elephant + AI stroke JSON parser.
        Check(AppCatalog.IsDocumentationShortcut("Git Release Notes", "") &&
              AppCatalog.IsDocumentationShortcut("Release Notes", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\VideoLAN\Release Notes.lnk") &&
              AppCatalog.IsDocumentationShortcut("Docs", @"C:\Program Files\Git\ReleaseNotes.html") &&
              !AppCatalog.IsDocumentationShortcut("Sticky Notes", "stickynotes.exe"),
            "AppCatalog filters non-app documentation shortcuts while keeping real Notes apps");

        bool multiMatched = false;
        try
        {
            AppCatalog.MatchEntry("notes",
            [
                new AppEntry("Sticky Notes", "stickynotes.exe", false),
                new AppEntry("Sticky Notes (new)", "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App", true)
            ]);
        }
        catch (InvalidOperationException ex)
        {
            multiMatched = ex.Message.Contains("Sticky Notes", StringComparison.Ordinal) &&
                           ex.Message.Contains("Sticky Notes (new)", StringComparison.Ordinal);
        }
        Check(multiMatched, "ambiguous app error lists candidate names");

        Check(SkydiveParser.Parse("what is 3+7", false, false) is { Intent: SkydiveIntent.ChatAnswer, Text: "3+7 = 10" },
            "quick local arithmetic evaluates without cold LLM");
        Check(SkydiveParser.Parse("calculate (12 + 8) * 3", false, false) is { Intent: SkydiveIntent.ChatAnswer, Text: "(12 + 8) * 3 = 60" },
            "quick local arithmetic supports parentheses and multiplication");
        Check(SkydiveParser.Parse("what time is it", false, false) is { Intent: SkydiveIntent.ChatAnswer, Text.Length: > 4 },
            "quick local time evaluates instantly");

        var composeCompound = SkydiveParser.TryParseMultiStep("open notepad and type answer for human values", false, false);
        Check(composeCompound is
            [
                { Intent: SkydiveIntent.OpenApp, Target: "Notepad" },
                { Intent: SkydiveIntent.ComposeAndType, Target: "answer", Text: "human values" }
            ],
            "open notepad and type answer for human values splits into OpenApp + ComposeAndType");
        Check(SkydiveParser.Parse("type AliSharjeell/BUADive", false, false) is { Intent: SkydiveIntent.TypeText, Text: "AliSharjeell/BUADive" },
            "literal type command keeps verbatim text unaffected by ComposeAndType");
        Check(SkydiveParser.Parse("send hi message to vidhyaDharanesh", false, false) is
            { Intent: SkydiveIntent.WhatsAppSend, Recipient: "vidhyaDharanesh", Body: "hi" },
            "WhatsApp send <msg> message to <recipient> parses cleanly");
        Check(PaintDrawer.IsKnownShape("elephant") &&
              PaintDrawer.IsKnownShape("natural scenary") &&
              PaintDrawer.BuildCanvasStrokes("natural scenary", new System.Drawing.Rectangle(0, 0, 800, 600)).Count >= 10 &&
              SkydiveParser.Parse("draw an elephant", false, false) is { Intent: SkydiveIntent.PaintDraw, Target: "elephant" } &&
              SkydiveParser.Parse("draw a dinosaur in paint", false, false) is { Intent: SkydiveIntent.PaintDraw, Target: "dinosaur", Provider: "Paint" } &&
              SkydiveParser.TryParseMultiStep("open paint and draw natural scenary", false, false) is
              [
                  { Intent: SkydiveIntent.OpenApp, Target: "Paint" },
                  { Intent: SkydiveIntent.PaintDraw, Target: "scenery" }
              ] &&
              SkydiveParser.TryParseMultiStep("open paint and draw a dinosaur", false, false) is
              [
                  { Intent: SkydiveIntent.OpenApp, Target: "Paint" },
                  { Intent: SkydiveIntent.PaintDraw, Target: "dinosaur", Provider: "Paint" }
              ],
            "Paint elephant, natural scenary, and compound custom Paint draw subjects parse cleanly");
        var customCanvas = new System.Drawing.Rectangle(100, 100, 400, 300);
        var parsedStrokes = PaintDrawer.ParseNormalizedStrokeJson(
            "```json\n{\"strokes\":[[[0.2,0.2],[0.8,0.2],[0.8,0.8]]]}\n```", customCanvas);
        Check(parsedStrokes is [{ Length: 3 }] &&
              parsedStrokes[0].All(pt => customCanvas.Contains(pt)),
            "PaintDrawer parses fenced normalized stroke JSON inside canvas bounds");
        Check(PaintDrawer.ParseNormalizedStrokeJson("not json", customCanvas) == null,
            "PaintDrawer rejects invalid stroke JSON safely");

        var sceneryStrokes = PaintDrawer.BuildColoredStrokes("natural scenary", new System.Drawing.Rectangle(0, 0, 900, 600));
        Check(sceneryStrokes.Count >= 60 && sceneryStrokes.Select(s => s.Color).Distinct().Count() >= 6 &&
              sceneryStrokes.Any(s => s.UseBrush) && sceneryStrokes.Any(s => !s.UseBrush),
            "PaintDrawer builds multi-color Brush+Pencil stroke-by-stroke natural scenery");
        foreach (string sub in new[] { "elephant", "house", "car", "flower", "butterfly" })
        {
            var colStrokes = PaintDrawer.BuildColoredStrokes(sub, new System.Drawing.Rectangle(0, 0, 900, 600));
            Check(colStrokes.Sum(s => s.Points.Length) >= 90 && colStrokes.Select(s => s.Color).Distinct().Count() >= 3,
                $"PaintDrawer builds detailed multi-color strokes for {sub} ({colStrokes.Count} strokes, {colStrokes.Sum(s => s.Points.Length)} pts)");
        }
        Check(PaintDrawer.BuildColoredStrokes("car", new System.Drawing.Rectangle(0, 0, 900, 600), "Blue")
              .Any(s => s.Color == "Blue"),
            "PaintDrawer honors explicit requested color override");

        Click(panel.TabChat);
        Console.WriteLine("PASS Skydive UI tab, integrated Google login, and voice confirmation flow");
    }
}
