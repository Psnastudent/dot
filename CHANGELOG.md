# Changelog

All notable releases of **Dot for Windows** are documented here.

## v1.14.0 — Local PC and work briefing

- Open **Routines → My briefing** or ask in local Chat or Skydive in English, Tamil or Tanglish.
- Check CPU, RAM, battery, power, uptime and free space on the Windows and Dot drives. Optional 15-second updates stop when the briefing closes.
- Review the next three scheduled routines and see which ones are waiting for access. The briefing does not run jobs.
- Choose **Show counts once** to request a read-only notification summary from Windows. Counts stay in the panel and are excluded from model input, spoken replies and saved history.

## v1.13.0 — Skydive conversation and offline voices

- Eight optional English KittenTTS voices run locally on CPU. The default install uses Nano INT8. Existing Windows voice selections, Tamil Piper and Private mode remain available.
- Voice settings include English and Tamil samples, a Stop button and the existing speed control. Samples respect mute and Private mode.
- Local conversation understands more spoken language switches and short follow-ups. Built-in Tanglish replies can use Tamil pronunciation while keeping the romanized text on screen.
- Speech waits for phrase boundaries and prepares the next phrase during playback. Automatic headset interruption is restricted to continuous local Chat. Commands retain explicit plan interruption.
- Upgraded `PaintDrawer` illustrations (`scenery`, `elephant`, `house`, `car`, `flower`, `butterfly`, `tree`, `mountain`, `cat`, `fish`, `bird`, `boat`, `rocket`, `apple`, `sun`, `star`, `heart`, `smiley`) to cleaner artist-style multi-color stroke-by-stroke line work inside Microsoft Paint: smooth scalloped foliage lobes, curved leaf/bark/belly contour shading, hidden-line-clipped alpine peaks and sun, centered lake reflections, fastback car proportions, and zero pasted images.
- Replaced timer-quantized `Thread.Sleep(2)` inner-loop pacing inside `InputDriver.DragStroke` with `Stopwatch`-based `PaceMs(...)` so detailed MS Paint drawings complete smoothly while preserving foreground-focus, cancellation, and pointer-takeover stops.

## v1.12.4 — Detailed Multi-Color Stroke-by-Stroke Paint Drawings
- **True In-Paint Multi-Color Drawing (`PaintDrawer`, `InputDriver`)**: Draws detailed, organic, cross-hatched artwork live **stroke-by-stroke inside Microsoft Paint** using Paint's real `Brush` and `Pencil` tools and cached UIA color swatches (`Black`, `Gray`, `Dark red`, `Red`, `Orange`, `Gold`, `Yellow`, `Light yellow`, `Green`, `Turquoise`, `Light turquoise`, `Blue-gray`, `Indigo`, `Brown`) — no image or photo pasting.
- **Upgraded Realistic Sketch Recipes (`PaintDrawer`)**: Rebuilt `scenery`, `elephant`, `house`, `car`, `flower`, `tree`, `butterfly`, `mountain`, `cat`, `fish`, `bird`, `boat`, `rocket`, `apple`, `sun`, `star`, `heart`, `smiley`, and geometry with smooth cubic-Bézier contours, shadow cross-hatching, snow caps, river ripples, bark texture, roof shingles, window glare, alloy wheel spokes, and color override support.
- **Smoother Live Stroke Timing (`InputDriver`)**: Tuned `DragStroke` pacing so rich multi-layer sketches render smoothly inside MS Paint while preserving foreground focus, cancel, and pointer-takeover stops.

## v1.12.3 — Natural Scenery & Compound Paint Draw Fix
- **Compound `open paint and draw <subject>` Parsing (`SkydiveParser`)**: Allowed `draw`/`sketch`/`paint` clauses that follow `open paint` or `switch to paint` in multi-step commands to accept custom subjects (e.g. `open paint and draw a dinosaur`, `open paint and draw natural scenary`) instead of falling back to `OpenApp("Paint and draw ...")`.
- **Built-in Scenery Drawing (`PaintDrawer`)**: Added a built-in `scenery` vector recipe (sun with rays, layered mountains with snow caps, winding river, foreground hill, tree, and flying birds) matching `scenery`, `scenary`, `natural scenery`, `natural scenary`, `nature`, `landscape`, and Tamil `iyarkai`/`இயற்கை`.

## v1.12.2 — Notes Disambiguation, Compose & Type, Quick Math, Paint AI Fallback, WhatsApp Web UIA & Task Interruption
- **Clean App Catalog & Explicit Disambiguation (`AppCatalog`)**: Filtered non-application documentation shortcuts (`.html`, `.htm`, `.txt`, Release Notes) out of app discovery so `open notes` no longer collides with documentation files, and updated ambiguity prompts to list matching candidate app names explicitly.
- **Compose & Type + Instant Local Arithmetic/Time (`SkydiveAction`, `SkydiveParser`, `SkydiveOrchestrator`, `ActionPolicy`, `PlanInterruption`)**: Added explicit `ComposeAndType` intent so requests like `open notepad and type answer for human values` draft clean plain text locally via Ollama and insert it through `TextInputService` (while preserving exact verbatim `type <literal>` commands), plus 0 ms deterministic math (`what is 3+7`) and date/time answers without cold LLM startup delay.
- **Richer Paint Shapes & Bounded AI Polyline Fallback (`PaintDrawer`, `SkydiveOrchestrator`)**: Added crisp built-in vector stroke recipes (`elephant`, `flower`, `car`, `fish`, `cat`, `bird`, `boat`, `rocket`, `mountain`, `apple`, `butterfly`) and a bounded Ollama normalized-stroke JSON fallback with strict canvas clamping for arbitrary subjects (`draw a dinosaur in paint`).
- **WhatsApp Web (Chrome) UIA & Recipient Verification (`WhatsAppBridge`)**: Added Chrome WhatsApp Web tab focusing, dedicated high-cap WebView UIA inspection, spaced/boilerplate header normalization (`Heading`/`Text`), nested chat row deduplication, `"Type to <Name>"` composer verification, and ContentEditable insertion fallback while keeping anti-spoofing guarantees intact.
- **Skydive Task Interruption (`PlanInterruption`)**: **Step once** runs the first reviewed step and pauses; **Pause plan** waits for the current step to finish and lets a new command take priority; **Review & resume** re-checks session, permissions, destination window, and Windows UIA field identity before continuing up to four queued plans; **Discard** drops the latest paused plan and **Stop** clears all paused plans.

## v1.12.1 — Windows 11 Paint, Drawing & Cancel Fixes
- **Standalone & Tanglish Cancel (`SkydiveParser`, `SkydiveTanglish`, `SkydiveOrchestrator`)**: Handled `cancel`, `never mind`, `abort`, `cancel pannu`, and `vendam` directly across idle, clarification, overlay, and multi-step states so cancelling never falls back to local LLM error replies.
- **Windows 11 Paint Launching (`DesktopApps`, `Requests`, `AppCatalog`)**: Resolved Store/MSIX Paint via `%LOCALAPPDATA%\Microsoft\WindowsApps\mspaint.exe` and `shell:AppsFolder` when `System32\mspaint.exe` is absent, prevented missing default paths from shadowing `shell:AppsFolder` entries, and stopped `AppCatalog.MatchEntry` from truncating compound commands (`open paint and draw a house`).
- **Real Paint Canvas Drawing (`PaintDrawer`, `InputDriver`)**: Added safe, bounded UIA-guided canvas drag strokes (`DragStroke`) supporting `open paint and draw a house` and single-step Paint drawings (`house`, `star`, `circle`, `square`, `rectangle`, `triangle`, `heart`, `smiley`, `tree`, `sun`, and Tanglish equivalents) while keeping Dot's diagram workspace routing intact.

## v1.12.0 — Intelligent Skydive Computer-Use Upgrade
- **Fixed Web Search & Tanglish Parser**: Generalized `SkydiveParser.TryParseWebSearch` and `SkydiveTanglish` so queries like `search google for weather in chennai`, `search bookmy show`, `search bookmyshow in chrome`, `search for Python tutorials`, `google artificial intelligence`, and `find a website about satellite technology` strip command/engine prefixes cleanly without corrupting the query.
- **Reliable Text Input (`TextInputService`)**: Added multi-strategy text insertion (UIA `ValuePattern` for empty single-line fields, STA clipboard paste with safe clipboard snapshot/restore, and `VK_PACKET` per-character + child UI thread `WM_NULL` sync) with focused-control verification, readback checking, single-pass recovery on mismatch, and strict literal payload preservation (`AliSharjeell/BUADive`, URLs, Tamil text, special characters, and emojis).
- **Universal Browser Control (`BrowserControlService`)**: Added encoded search URLs across Google, Bing, DuckDuckGo, YouTube, GitHub, Wikipedia, Amazon, Flipkart, and site-specific searches; safe URL opening bound to the active/selected Chrome profile; back/forward/refresh; named tab switching; find-on-page (`Ctrl+F`); and UIA search-result discovery (`list results`, `open the first result`).
- **Chrome Duplicate Profile & Ordinal Selection**: Exposed tied display names in Chrome `Local State` and UIA picker cards with 1-to-1 numbered options (`1. Santhosh (#1), 2. Santhosh (#2)`), deduplicated overlapping UIA cards, preserved ordinal replies (`Third account`, `3rd account`, `Number three`, `The second one`, `Guest mode`), and bound the chosen `ChromeProfileInfo` directory into session context.
- **Conversational Session Memory (`SkydiveSessionContext`)**: Added thread-safe in-memory tracking for active app/browser, selected Chrome profile directory/window, last search, clarified choices, and numbered screen elements so follow-up commands reuse context automatically.
- **Overlay Annotations & Closed-Loop Observation**: Extended `OverlayWindow` with click-through circles, directional arrows, and numbered control badges; added `WindowControl` (minimize/maximize/restore/snap), horizontal scroll, safe user-folder/document opening (`FileAction`), and closed-loop post-step verification & bounded recovery (`ExecuteActionWithLoopAsync`).

## v1.11.0
- Added Skydive workspaces (Live Notes, editable SVG/PNG/Mermaid Drawing, Documents), enhanced UWP/tab/window close resolution (`AppCatalog.ResolveClose`), Chrome `Local State` profile resolution, `SkydiveContextCorrector`, `VisualSettler` verification, and Tamil/Tanglish ASR normalization (`71f6615`).

## v1.10.0
- Integrated Skydive conversation routing, physical-DPI/display UIA validation, `ActionPolicy` confirmation stamps, and offline acceptance test coverage (`e0c9a92`).
