# Changelog

All notable releases of **Dot for Windows** are documented here.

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
