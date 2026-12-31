<div align="center">

# Dot for Windows

**Privacy-first Windows desktop assistant with offline Skydive voice control (English & Tamil/Tanglish), capture-excluded UI, local Ollama chat, and an isolated virtual browser for ChatGPT, Gemini & Claude.**

[![Build Dot](https://github.com/Psnastudent/dot/actions/workflows/ci.yml/badge.svg)](https://github.com/Psnastudent/dot/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0%20Windows-512BD4?logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D4?logo=windows)](https://github.com/Psnastudent/dot/releases)
[![Release](https://img.shields.io/github/v/release/Psnastudent/dot?display_name=tag&color=6E56CF)](https://github.com/Psnastudent/dot/releases)

[Watch Walkthrough](#walkthrough) · [Features](#features) · [Quick Start](#quick-start) · [User Guide](docs/guide.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md)

</div>

---

## Walkthrough

<div align="center">

[![Watch the 84-second Dot walkthrough](docs/media/dot-preview.png)](https://github.com/Psnastudent/dot/blob/main/docs/media/dot-walkthrough.mp4)

**[Download 84s MP4 Walkthrough](https://raw.githubusercontent.com/Psnastudent/dot/main/docs/media/dot-walkthrough.mp4)** · [Captions (WebVTT)](docs/media/dot-walkthrough.vtt) · [Full User Guide](docs/guide.md) · [Offline Tamil Voice Setup](docs/tamil-voice.md)

</div>

Dot opens cleanly from a floating desktop orb or `Ctrl + Shift + Space`, organizes everything into **4 streamlined tabs** (**Chat**, **Skydive**, **Routines**, **Settings**), and runs reliably on modest laptops (tested on Intel Core i3 12th Gen, 8 GB RAM).

---

## Features

Open **Settings → Appearance** to choose **Follow Windows** (default), **Light** or **Dark**. The same choice applies immediately to Chat, Skydive, Routines, Settings, the mini panel and Dot’s dialogs. Dot remembers it on this PC. Websites keep their own appearance.

### 1. Chat & Isolated Virtual Browser (`Chat`)
Switch providers from the bottom composer selector without cross-leaking local drafts or files:
- **Local (Ollama)**: Private on-device chat with conversation follow-ups, encrypted SQLite personal memory (`Remember that …`, `Show my memories`), smart routine creation, and **Share screen** region OCR/vision.
- **ChatGPT / Gemini / Claude**: Sign into your own accounts inside Dot's isolated WebView2 virtual browser (`chatgpt.com`, `gemini.google.com`, `claude.ai`).
- **Take screenshot**: Instantly hides Dot, captures the full display (automatically blocking sensitive banking/password/private windows via `ScreenSafety`), and attaches the image directly into the open provider chat box.
- **Attach screenshot & Watch window**: Pick PNG/JPEG files with zoom preview before attaching, or verify Gmail identity for **Watch window** (`Approve & attach` per snapshot).

### 2. Skydive Hands-Free Voice Automation (`Skydive`)

**Voice and conversation**. [Set up KittenTTS](docs/kitten-voice.md) for eight offline English voices. In **Settings → Voice & automation**, choose a spoken voice and use **Preview** or **தமிழ் · Tamil**. Tamil speech uses the separate local Piper pack. Private mode silences both. In **Skydive → Chat only**, try “Tamil la pesu” or “I can’t focus”, then answer the follow-up. Continuous conversation and hands-free interruption are optional.

**Pause and resume a plan** in local Commands mode. Choose **Step once** in a plan preview, or use **Pause plan** while it runs. Run a different command, return to the original app, then choose **Review & resume** to approve only what remains. [Try a two-step example](docs/guide.md#interrupt-and-resume-a-plan).

The local development build includes [Skydive workspaces and a hands-on test guide](docs/skydive-upgrade.md), [review findings](docs/skydive-validation.md) and [speech measurements on the i3](docs/skydive-speech-evidence.md). The linked release and walkthrough above predate this upgrade.

**Start with Test voice.** Recognition of real Tamil and mixed speech was unreliable in the small replay set. Use typed input for important details. Skydive requires a button click to approve messages and close requests.

Built for low-resource Windows PCs using local Whisper (`ggml-base.en-q5_1.bin` / multilingual Tamil+English `ggml-base-q5_1.bin` / high-accuracy `ggml-small.en-q5_1.bin`) and Windows Speech fallback:
- **English, Tamil & Tanglish computer use**: Understands desktop, browser, window, folder, and file commands (`Open Chrome`, `Open Santhosh account` -> numbered duplicate profile selection -> `The second one`, `Search BookMyShow`, `Open the first result`, `Chrome open pannu`, `BookMyShow search pannu`, `Third account ah open pannu`, `Intha tab ah close pannu`, `Konjam keela scroll pannu`, `Notepad la type pannu ...`) with session memory and verified literal typing (`TextInputService`).
- **Safe dry-run & human approval gates**: **Test voice** displays what Dot heard without running actions; WhatsApp, Gmail, Calendar writes, and AI browser sends pause at **Confirm before sending** (`Approve & Send` / `Cancel` in C#).
- **Name teaching & quick contacts**: Fix recurring speech-to-text spellings (`Teach a name`) and disambiguate matching contacts (`Quick contacts`).
- **Local Tamil TTS (optional)**: Read Tamil replies aloud offline via Piper (`InstallTamilVoice.ps1`, see [docs/tamil-voice.md](docs/tamil-voice.md)).

### 3. My briefing (`Routines`)

In local mode, ask “How is my laptop?”, “இன்று என்ன வேலை?” or “notifications kaatu”. **Routines → My briefing** shows CPU, memory, battery, disk space and upcoming routines. **Live · 15 s** updates the PC and schedule while the page is open. Windows notification counts require a separate click each time. [Try the briefing and check its privacy controls](docs/guide.md#my-briefing).

### 4. Privacy & Meeting Safety (`Settings`)
- **Capture-excluded windows (`Private: ON`)**: Applies `SetWindowDisplayAffinity` (`WDA_EXCLUDEFROMCAPTURE`) across Dot windows and popups and verifies with `GetWindowDisplayAffinity`. Always test in your meeting software preview (`Private window` section in [docs/guide.md](docs/guide.md#private-window)).
- **Skydive settings category**: Centralized inside **Settings → Skydive settings** with **Google Login & Gmail Setup** (`Import JSON`, granular Read/Send/Calendar toggles) and **Voice & automation** (continuous mode, spoken replies, desktop control, noise-rejection voice focus, voice picker, speech speed).
- **DPAPI & Windows Credential Manager**: Local memory facts, preferences, and tokens stay encrypted per Windows user (`dot.sqlite`, DPAPI `.dat`, and Windows Credential Manager).

---

## Quick Start

### Option A — Download Windows Release
1. Download the latest Windows release archive from [GitHub Releases](https://github.com/Psnastudent/dot/releases).
2. Extract to a private folder on `D:` (for example `D:\wt\Dot\out\`).
3. Run `Dot.exe` (a second launch brings the running orb/panel forward).

### Option B — Build from Source
Requirements: **Windows 10 build 19041+**, **.NET 10 SDK**, and local models placed under `D:` ([full install steps](docs/guide.md#install-and-build)).

```powershell
Set-Location -LiteralPath 'D:\wt\Dot'
.\Build.ps1
.\out\Dot.exe
```

Optional runtime checks:
```powershell
dotnet run --project .\Tests\Dot.Tests.csproj -c Release --no-build -- --capture-probe
```

---

## Keyboard Shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl + Shift + Space` | Open/close panel and floating orb (privacy toggle) |
| `Ctrl + Alt + Space` | Toggle Chat panel |
| `Ctrl + Alt + V` | Start or stop Skydive voice control |
| `Ctrl + Alt + H` | Hide or restore all Dot windows |
| `Ctrl + M` | Dictate a Chat request |
| `Ctrl + Shift + S` | Capture a screen region in Local Chat |
| `Esc` | Stop active Skydive/Watch task or collapse panel |

---

## Repository Structure

```text
Dot/
├── Assistant/     # Local Ollama runner, server lifecycle & bounded conversation state
├── Capture/       # Region picker, full-display capture, Windows OCR & ScreenSafety
├── Core/          # SQLite encrypted Knowledge store, schedules, DPAPI utilities
├── Google/        # Desktop OAuth loop, Gmail & Google Calendar bridges
├── Online/        # Outbound text payload helpers & isolated test doubles
├── Skydive/       # Whisper VAD/decoder, Tanglish/phonetics parser, HUD, Virtual Browser & Settings UI
├── Tests/         # Offline UI, privacy, Skydive voice, Tamil routing & capture probe checks
├── Wake/          # Offline Vosk "Hey Dot" detector & local recognition
├── docs/          # User guide, Tamil voice setup & rendered MP4 walkthrough
├── Build.ps1      # Restore, -warnaserror Release build, test runner & publish to .\out
└── Dot.csproj     # .NET 10 WPF + WinForms desktop target
```

---

## Community & Policies

- [User Guide](docs/guide.md) — detailed walkthrough of privacy checks, Ollama models, Skydive commands, and Google setup
- [Changelog](CHANGELOG.md) — release history and computer-use upgrade notes
- [Engineering, Testing & Downloads Log](docs/engineering-log.md) — dated log of tests, apps used, cached/downloaded dependencies, and errors fixed
- [Contributing](CONTRIBUTING.md) — local test suite, style rules, and PR verification checklist
- [Security Policy](SECURITY.md) — private vulnerability reporting and security boundaries
