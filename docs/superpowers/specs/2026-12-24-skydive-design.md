# Skydive Voice Automation for Dot — Design Spec

**Date:** 2026-12-24  
**Target Workspace:** `D:\wt\Dot` (.NET 10 WPF on Windows 10/11)  
**Target Hardware:** Intel Core i3-1215U (6 cores / 8 threads, 7.75 GB RAM, integrated UHD graphics, `D:\` SSD)

---

## 1. Intent & Why

Dot already provides a privacy-first local assistant (`Chat`, `Routines`, `Tools`, `Online`, `Settings`) with strict sandboxing, `"Hey Dot"` Vosk wake detection, Windows SAPI dictation, local Ollama (`qwen3.5:0.8b`), and optional Google OAuth + Online API tabs. However, its existing voice pipeline relies on legacy Windows `SpeechRecognitionEngine` + small Vosk + strict regexes and keeps voice disabled when Google is active, only launches 14 allowlisted apps, and does not support hands-free typing, clicking, WhatsApp messaging, or speaking with Claude / ChatGPT / Antigravity.

This design adds **Skydive**—a dedicated, Codex-Skydive-inspired hands-free voice automation mode—directly inside Dot without changing or breaking any existing Dot feature or test.

---

## 2. Core Requirements & Constraints

### Functional Requirements
1. **Accurate Voice Understanding (STT + NLP):** Replace reliance on legacy Windows dictation inside Skydive with CPU-fast local `Whisper.net` (`ggml-base.en-q5_1.bin`, ~59.7 MB) + real-time RMS VAD + fallback to Dot's existing recognizer when the Whisper model is not yet downloaded. Pair with a two-stage hybrid NLP engine (fast deterministic natural-language parser + structured JSON `qwen3.5:0.8b` fallback) tuned for an i3-1215U with 7.75 GB RAM.
2. **Full Hands-Free Computer Control & Voice Typing:** Inspect any foreground window via Windows UI Automation (`System.Windows.Automation`) + `Windows.Media.Ocr` bounding boxes, highlight targets with a click-through translucent overlay, type into any focused application via Win32 `SendInput` Unicode packets (single command or continuous dictation mode), move/click/scroll, manage windows, and open any discovered installed app or URL.
3. **WhatsApp Messaging:** Send WhatsApp messages hands-free via either WhatsApp Desktop or WhatsApp Web (`https://web.whatsapp.com` in Chrome/Edge), using an optional local contact alias book (`Preferences.Skydive.Contacts`) and always pausing for spoken confirmation before sending unless auto-send is explicitly enabled.
4. **Integrated Google Login Setup & Hands-Free Email:** Surface Google OAuth setup (status, Setup Guide, OAuth client JSON import, one-click Sign in with Gmail/Calendar/Read permissions, account picker, disconnect) directly inside the **Skydive** tab so users can log in and use Gmail/Calendar by voice **without turning off Skydive voice or PC control**—while leaving `Settings → Google` and classic `Chat` isolation 100% intact. Include browser Gmail / `mailto:` fallback when OAuth is not yet configured.
5. **Voice Bridge to Claude, Antigravity & ChatGPT + Spoken Replies:** Allow asking prompts to **Claude**, **ChatGPT (OpenAI)**, or **Antigravity** (and **Gemini**) purely by voice via either configured Dot API keys (`TextProvider`) or automating the installed desktop/browser apps (`Claude`, `ChatGPT`, `Antigravity`), extracting the reply and speaking it back aloud with natural Windows OneCore / SAPI TTS with barge-in interruption.

### Global Constraints (Non-Negotiable)
- **Zero Regression to Existing Dot Features:** `Chat`, `Routines`, `Tools`, `Online`, `Settings`, `PrivateMode` default `true`, `ComputerControl` default `false`, `GoogleSwitch` pausing classic `Chat` voice/control, and all existing checks in `Dot.Tests` must remain 100% unchanged and passing.
- **i3-1215U Memory & CPU Budget:** Keep total added working set lean (~140 MB for Whisper `base.en-q5_1`, `0` heavy local VLM needed thanks to UIA + OCR, `qwen3.5:0.8b` `think: false` with `keep_alive: 90s` only during active Skydive sessions).
- **Safety Guardrails:**
  - Block UI inspection/typing inside sensitive windows detected by `ScreenSafety` / `LocalOcr.Sensitive` (password managers, banking, private/incognito browsing, UAC).
  - Never send a WhatsApp message or Gmail email automatically without spoken/button confirmation by default (`ConfirmExternalActions = true`).
  - Provide an instant **Esc** / **Stop** panic abort that cancels listening, TTS, and active automation immediately.
  - Keep all Dot models and data on `D:\` (`D:\wt\Dot\models`, `D:\wt\Dot\out\data`).

---

## 3. Architecture Overview

```
Voice ("Hey Dot" / Ctrl+Alt+V / Mic Button)
  │
  ▼
[SkydiveSpeech] (NAudio 16kHz + RMS VAD + Pre-roll)
  ├── Whisper.net (ggml-base.en-q5_1.bin + domain prompt) [primary]
  └── Existing Voice.DictateAsync [fallback if model absent]
  │
  ▼
[SkydiveContext] (Foreground window title/process, UIA interactive controls, OCR words w/ bounds)
  │
  ▼
[SkydivePlanner] (Two-Stage Hybrid NLP)
  ├── Stage 1: SkydiveParser (deterministic natural-language rules, <1ms, zero hallucination)
  └── Stage 2: LocalAi qwen3.5:0.8b (think:false, JSON schema, compact screen summary)
  │
  ▼
[SkydiveExecutor] + [Confirmation Gate for external sends]
  ├── InputDriver + UiInspector + OverlayWindow (Type, Click, Scroll, Keys, Launch App/URL)
  ├── WhatsAppBridge (Desktop / Web + Contact aliases)
  ├── SkydiveGoogleBridge (Integrated OAuth setup + Gmail send/read + Calendar + browser fallback)
  ├── AiAppBridge (Claude / ChatGPT / Gemini API OR Antigravity / Claude / ChatGPT UI bridge)
  └── LocalAi conversation (general Q&A & screen Q&A)
  │
  ▼
[SkydiveSpeaker] (Windows OneCore / SAPI TTS w/ markdown cleanup & instant barge-in)
  └── Continuous follow-up listen loop (optional) + Skydive Live HUD
```

---

## 4. Key Design Decisions

1. **Additive Tab + Floating HUD (`TabSkydive` + `SkydiveHud`):**
   - `PanelWindow` adds a 6th tab (`Skydive`) hosting `SkydiveView`.
   - When Skydive is active or executing on other apps, a small compact non-focus-stealing `SkydiveHud` pill sits unobtrusively near the orb/top-right showing state (`Listening…`, `Acting…`, `Confirm Send?`, `Speaking…`), transcript, and `Mic` / `Stop` buttons so the user sees what Skydive is doing without Dot covering the target app.
2. **Focus Preservation:**
   - Triggering Skydive via `Ctrl + Alt + V`, `"Hey Dot"` (when `WakeToSkydive` is enabled), or the non-activating `SkydiveHud` preserves the previously focused Windows HWND (`LastTargetWindow`) so voice commands like *"type hello world"* or *"click Send"* operate on the user's active app rather than typing into Dot itself.
3. **Integrated Google Login without Breaking Classic Privacy Tests:**
   - `PanelWindow` exposes an internal `SkydiveGoogleHost` adapter to `SkydiveView` wrapping the existing `GoogleService` instance (`google`), `ImportClient`, `ConnectAsync`, `ReadAsync`, `SubmitAsync`, and `Disconnect`.
   - Classic `Settings → Google` (`GoogleSwitch`, `LocalOnly`, `CanUseVoice`, `CanControl`) remains completely untouched. Signing into Google inside Skydive stores credentials in the same encrypted `google.dat` + Windows Credential Manager vault, immediately usable by both Skydive and `Settings → Google`.
4. **Reliable `qwen3.5:0.8b` Usage:**
   - Measured latency on this i3-1215U is ~9s cold (and faster warm) for short JSON generation, and `0.8b` can embellish or drop fields if asked to extract messages directly. Therefore Stage 1 (`SkydiveParser`) handles direct commands with exact user text preservation, while `qwen3.5:0.8b` handles open Q&A, email body drafting on request, screen explanation, and messy natural phrasing using constrained JSON schema.
