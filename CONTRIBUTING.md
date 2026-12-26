# Contributing to Dot

Thank you for helping improve **Dot for Windows**!

## Prerequisites

- **Windows 10 version 2004 (build 19041)** or later
- **.NET 10 SDK** with Windows Desktop workload (`net10.0-windows10.0.19041.0`)
- Optional local models on `D:\`:
  - `D:\wt\Dot\models\vosk-model-small-en-us-0.15` (wake word & offline speech checks)
  - `D:\wt\Dot\models\ggml-base.en-q5_1.bin` / `ggml-base-q5_1.bin` (Whisper speech recognition)
  - `D:\Ollama\ollama.exe` with a small local model such as `qwen3.5:0.8b`

## Local Build & Verification

Run the full local build, test suite, and release publish script from PowerShell:

```powershell
Set-Location -LiteralPath 'D:\wt\Dot'
.\Build.ps1
dotnet run --project .\Tests\Dot.Tests.csproj -c Release --no-build -- --capture-probe
```

The test harness renders synthetic UI snapshots into `obj\screens\`, uses isolated temporary storage (`FakeSecretStore`, synthetic images, simulated OAuth/provider stubs), and never requires live credentials or network access.

## Pull Request Guidelines

1. **Zero warnings & clean tests**: `dotnet build .\Tests\Dot.Tests.csproj -c Release -warnaserror` and all automated checks must pass after your final edit.
2. **Privacy boundaries first**:
   - Never send local chat history, memory facts, attachments, audio, or screenshots without explicit user action/review.
   - Keep external confirmation gates (`Approve & Send`, `Approve & attach`, `PrivatePrompt`) enforced in C# code, never only in AI prompts.
   - Respect `ScreenSafety` blocks on banking, password, and private windows.
3. **No secrets or binaries in Git**: Never commit API keys, OAuth JSONs (`client_secret*.json`), user databases (`*.sqlite*`), models (`models/`), screenshots, or build outputs (`bin/`, `obj/`, `out/`, `.build/`).
4. **Preserve UI boundaries**: Keep the floating orb and panel lightweight for low-end laptops (e.g., Intel i3 12th Gen, 8 GB RAM).
