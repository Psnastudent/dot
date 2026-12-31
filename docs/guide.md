# Using Dot on Windows

[Back to the README](../README.md) · [Watch the 84-second demo](https://github.com/Psnastudent/dot/blob/main/docs/media/dot-walkthrough.mp4) · [Captions](media/dot-walkthrough.vtt)

[Install](#install-and-build) · [Privacy](#private-window) · [Local chat](#chat-and-routines) · [Screen questions](#screen-questions) · [Virtual browser](#online-chat-in-the-composer) · [Memory](#memory-and-activity) · [Voice](#hey-dot) · [Skydive](#skydive-voice-automation) · [Google](#gmail-and-google-calendar)

## Install and build

Dot uses C#, WPF and .NET 10 on Windows. Use Windows 10 version 2004 (build 19041) or later. The current build expects the project, local models and published app on drive D.

1. Put the project in `D:\wt\Dot`. Install the [.NET 10 SDK for Windows](https://dotnet.microsoft.com/download/dotnet/10.0). The app uses the Windows Desktop runtime included with the SDK.
2. Download the small English `vosk-model-small-en-us-0.15` model from [Vosk](https://alphacephei.com/vosk/models) and extract it to `D:\wt\Dot\models\vosk-model-small-en-us-0.15`. The wake-word checks load this folder during the build.
3. For local AI, put [Ollama for Windows](https://ollama.com/download/windows) at `D:\Ollama\ollama.exe`. Set the **user** environment variable `OLLAMA_MODELS` to an existing folder on D, such as `D:\Ollama\models`. Use the same folder when downloading models. A small model such as `qwen3.5:0.8b` is the preferred starting point. Dot starts its own Ollama process on the local machine with cloud access disabled.
4. Quit any running copy of Dot before publishing. Open PowerShell and run the following commands.

```powershell
Set-Location -LiteralPath 'D:\wt\Dot'
.\Build.ps1
.\out\Dot.exe
```

The [build script](../Build.ps1) restores packages, compiles the Release build, runs the automated checks and publishes to `out`. The checks use isolated profiles, synthetic images, temporary folders and simulated account and provider responses. UI snapshots go to `obj\screens`. Use `.\Build.ps1 -Live` to include local Ollama tests with synthetic inputs.

Keep all files in `out` together. If you have the `D:\wt\Start Dot.lnk` shortcut, you can use it to launch Dot. A second launch brings the existing instance forward. Right-click the orb to quit. The **Settings** tab includes controls for startup, the microphone, Google accounts and AI models.

The published app stores each Windows user's data under `D:\wt\Dot\out\data`. Keep this folder private and back it up before replacing the installation. Windows manages credentials and system caches separately. Other applications, including programs launched by Dot, control their own network activity.

Hover over the floating orb to see a sweep of light. Click it to see a ripple and open the panel. Move the orb to the opposite side of the desktop and open it again. The panel expands from the new position. These effects stop within a second and follow **Windows Settings → Accessibility → Visual effects → Animation effects**. Hiding Dot always takes effect immediately.

## Appearance

Select **Settings → Appearance**. **Follow Windows** tracks your Windows app color mode while Dot is running. Choose **Light** or **Dark** to keep Dot in that mode regardless of Windows. Switching preserves your draft and keeps the current panel open. The choice is saved in your local profile.

The Skydive mini panel shows the current step, a progress bar for numbered plans and a **Stop** button. It follows the same appearance as the rest of Dot. Uploaded images, document contents and exported diagrams keep their original colors. Provider websites and the setup guide opened in your browser use their own appearance settings.

## Private window

**Private: OFF** means a screenshot or screen share can include Dot. Select **Turn on** in the warning bar. If verification fails, use **Retry** or hide Dot before sharing. The shortcut controls visibility, and the private switch controls capture exclusion.

Private mode starts **on** for new and upgraded profiles. The switch in **Settings → Privacy and voice** remembers your choice. **Ctrl + Shift + Space** opens the panel or hides Dot, including its orb. **Ctrl + Alt + Space** toggles chat. **Ctrl + Alt + H** hides everything or restores the orb. Drag the orb to reposition it.

Dot uses the Windows capture-exclusion flag for its own top-level windows. It checks the flag on creation, show, restore and display changes. Check for **Private: ON** before sharing. If the status is OFF or there's a warning, hide Dot or share just one application. In private mode there are no spoken replies, separate reminder cards, tray icons or taskbar buttons. Look under **Routines → Activity** for reminders. Scheduled tasks continue. Other apps, sign-in pages, sounds, cursor movements and windows opened by routines can still be visible. Pause such routines before a call.

**Test privacy from a second device** before using Dot in a call. Share your entire display in a test meeting, join from your phone and look at the shared image. Repeat in Google Meet, Zoom and Teams separately. Open Chat, Settings, a dropdown, the file picker and a confirmation using dummy data. Hide and reopen Dot, then restart it. Check the phone after each step. Repeat for every recorder you use. [Microsoft documents limits to capture exclusion](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity). A verified flag cannot tell you what a particular meeting participant receives.

## My briefing

1. In **Local** mode, open **Routines → My briefing** or **Skydive → Commands → Briefing**. You can also type a question in Chat or use Skydive with **Local** selected. Remove any attachment and stop Watch first.
2. Try “How much RAM is free?”, “என் கணினி எப்படி இருக்கு?” or “PC status sollu”. **Refresh** checks your computer and routines. **Live · 15 s** repeats those checks while this page stays open. An unavailable reading appears as a dash. The disk figures cover the Windows and Dot drives when they are local fixed drives.
3. Try “What’s on my plate today?”, “இன்று என்ன வேலை?” or “inniku enna velai”. Dot shows up to three enabled routines in local time, including jobs waiting for access. Use the back arrow for the full schedule. Opening the briefing does not contact Google or run a routine.
4. “Show my notifications”, “என் அறிவிப்புகளைக் காட்டு” and “notifications kaatu” bring the notification card to the top. Only **Show counts once** asks Windows for notifications. Windows may remember permission or show a separate prompt that can appear in screen shares. If access is blocked or unavailable, PC and work checks still work.
5. The count covers current Windows notifications. Up to five apps are listed by frequency. Some names are grouped under **Other apps**. Dot uses only app labels, skips notification content and cannot reply or dismiss from here. **Clear** removes the summary from Dot alone. **Cancel** discards a pending check. Neither changes the Windows permission.

The briefing stays on this PC. No readings go to the model, voice output or routine history. The activity log records the type of check without its content. Press **Esc**, change tabs or hide Dot to clear the briefing and stop live updates. Reopening starts with live updates off.

## Chat and routines

Click **+** for a new chat. Try “Help me plan my day”, “Remind me to stretch in 20 minutes”, “Every weekday at 9 am, open Notepad then check my PC then remind me to stretch in 25 minutes” or “Take a note buy a charger”. **Routines → New routine** supports one-off, hourly, daily, weekday and weekly schedules. Times follow the PC clock. Dot must be running. A missed task catches up once when access returns.

Approved desktop actions use an allowlist. Examples include Notepad, Calculator, File Explorer, Paint, Word, Excel, PowerPoint, VS Code and VLC when installed in their supported locations. Only supported main windows can be minimized, maximized or restored. Dot does not run arbitrary shell commands. Changes in external apps can be visible to meeting participants.

Choose **Settings → Local AI** to change your installed Ollama model. For a private question, check that **Local** is selected in Chat.

## Screen questions

Three controls let you choose how much of your screen to share with Dot. Stop watching before you open a password manager, banking page or private browser window. Screen safety checks can miss sensitive details.

| Goal | Choose | What happens |
| --- | --- | --- |
| Keep one area in view | **Chat → Local → Share screen** | Drag a rectangle. Refresh it yourself or watch that area locally. |
| Follow the active app | **Skydive → Watch window** | Dot checks the active window locally on app changes and takes a fresh reading for each question. |
| Ask a provider about a window | [**Chat → provider → Watch window**](#verify-gmail-for-watch) | After Gmail verification, review and approve a single image with your question. |

### Ask Skydive about a window locally

No sign-in is needed. Turn off **Enable Google online**, check **Private: ON** and leave Skydive visible. Finish any pending voice command, then select **Watch window**. Bring the app you want to ask about to the foreground. When you see **Watching · local**, type your question in Skydive and choose **Run**.

Windows OCR reads the current window. If text is insufficient, Dot may pass the image to your local vision model. Switching windows alone never sends an AI request. **Pause** stops reading and clears the answer. **Resume** checks the current window again. **Stop** ends the session. Leaving Skydive also ends this watch.

**Try it** with a text editor showing “Example error 404”. Ask “What is this error?” Change the message to “Example error 503” in the same editor and ask again. The second answer should reflect the new text. Pause and check that Dot asks you to resume before answering another screen question. If Watch stops, bring a visible, non-sensitive window forward and check the privacy indicator.

### Ask about a selected region locally

Choose **Local** in Chat. **Share screen** or **Ctrl + Shift + S** opens the region selector. Asking “What is this error?” without an attachment also opens the selector. Drag around the error, leaving out sensitive information. **Esc** cancels. Use **Refresh area** when content changes in the same app. **Watch** updates the selected area on foreground window changes, with no continuous video. Keep Chat visible. **Pause** keeps the last frame for follow-ups. **×**, hiding the panel, a new chat, locking Windows or going online clears it. Removing an attachment leaves earlier replies visible until you clear the chat.

Windows OCR runs first. When text is missing or insufficient for a visual question, Dot can pass the image to your local vision model. Your local selection stays on this PC. The app holds the current image in memory and does not save screenshots. Window and OCR checks try to block password managers, banking and private browsing. They can miss unlabelled content or block legitimate pages if browser mode is unclear. Pause and remove the selection before opening anything sensitive.

**Check the region** with an ordinary error such as “HTTP error 404 Not Found” in a text editor. Ask **What is this error?** and select the message. Confirm that the card says **Windows OCR**. Turn on **Watch**, bring another harmless window over the area, and check the new thumbnail. Choose **Pause** and switch windows again. The thumbnail should stay fixed.

## Online chat in the composer

Open **Chat**. The selector next to **Ask Dot anything** starts on **Local**. Select **ChatGPT**, **Gemini** or **Claude** to open Dot’s isolated **Virtual browser** for that provider right inside Dot’s panel.

| Chat option | Virtual browser home |
| --- | --- |
| ChatGPT | [ChatGPT](https://chatgpt.com/) |
| Gemini | [Gemini](https://gemini.google.com/) |
| Claude | [Claude](https://claude.ai/) |

1. Choose **ChatGPT**, **Gemini** or **Claude**. Check the host above the embedded page and enter credentials only on the provider’s own login page. Use **Wide** for extra room. The virtual browser uses Microsoft Edge WebView2 and stores its profile in the Windows user’s data folder under `D:\wt\Dot\out\data`. Choose **Account → Clear browser logins** to clear the web data for all three providers after confirmation.
2. Some services restrict embedded login. **Account → System browser** opens a separate browser session that can appear in a screen share. Signing in there leaves Dot’s browser session unchanged.
3. To return to Dot’s local assistant, select **Local** at the bottom. Changing providers closes the current page and discards pending screenshot reviews. Finish any unsent website drafts first.

### Send or review a screenshot

1. Open **ChatGPT**, **Gemini** or **Claude** and sign in. Wait for the chat page to load first.
2. Click **Take screenshot** to instantly hide Dot, capture the full display (blocking sensitive windows automatically), and place the image directly into the active provider’s chat composer.
3. Or click **Attach screenshot** to pick a PNG or JPEG file and review the destination, image, and optional question before clicking **Approve & attach**. Check the website draft before you press Send. If Dot cannot confirm the attachment, inspect the draft before trying again. Website controls can change.

### Verify Gmail for Watch

1. Check **Private: ON** and turn off **Enable Google online**. Open **Account → Watch access** in the selected provider. If you haven’t configured Google yet, follow the [Desktop OAuth setup guide](../GoogleSetup.html) to create a Desktop app client and choose **Import JSON**. Keep the file private. An existing Google Desktop client works here too.
2. Choose **Continue with Google**. Leave the email field blank to choose an account, or enter your primary `@gmail.com` or `@googlemail.com` address first to prefill Google’s page. Review the request before opening the browser. An email hint may appear in browser history.
3. Complete sign-in on `accounts.google.com`. Dot checks Google’s verified address and any email you typed. This identity check requests only `openid email`. It keeps the verified address in memory for this session. Existing Gmail and Calendar permissions are unchanged.
4. Select **Watch window**, bring the target window into view and click **Attach screen** to review a fresh image. The provider receives an image only after **Approve & attach**. Watch never streams video to the site. Use **Pause**, **Resume** or **Stop** to control local reading.
5. The verification applies across the three provider tabs until you select **Account → Watch access → Sign out**, lock Windows or quit Dot. It grants no access to your provider accounts. Each website handles its own login.

**Try a safe preview** with a text editor showing “Example error 404”. Ask “What does this mean?” and cancel at the preview. Check that you can still attach a screenshot after signing out. If sign-in fails, check that the Google Desktop client is available and the primary address matches the account you chose.

## Memory and activity

Type **Remember that my project is Acorn**, then select **Save fact**. Ask **Show my memories** or **What do you remember?** in local **Chat** to list saved facts, or ask naturally (such as **What is my project?**) for local recall. Starting a new chat clears conversation context and preserves saved facts.

Only explicitly saved facts enter the memory database. Dot filters common credentials, banking language and long digit strings. A filter cannot recognize every disguised secret. Never enter passwords, one-time codes or banking data. Gmail drafts, attachments, web content and routine results stay separate. Memory is stored in `dot.sqlite` on D: with Windows user encryption for each fact. SQLite searches decrypted text in memory, and local activity records omit chat text, file contents, account names, audio and screen contents. The separate routine history retains the last 20 results under **Routines → Activity**.

**Check memory after a restart** by saving the example. Quit Dot and reopen it, then ask **What is my project?** or **Show my memories**.

## Hey Dot

**Settings → Listen for “Hey Dot” offline** is off until you opt in. It uses the small English Vosk model in `D:\wt\Dot\models\vosk-model-small-en-us-0.15`. The microphone indicator on the orb means the detector is listening. The top microphone button mutes both recognition and speech. Hiding everything, locking the PC, opening ChatGPT/Gemini/Claude, and enabling Google pause wake detection. Closing just chat leaves the orb available to hear the wake phrase.

**To check wake accuracy**, enable the switch and choose **Test 10 times**. Say “Hey Dot” once at the start of each six-second interval. The result shows the number of intervals with a detection, extra detections and CPU for the Dot process. Aim for 9 or 10. Increase sensitivity if it misses the phrase or reduce it for false triggers. Repeat in ordinary room noise without saying the phrase to check for false triggers.

Outside the test, say “Hey Dot”, pause for **Listening**, then dictate one request. You can also tap the microphone or press **Ctrl + M**. Windows speech recognition runs locally. Review ordinary dictation and press **Enter** to send. **Shift + Enter** adds a line.

**If Dot hears the wrong words**, choose **Settings → Privacy and voice → Test voice** in local mode. Wait for **Listening…**, watch the microphone level and say “open Google Chrome”. The test only displays what Dot heard. It cannot launch an app or submit text. Leaving Settings clears the test transcript. If the bar stays flat, check the input device and volume in Windows sound settings.

Dot gives you extra time to finish the phrase and checks supported English audio a second time using the existing Vosk model on D:. The audio stays in memory during recognition. Dot does not save voice clips or transcripts to the activity log. When two readings differ, choose the alternate wording above the chat box to edit your draft. An uncertain or conflicting app command requires **Run now**. Windows speech still works if the optional model is unavailable.

### Open apps by voice

With Google online off, open **Settings → Privacy and voice**. Enable **Allow local computer control**, **Open apps by voice** and **Enable microphone and voice**. The wake word is optional. Turning off computer control also resets the voice-launch switch.

**To test an app launch**, open Chat, leave the text box empty and remove any attachments. Press **Ctrl + M**, wait for **Listening…**, then say **Open Chrome** or **Open Google Chrome**. A clear single-app command opens the installed app immediately. Dot passes no URL, file or arguments. The app you open may use the internet and can be visible in a screen share.

If the recognition score is low, check the app name and choose **Run now**. Typed requests still require review. Multi-step requests, scheduled commands and speech added to an existing draft stay in the text box. Disable **Open apps by voice** to review every launch.

## Skydive voice automation

### Try a conversation

1. Open **Settings → Voice & automation**. With Private mode off in a suitable place, enable voice and spoken replies. Choose an English voice, use **Preview**, then **Stop**. Try **தமிழ் · Tamil** to check the Tamil engine. See [offline voice installation](kitten-voice.md) if the voices are missing.
2. Open **Skydive → Chat only**. Choose **Auto** and try “I can’t focus” then “Yes, please”. Try “Tamil la pesu” and “Vanakkam, epdi iruka?” for Tamil and Tanglish. Short built-in exchanges work without starting Ollama. Open-ended replies use the selected chat provider. Romanized Tamil from a model can sound different from the built-in phrases.
3. For an ongoing local voice chat, choose **Local**, turn on **Continuous conversation** and start **Talk**. If you use headphones you can enable **Let me interrupt with my headset microphone** and speak over a reply. Wait for the microphone indicator. **Stop** ends the session. Explicit task interruption stays in **Commands**.
4. Turn Private mode back on. A sample should now give a silent explanation. No voice pack or selection overrides this setting.

### Voice setup

The [development build guide](skydive-upgrade.md) covers the new Chat and Commands switch, local workspaces, provider approval and Tamil help. Review [speech measurements](skydive-speech-evidence.md) before relying on a spoken command.

Open **Skydive** and click **Test voice**. Wait for the listening indicator, then say “Open Chrome.” This checks one phrase locally, shows the transcript and interpretation, and stops. It never launches an app, sends a message, or reads your screen. **Talk** and **Ctrl + Alt + V** run real commands. Use **Stop** or **Esc** to cancel.

Skydive defaults to the fast `ggml-base.en-q5_1.bin` Whisper model (`59 MB`) in `out\models` or `D:\wt\Dot\models` and lets you switch to **Tamil + English Multilingual (`ggml-base-q5_1.bin`, `57 MB`)** or **High Accuracy English (`ggml-small.en-q5_1.bin`, `190 MB`)** right in the Skydive card. Speech audio is high-pass filtered, room-noise gated, and gain-normalized before decoding, and both English and Tamil slang / Tanglish commands (`chrome open pannu`, `pattu podu`, `adutha pattu`, `niruthu`, `sound kora`, `Vidya ku whatsapp anuppu ...`, `santhosh profile open pannu`, `Third account ah open pannu`, `Intha tab ah close pannu`, `Konjam keela scroll pannu`, `BookMyShow search pannu`, `Notepad la type pannu ...`) plus phonetic profile/contact matching are supported offline. Windows Speech is the fallback. Open **Settings → Skydive settings** for **Google Login & Gmail Setup** and **Voice & automation** (`Continuous conversation`, `Speak answers & confirmations aloud`, `Allow typing, clicking & app control`, `Voice focus`, `Spoken voice`, and `Speed`). For questions about the active app, use [Watch window](#ask-skydive-about-a-window-locally). For offline Tamil TTS replies, see [Offline Tamil replies](tamil-voice.md).

Skydive also tracks session context within your active turn session: choosing a Chrome profile (including numbered disambiguation when multiple profiles share a display name) binds subsequent web searches and URL opens to that Chrome profile, while browser navigation (`go back`, `refresh page`, `switch to <name> tab`, `find <text> on page`, `open the first result`), screen numbering/annotations (`show numbers`, `draw arrow to <label>`, `circle <label>`), window controls (`minimize`, `maximize`, `snap left`), and verified text insertion (`TextInputService`) preserve literal payloads and report honest verification status.

In `v1.12.2`, Skydive also evaluates quick arithmetic and time queries (`what is 3+7`, `what time is it`) deterministically without cold LLM startup delay, supports `ComposeAndType` (`open notepad and type answer for human values`) to draft plain text locally with Ollama while keeping `type <literal>` verbatim, lists candidate names when app queries are ambiguous (`open notes` excludes Release Notes docs), adds 11 more Paint drawing shapes (`elephant`, `flower`, `car`, `fish`, `cat`, `bird`, `boat`, `rocket`, `mountain`, `apple`, `butterfly`) plus a bounded local AI stroke fallback (`draw a dinosaur in paint`), and adds Chrome WhatsApp Web tab focus and UIA recipient verification while retaining exact chat and draft confirmation checks.

### Interrupt and resume a plan

1. In **Skydive → Commands**, use local mode with Watch off and desktop control enabled. Use a blank test document for this example.
2. Type `open Notepad then type Hello`. Check the preview and choose **Step once**. Notepad should open with the typing step still paused.
3. Run `open Calculator`. Return to the same Notepad window and editor. In Dot, select **Review & resume**. Check the window title and the remaining text before choosing **Resume plan**. Only `Hello` should be entered. Cancel keeps the plan paused.
4. Try a second plan and press **Stop** while paused. The resume card should disappear. Completed steps remain in place.

For longer plans, choose **Pause plan** in the main panel or Mini, or type a different instruction and press **Interrupt**. For voice, press **Ctrl + Alt + V** while a plan runs. Wait for **Listening** before speaking. Dot finishes and checks the current step before listening for one instruction. You can also say `pause plan` or `resume plan`. A transcript cannot approve a review.

Up to four plans can wait in memory. Resume or **Discard** the most recently paused plan first. Switching command sessions, **Stop** and exiting Dot clear paused work. A changed app, browser profile, title, display or text field can prevent resuming. Return to the original destination and review again. If Dot cannot verify the target, check what has already happened before starting a new command. Sending and closing still require their own approval.

### Test each feature

1. To **teach a name**, enter only the misheard name, such as “A Lease”, and the correct spelling, “Alice”. Click **Save name**. Restart Dot and use **Test voice** with “Message A Lease saying hello.” Check the contact shown. Each spelling applies to a whole WhatsApp recipient or Chrome profile. It leaves the message body and dictation alone. You can remove a spelling after confirming the change.
2. To **check contact selection** when two Quick contacts share a first name, type “Message Sam saying hello” with that first name and click **Run**. Choose a numbered match. Verify the name, saved phone number and text. Click **Cancel**. A real WhatsApp submission requires **Approve & Send**. A spoken “send it” leaves the review open. “Message Sam” alone opens the chat. Use “saying” to separate a multiword name from a message.
3. To **test unclear speech**, try a short fragment such as “Blue tree” with **Talk**. Unrecognized short voice fragments ask for a fuller command before OCR or AI planning. Questions and typed requests can still use the selected local model. Speech uses the existing small English Whisper model or Windows Speech when unavailable. Private mode silences spoken responses.
4. For **app controls**, use **Test voice** with “Open Work profile.” To perform it, use **Talk** with the Chrome profile picker open. Use a full name if several profiles or apps match. For screen commands, bring the intended window forward and say “Click” followed by a unique visible label. A change of target or a sensitive screen can stop an action.
5. To **check an external request**, type “Ask Claude to explain gravity” and click **Run**. Check the destination and prompt, then click **Cancel**. Google searches, AI prompts and Gmail drafts require button approval. Without a Gmail connection, approval opens a draft in the browser. Connected Gmail displays the sender, recipient, subject and body. These services use the internet.

If Skydive cannot verify the WhatsApp number, conversation header, message field, or AI destination, check the draft in the app and finish manually. Some Windows apps hide these details from accessibility tools. An attempted send does not establish delivery.

## Gmail and Google Calendar

**Stop screen sharing first.** Dot’s private mode does not cover the browser. Open **Settings → Google** and turn on **Enable Google online**. Below the sign-in form, open [**Setup guide**](../GoogleSetup.html). Download your Google Desktop app OAuth client JSON to a private folder on drive D. Keep it outside the repository. Choose **Import JSON** below the form once for all accounts. Until then, either sign-in button simply points you to setup.

Select only the permissions you need below the form. Both buttons use Google sign-in.

- **Continue with Google** lets you choose an account in the browser. Dot ignores anything in the Email field.
- To prefill Google’s sign-in page, type your primary address in **Email** and select **Continue with email** or press **Enter** in the field. After approval, the address goes in Google’s sign-in URL and may appear in browser history. Dot checks that Google’s verified address matches your entry.

With either choice, review the requested access in Dot and click **Approve** to open Google in your browser. Use your password, passkey or verification code only on `accounts.google.com`.

**To test sign-in** with a new account, leave all three service options off and sign in. Check that your address appears with **Sign-in only**. The email field clears on success or when you turn Google off. Google starts off on every launch. Repeat sign-in for each additional account. Reconnecting replaces the permissions Dot uses for the chosen account. Windows Credential Manager stores the client secret and refresh tokens.

- **Allow sending Gmail** only requests Gmail sending in addition to identity. **Write email** opens an editable draft. **Draft locally from subject** sends just the subject to the local model. Up to five attachments totalling 8 MB are supported. Review the exact account, recipient, subject, body and attachment list.
- **Allow creating Calendar events** uses the owned-calendar permission. Google grants the ability to edit and delete events as part of this scope. Dot only inserts events on the primary calendar. It interprets times in Asia/Kolkata and sends invitations to the guests shown for approval.
- **Include read-only services** is optional and separate. It enables Gmail, Calendar, Drive metadata and Tasks reads. Try “Show my calendar” or “Search Gmail for invoices”. Google results are displayed as data. Google access pauses screen questions, chat attachments and desktop control.

**To test delivery**, choose **Write email → To myself**, enter a harmless subject and message, then **Review email**. Check all details and click **Approve**. Verify delivery in Gmail. Choose **New event → Test event** and check the time and empty guest list before approving. Confirm the entry in Google Calendar. If a network error interrupts a submission, inspect Sent or Calendar before retrying. For Skydive integrated Google/Gmail setup without interrupting local mode, configure **Settings → Skydive settings → Google Login & Gmail Setup**.
