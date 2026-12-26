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

**ChatGPT**, **Gemini** and **Claude** open their own sign-in pages in Dot’s [virtual browser](docs/guide.md#online-chat-in-the-composer). **Take screenshot** instantly captures the full display (respecting ScreenSafety checks) and sends the image directly into the open provider chat box; **Attach screenshot** lets you pick and review a PNG or JPEG before attaching. Check the provider’s draft before pressing Send yourself.

**Watch window** in a provider tab requires [verified Gmail](docs/guide.md#verify-gmail-for-watch) and **Private: ON**. Watching stays local. Only the single image you approve goes to the selected provider. For text-only chat with your own API keys, choose **Online**.

**Before a meeting**, check **Private: ON** and [test from a second device](docs/guide.md#private-window). Some recorders can still show Dot. Browser sign-in pages and other apps can appear in screen shares. Press **Ctrl + Alt + H** to hide Dot and its orb.
