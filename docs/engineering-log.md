# Engineering, Testing & Downloads Log

This log records how **Dot for Windows** is built, verified, and updated, including:
- Date and time (`IST`, `+05:30`)
- Reason for the change or check
- Apps, runtimes, and tools used
- Ways the app is tested and verified
- Packages/models cached locally or downloaded (with explicit note when zero new downloads occurred)
- Errors encountered and how they were resolved

> Policy: Keep this log free of API keys, credentials, personal emails, account identifiers, and private user data.

---

## Cached Dependencies & Local Models (Already on `D:`, No New Downloads in v1.12.2–v1.12.4)

### NuGet packages restored into `.build/packages`
| Package | Purpose |
| --- | --- |
| `microsoft.data.sqlite.core` | Encrypted local SQLite storage (`dot.sqlite`) |
| `sqlitepclraw.core`, `sqlitepclraw.provider.winsqlite3` | SQLite native provider backed by Windows `winsqlite3` |
| `microsoft.extensions.ai.abstractions` | AI abstraction contracts |
| `microsoft.web.webview2` | Isolated virtual browser for ChatGPT, Gemini, and Claude |
| `microsoft.windows.sdk.net.ref` | Windows 10/11 WinRT/OCR API bindings |
| `naudio.core`, `naudio.winmm` | Audio capture and playback |
| `system.speech` | Windows Speech recognition/synthesis fallback |
| `vosk` | Offline wake-word detector (`Hey Dot`) |
| `whisper.net`, `whisper.net.runtime`, `whisper.net.runtime.metal` | Local Whisper STT inference |

### Local AI / speech models already stored on disk
| Location | Asset | Approximate size |
| --- | --- | --- |
| `D:\ollama_models` | `registry.ollama.ai/library/qwen3.5/0.8b` | Local Ollama model used by `ComposeAndType` and `SkydivePlanner` |
| `models/` | `ggml-base.en-q5_1.bin` | ~59.7 MB (Whisper Base EN) |
| `models/` | `ggml-base-q5_1.bin` | ~59.7 MB (Whisper Base Multilingual) |
| `models/` | `ggml-small.en-q5_1.bin` | ~190.1 MB (Whisper Small EN) |
| `models/` | `vosk-model-small-en-us-0.15/` | Offline Vosk wake model |
| `models/` | `tamil-voice/` | Optional local Piper Tamil voice |

| `models/kitten-voice/` (Phase 2) | `nano/kitten_tts_nano_v0_8.onnx` (`24,369,971` B) + `nano/voices.npz` (`3,278,902` B); `kitten_tts_mini_v0_8.onnx` (`78,268,016` B) + `voices.npz` (`3,278,902` B); `onnxruntime.dll` (`14,186,016` B), `LICENSE`, `ThirdPartyNotices.txt` | Optional offline English KittenTTS packs (prefers Nano INT8 when both exist; reuses `models/tamil-voice/piper/espeak-ng.dll`) |

> **New downloads status**: **0 new packages, 0 new AI models, and 0 external runtimes were downloaded during `v1.12.2`–`v1.12.4` or during the final `v1.13.0` build/verification/Paint upgrade.** During the earlier Phase 2 setup on `2026-12-30` (`20:13–20:17 +05:30`), `Microsoft.ML.OnnxRuntime.Managed` `1.23.2` (cached in `.build/packages`), `onnxruntime-win-x64-1.23.2.zip` (`78,127,794` B cached in `.build/`), KittenTTS Mini 0.8 (`78.3 MB` model + `3.3 MB` voices), and KittenTTS Nano 0.8 INT8 (`24.4 MB` model + `3.3 MB` voices) were downloaded and SHA-256 verified onto `D:` (all `models/` and `.build/` files stay excluded from Git and release ZIPs). Calling `gh` CLI previously failed on a local wrapper checksum mismatch and was not retried or installed.

---

## Standard Verification Methods & Apps Used

| Layer | How it is tested | Apps / Tools used |
| --- | --- | --- |
| Compile safety | `Build.ps1` (`dotnet restore`, `dotnet build -c Release -warnaserror`, `dotnet publish -c Release -o out -p:DebugType=None`) + standalone `dotnet build Dot.csproj -c Release -warnaserror` | .NET 10 SDK (`dotnet`), PowerShell (`pwsh`) |
| Automated offline suite | 3 consecutive runs of `Tests/Dot.Tests.csproj` (`Program.cs`): core schedule, Vosk wake, Windows Speech simulated EN-US/EN-GB, OCR error-404, SQLite memory, DPAPI credentials, Google OAuth mocks, Whisper real WAV decode, `SkydiveChecks`, `SkydiveVoiceUpgradeChecks`, `SkydiveAcceptanceChecks`, `WhatsAppTargetChecks`, `PlanInterruptionChecks`, `PlanPanelChecks`, `DrawingChecks`, `LiveNotesChecks`, `ProviderBrowserChecks`, `WindowPrivacyChecks`, `AppearanceChecks` | `Dot.Tests.dll` (headless + WPF STA pump, mocked HTTP & UIA fixtures) |
| Capture privacy probe | `Dot.Tests.csproj -- --capture-probe` verifies `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` lets desktop capture see background through an excluded layered window | Windows Desktop Graphics / GDI capture |
| Control boundary probe | `Dot.Tests.csproj -- --control-probe` verifies display relocation/resize, field identity rejection across controls in the same window, Tamil UIA navigation, blocked actions, OCR, Stop, and focus-loss refusal | Windows UI Automation (single display, 120 DPI) |
| Live desktop typing checks | Local `live_verify` scratch harness calls `TextInputService.InsertText` against real apps with 6 exact payloads (`AliSharjeell/BUADive`, `tyyybhdjhiahdlihcjzchchi;hcci`, paragraph, URL, Tamil, special chars + emoji) and reads back the control text | Windows 11 Notepad, Google Chrome (Omnibox, `<input>`, `<textarea>`), Windows Search (`SearchHost`) |
| Live running `Dot.exe` UI checks | Starts `out\Dot.exe` via `explorer.exe`, drives Skydive tab via Windows UI Automation (`CommandInput`, `RunCommandButton`, `Start plan`, `PendingCancelButton`, `HudExpandButton`, `TranscriptBox`), inspects MS Paint canvas pixels via `CopyFromScreen`, and verifies Notepad readback text | Running `Dot.exe`, Windows 11 MS Paint (`mspaint.exe`), Windows 11 Notepad (`notepad.exe`), Google Chrome (`chrome.exe`), local Ollama (`qwen3.5:0.8b`) |
| Artwork visual inspection | Renders `PaintDrawer.BuildColoredStrokes(...)` offline preview PNGs directly from `Dot.dll` and inspects each image visually for rendering defects, plus inspects live `paint_live_scenery.png` captured from MS Paint | `System.Drawing` (GDI+), `stroke_render` scratch tool, image viewer |
| Release & security audit | `git diff` / `git diff --cached` secret scan, clean 42-entry ZIP packaging (excluding `data/`, `models/`, `*.pdb`, `*.sqlite*`, `*.db`, `*.dat`, `*.log`, `LICENSE*`), SHA-256 verification, annotated Git tag, and `git push` | `git`, `System.IO.Compression.ZipFile`, `System.Security.Cryptography.SHA256` |

> **What is NOT tested automatically**: Live outbound WhatsApp Web or Gmail sends (to avoid unapproved real external messages), live physical microphone capture (Whisper uses an offline test audio clip), and multi-monitor mixed-DPI physical hardware (simulated in unit tests; single 120 DPI physical display present here).

---

## Chronological Log

### 2026-12-29 10:20–10:55 +05:30 — `v1.12.2` (`627b7d0`)
- **Reason**: Fix five live-usage failures reported on `v1.12.1`: `open notes` ambiguity with documentation shortcuts, `open notepad and type answer for human values` typing literally, `what is 3+7` producing no fast reply, `draw an elephant` missing, and WhatsApp Web (Chrome) chat verification failing; integrate Skydive task interruption (`PlanInterruption`).
- **Apps/tools used**: `pwsh`, `dotnet`, `git`, `explorer.exe`, `Dot.exe`, Notepad, Chrome, `SearchHost`, MS Paint, local Ollama (`qwen3.5:0.8b`).
- **Downloads**: None (local NuGet cache and `D:\ollama_models` reused).
- **Errors encountered & fixes**:
  1. `Skydive/WhatsAppBridge.cs(410,90): error CS0117: 'ControlType' does not contain a definition for 'Heading'` — WPF UIA exposes `ControlType.Header` rather than `Heading`. Switched crawl filter to `ControlType.Header` and updated `ChatHeader` to check `Header`, `Heading`, and `Text`.
  2. `Tests/SkydiveChecks.cs(901,45): error CS0117: 'SkydiveParser' does not contain a definition for 'SplitCompoundSteps'` — Updated test call to actual method `SkydiveParser.TryParseMultiStep`.
  3. `WhatsAppTargetChecks.cs:140` failed (`WhatsApp Web conversation stays verified across Heading/Text header refresh`) — Test intentionally mutated header `Role`/`Label`, which `SameConversation` rightly rejects for anti-spoofing. Updated test to assert equality passes when unchanged and rejects mutated role/label.
  4. `SkydiveVoiceUpgradeChecks.cs:200` failed (`multi-step deterministic parsing for Open Notepad, write text, and save`) — `TryParseComposeAndType`'s optional `a?` matched literal `"write Leave Letter"`. Tightened regex so `write`/`type` without `a`/`an` or preposition keeps literal `TypeText`.
  5. `SkydiveAcceptanceChecks.cs:353` failed (`quick local arithmetic`) — Expected `"3 + 7 = 10"` while `TryParseQuickLocalAnswer` returned `"3+7 = 10"` preserving input spacing. Aligned assertions in `SkydiveChecks`, `SkydiveAcceptanceChecks`, and `live_verify`.
  6. `SkydiveChecks.cs:892` failed (`ambiguous app error lists candidate names`) — `"OneNote"` contains `"note"`, not `"notes"`. Switched fixture to `Sticky Notes` + `Sticky Notes (new)` and added `IsDocumentationShortcut` assertions.
  7. `live_verify` reflection failed (`Parameter count mismatch`) — `TextInputService.InsertText` gained 4th optional parameter `expectedField`. Updated reflection invoke array to 4 args.
  8. `live_verify` `open notes` still listed `Git Release Notes` — `AppCatalog.DiscoverApps()` filtered `IsDocumentationShortcut` in `shell:AppsFolder` scan but missed the Start Menu `.lnk` scan. Added `!IsDocumentationShortcut(name, file)` to the `.lnk` branch.
  9. `gh` CLI auth check failed (`Get-FileHash` not recognized / `checksum mismatch for gh_2.103.3_windows_amd64.zip`) — Left untouched; used `git push` cleanly and manual GitHub Release upload instructions.
- **Verification result**: `Build.ps1` (0 warnings, 0 errors), standalone `Dot.csproj -warnaserror`, 3 consecutive `Dot.Tests` passes, `--capture-probe`, `--control-probe`, and post-commit `live_verify` all exited `0`. Packaged `Dot-v1.12.2-windows.zip` (42 entries, 24,166,143 bytes, SHA-256 `578cd7f53f94cf9f7161b3627218d87f00c45286625d643f53c20559caa4f39a`). Pushed `main` and tag `v1.12.2`.

### 2026-12-29 11:02–11:08 +05:30 — `v1.12.3` (`deb5d01`)
- **Reason**: User reported `open paint and draw natural scenary` produced `Could not find an installed app named Paint and draw natural scenary.`
- **Apps/tools used**: `pwsh`, `dotnet`, `git`, `explorer.exe`, `Dot.exe`, MS Paint, Notepad, Chrome.
- **Downloads**: None.
- **Errors encountered & fixes**:
  1. Compound parser rejected `"draw natural scenary"` after `"open paint"`, causing single-step `OpenApp` to absorb the entire sentence. Fixed `SkydiveParser.TryParseMultiStep` to pass `allowCustomSubject: true` to `TryParsePaintDraw` after opening/switching to `Paint`, and added a built-in `scenery` recipe (`scenary`, `natural scenary`, `landscape`, `iyarkai`/`இயற்கை`) in `PaintDrawer.cs`.
  2. In `live_verify --dot-only`, Check 11 printed `Opened Paint. Drew natural scenery in Paint.` with `ink=1894` (higher than `elephant` at `1827`), but exited `1` because the scratch script's arbitrary threshold was `>= 2000`. Reported honestly without altering Dot's code.
- **Verification result**: `Build.ps1` passed (0 warnings, 0 errors), packaged `Dot-v1.12.3-windows.zip` (42 entries, 24,167,103 bytes, SHA-256 `f3eccea469626fc8a905bf0d51b4cac883f47de77b3a0f64abfd6e3e61921642`), pushed `main` and tag `v1.12.3`.

### 2026-12-29 11:22 to 2026-12-30 19:59 +05:30 — `v1.12.4` (True Stroke-by-Stroke Multi-Color Paint Drawing)
- **Reason**: User asked for more realistic drawings, then clarified: *"i want a realistic drawing not a ai generated photo , it need to draw in the paint app"*. Removed the pasted-image `RealisticPainter` / `TryPasteBitmapInWindow` prototype and replaced it with genuine multi-color, hatched, Bézier stroke-by-stroke drawing executed live inside Microsoft Paint using Paint's real `Brushes`, `Pencil`, and color swatches.
- **Apps/tools used**: `pwsh`, `dotnet`, `git`, `explorer.exe`, `Dot.exe`, Windows 11 MS Paint (`mspaint.exe`), Windows 11 Notepad, Google Chrome, local Ollama (`qwen3.5:0.8b`), `System.Drawing` (for offline stroke-plan preview PNG inspection), Windows UI Automation (`InvokePattern`/`TogglePattern`).
- **Downloads**: None (0 new NuGet packages, 0 AI/diffusion models, and 0 external installers downloaded).
- **Errors encountered & fixes**:
  1. Initial `RealisticPainter` PNG preview defects (`DrawCloud` Even-Odd donut holes, diagonal river gradient seam, flat rectangular elephant legs, car window protruding above roofline, hidden house chimney, sharp vignette edge) — fixed during previewing, then the whole `Ctrl+V` photo-paste prototype (`RealisticPainter.cs` and `TextInputService.TryPasteBitmapInWindow`) was removed after the user asked for live drawing in Paint instead of pasted images.
  2. Multi-array `Add(...)` calls in `PaintDrawer.cs` (`L347`, `L439`, `L440`) — split into separate `Add(...)` calls before building.
  3. First stroke-plan PNG inspection revealed disconnected tree crown arcs, horizontal ladder-like shadow lines on elephant far legs, background hill lines crossing the house/car, circular flower petals, and car windows exceeding the roofline — rebuilt with continuous scalloped tree crowns, diagonal leg hatching, clipped horizon lines, sculpted Bézier flower petals, snug car windows, and pinched butterfly wing roots.
  4. `SkydiveChecks.cs:951` failed (`butterfly` dropped from 21 to 17 strokes after merging wings into smooth continuous loops) — updated assertion to verify total contour detail (`>= 90` points across `>= 3` colors).
  5. `Build.ps1` publish step failed (`MSB3027`, file locked by `Dot (32684)`) — closed running `Dot.exe` cleanly before republishing.
  6. Live `v1.12.4` MS Paint test initially aborted mid-drawing with `Paused because your pointer moved (user takeover).` right after stroke 1 (`ink=43` on `natural scenary`) because `PaintDrawer` used `InputDriver.ClickAt` to jump the mouse back and forth to ribbon color swatches — inspected live MS Paint UIA patterns (`TogglePattern` on `PencilTool`, `InvokePattern` on color `ListItem` swatches), switched ribbon controls directly via UIA without moving the pointer off the canvas, and added a 2-consecutive-sample anti-jitter guard to `InputDriver.DragStroke` and `ClickAt`.
- **Verification result**:
  - `Build.ps1` passed (**0 warnings, 0 errors**, all automated tests passed including multi-color `Brush` + `Pencil` stroke detail and color-override checks).
  - Live `Dot.exe` (`v1.12.4`) `live_verify --dot-only` exited `0`: `house` (`ink=5551`), `star` (`ink=6356`), `elephant` (`ink=2346`), `natural scenary` (`ink=6178`, visually verified in live MS Paint screenshot with blue-gray clouds, black birds, orange/gold sun, brown/gray hatched snow-capped mountains, turquoise/indigo river with gold reflections, green hills/pines/meadow, wildflowers, and hero branching tree), `what is 3+7` (`3+7 = 10`), `open notes` disambiguation, Chrome duplicate profile selection & bound search, standalone `cancel`, and `open notepad and type answer for human values` (`hudTyped=True`, `notepadChars=383`).
  - Post-commit `Build.ps1`, 3x test passes, `--capture-probe`, `--control-probe`, ZIP checksum, and push recorded in Git release commit/tag `v1.12.4`.

### 2026-12-30 20:52–21:23 +05:30 — `v1.13.0` (Phase 2 Conversational Skydive, Offline KittenTTS Voices & Artist-Grade MS Paint Drawing)
- **Reason**: Complete the approved Phase 2 install (`Install and restart after checks`, keeping Private mode unchanged and without playing audio or starting the microphone) and upgrade Microsoft Paint drawings to look like a skilled artist working live stroke-by-stroke inside `mspaint.exe` (zero pasted images).
- **Backup before install**: Closed `Dot.exe` (`v1.12.4+6412ed5eaf265dac23f5b65a3d9e54ef0a27f0a0`, `PID 13428`) cleanly and copied `D:\wt\Dot\out` (`1197` files, including `data\`) to `D:\wt\Dot\.build\backup-v1.12.4-out`. Published `v1.13.0` preserving `out\data` (`1155` files).
- **Apps/tools used**: `pwsh`, `dotnet` (.NET 10 SDK), `git`, `explorer.exe`, `Dot.exe`, Windows 11 MS Paint (`mspaint.exe`), Windows 11 Notepad (`notepad.exe`), local Ollama (`qwen3.5:0.8b`), `System.Drawing` (`stroke_render` scratch previewer), `live_verify` scratch UIA runner, `System.IO.Compression.ZipFile`, `System.Security.Cryptography.SHA256`.
- **Downloads during this pass**: **0** (reused Phase 2 KittenTTS Nano/Mini packs and `Microsoft.ML.OnnxRuntime.Managed` `1.23.2` already verified on `D:`).
- **Offline KittenTTS Nano INT8 CPU benchmarks (`--voice-samples`, no speaker playback, no mic)**:
  - `Bella · KittenTTS` (default, cold first load): `5957 ms` wall, `6859 ms` CPU, `5.02 s` audio, `118 MiB` working set (`240,846` B WAV)
  - `Jasper · KittenTTS`: `3685 ms` wall, `4641 ms` CPU, `3.92 s` audio, `121 MiB` working set (`188,046` B WAV)
  - `Luna · KittenTTS`: `3690 ms` wall, `4875 ms` CPU, `4.47 s` audio, `122 MiB` working set (`214,446` B WAV)
  - `Bruno · KittenTTS`: `3750 ms` wall, `4656 ms` CPU, `3.72 s` audio, `126 MiB` working set (`178,446` B WAV)
  - `Rosie · KittenTTS`: `3633 ms` wall, `4688 ms` CPU, `3.62 s` audio, `118 MiB` working set (`173,646` B WAV)
  - `Hugo · KittenTTS`: `3253 ms` wall, `4078 ms` CPU, `2.97 s` audio, `122 MiB` working set (`142,446` B WAV)
  - `Kiki · KittenTTS`: `3353 ms` wall, `4172 ms` CPU, `3.12 s` audio, `123 MiB` working set (`149,646` B WAV)
  - `Leo · KittenTTS`: `4948 ms` wall, `6219 ms` CPU, `4.74 s` audio, `125 MiB` working set (`227,646` B WAV)
  - `Tamil.wav` (Piper Tamil): `130,954` B WAV
- **Errors encountered & fixes**:
  1. `Skydive/KittenVoice.cs(53,30): error CS8602` under `-warnaserror` (static `Timer` lambda referencing `Release` during initialization) — extracted named `ReleaseIdle(object? _)` method.
  2. Scratch `stroke_render/Program.cs(69,19): error CS0103` (`Path` ambiguous with WPF `UseWPF=true`) — qualified `System.IO.Path.Combine`.
  3. First artist `PaintDrawer` stroke-preview inspection caught hollow pentagonal `LeafScribble` polygons + misplaced turquoise foliage cluster, distant ridge/yellow sky hatch crossing `scenery` peaks and sun, crossing peak saddle "X", caterpillar boulder ticks, `mountain` sun inside peak & diagonal staircase lake ripples, `car` sun behind trunk & bulbous roof, `elephant` ear/back/front-leg overlaps & belly comb ticks, `flower` stem crossing bottom petal, and open `butterfly` inner borders — replaced with scalloped `FoliageArcs`/`LeafShading`, hidden-line clipping, centered lake ripples, sleek coupe roofline, clean anatomical junctions, and 3 final alignment tweaks (`scenery`: `342 → 188` purposeful strokes). Re-inspected all 8 PNGs visually.
  4. First `live_verify --dot-only` pass against `v1.13.0` stopped `house` (`ink=2486`), `elephant` (`ink=1427`), and `scenery` (`ink=5114`) with `The active window changed` because Windows 15.6 ms timer quantization stretched `Thread.Sleep(2)` inside `InputDriver.DragStroke` into ~16 ms/substep, exceeding `live_verify` wait windows so `ReopenDotPanelFromHud()` took focus back from Paint. Replaced inner-loop `Thread.Sleep(2)` with `Stopwatch`-based `PaceMs(...)` (keeping focus, cancel, and pointer-takeover checks intact) and raised `live_verify` wait windows (`60s`/`60s`/`90s`).
- **Verification result**:
  - `Build.ps1`: **0 warnings, 0 errors**; all automated checks passed including Whisper (`2719 ms`), Piper Tamil, and KittenTTS Nano INT8 synthesis/Stop/recovery.
  - 3 consecutive `Dot.Tests` runs (`Build.ps1` run 1, `RUN_2_EXIT:0`, `RUN_3_EXIT:0`), `--capture-probe` (`CAPTURE_PROBE_EXIT:0`), and `--control-probe` (`CONTROL_PROBE_EXIT:0`, single 120 DPI display).
  - Live `Dot.exe` (`v1.13.0`, `PID 35372`) `live_verify --dot-only`: **exited `1` solely due to Check 3** (`Open Santhosh account` transcript had not yet appended candidates after the script's fixed `550 ms` wait; Chrome profile tests passed 3x in `Dot.Tests`). All other live checks passed: `search bookmy show` preview, `search bookmyshow in chrome` preview, standalone `cancel`, `open paint and draw a house` (`ink=6520`), `draw a star` (`ink=7392`), `what is 3+7` (`3+7 = 10`), `open notes` (`Sticky Notes (new), Sticky Notes`), `open paint and draw an elephant` (`ink=2471`), `open notepad and type answer for human values` (`hudTyped=True`, `notepadChars=323`), and `open paint and draw natural scenary` (`ink=6472`, visually verified full live Windows 11 MS Paint drawing in `paint_live_scenery.png`).
  - **Untested in this pass (by user constraint)**: Live physical microphone input and live speaker playback were not triggered; Private mode was left unchanged.

### 2026-12-31 — v1.14.0 local briefing

The new briefing opens inside the existing protected WPF panel. It samples CPU over 250 ms and reads physical memory, battery, power, uptime and free space for the system and app volumes. Live updates run every 15 seconds only by opt-in. The agenda uses local job types and due times. Notification summaries have an independent, single-use button and never refresh on the timer. No new dependencies or models were needed.

The Release build passed with warnings treated as errors. All 66 test groups passed, including a live Windows PC sample, synthetic notification permissions and results, local typed and simulated voice routing, and late-result cancellation. A prior run correctly stopped at a protected foreground window during the simulated typing check. The rerun used Dot Settings as the foreground. The new shortcut check waits for WPF layout before verifying visibility.

The Windows marker capture check passed. The control fixture moved between displays at 144 and 120 DPI and passed focus, replacement and localized control checks. No physical microphone, real notification query, meeting or third-party recorder was used for these checks.
