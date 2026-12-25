# Dot for Windows

Dot is a floating desktop assistant for Windows. Press **Ctrl + Shift + Space** to ask a question, set a reminder or get help with the window in front of you. Chat starts in **Local** mode.

[![Watch the 84-second walkthrough](docs/media/dot-preview.png)](https://github.com/Psnastudent/dot/blob/main/docs/media/dot-walkthrough.mp4)

[Download the narrated MP4](https://raw.githubusercontent.com/Psnastudent/dot/main/docs/media/dot-walkthrough.mp4) · [Captions (WebVTT)](docs/media/dot-walkthrough.vtt) · [Full guide](docs/guide.md)

The 84-second walkthrough uses simulated screens to show reminders, Skydive, memory, local region watching, online chat and keyboard shortcuts.

## Start Dot

If Dot is installed, launch `D:\wt\Dot\out\Dot.exe`. A second launch brings the running copy forward. For a fresh checkout, follow the [Windows build and model setup](docs/guide.md#install-and-build). The repository contains the C# and WPF source. Models and compiled binaries are separate.

| Try this | Where to start |
| --- | --- |
| Set a reminder | In **Chat → Local**, type “Remind me to stretch in 20 minutes.” |
| Ask about an error | In **Skydive**, select **Watch window**, bring the error into view and ask “What does this mean?” |
| Check speech recognition safely | In **Skydive**, choose **Test voice** and say “Open Chrome.” The test shows what Dot heard without launching Chrome. |
| Save a fact | Type “Remember that my project is Acorn” and choose **Save fact**. Find it under **Tools → Memory**. |

## Choose where a question goes

**Local** uses Ollama on your PC. [Skydive Watch and selected regions](docs/guide.md#screen-questions) work without a Google account.

**ChatGPT**, **Gemini** and **Claude** open directly inside Dot’s compact window using Dot’s isolated **Virtual browser** so you can sign in with your own email, password, or SSO (confined strictly to those three providers). Use **Take screenshot** to capture a region of your screen or **Attach screenshot** to pick an image file and attach it straight into the active provider, or use the **Online** tab when you prefer API keys with review before sending. Verifying your Gmail address under **Account → Watch access** also enables **Watch window** (`Attach screen`) with **Private: ON**.

**Before a meeting**, check **Private: ON** and [test from a second device](docs/guide.md#private-window). Some recorders can still show Dot. Browser sign-in pages and other apps can appear in screen shares. Press **Ctrl + Alt + H** to hide Dot and its orb.
