# Dot for Windows

Open **D:\wt\Start Dot.lnk** or [Dot.exe](out/Dot.exe). Keep the files in `out` together. A second launch brings the existing instance forward. Right-click the orb to quit. Settings includes startup, microphone, account and provider controls.

**Try the animations.** Hover over the floating orb to see a sweep of light. Click it to see a ripple and open the panel. Move the orb to the opposite side of the desktop and open it again. The panel expands from the new position. These effects stop within a second and follow **Windows Settings → Accessibility → Visual effects → Animation effects**. Hiding Dot always takes effect immediately.

## 1. Private window

**Private: OFF** means a screenshot or screen share can include Dot. Select **Turn on** in the warning bar. If verification fails, use **Retry** or hide Dot before sharing. The shortcut controls visibility, and the private switch controls capture exclusion.

Private mode starts **on** for new and upgraded profiles. The switch in **Settings → Privacy and voice** remembers your choice. **Ctrl + Shift + Space** opens the panel or hides Dot, including its orb. **Ctrl + Alt + Space** toggles chat. **Ctrl + Alt + H** hides everything or restores the orb. Drag the orb to reposition it.

Dot uses the Windows capture-exclusion flag for its own top-level windows. It checks the flag on creation, show, restore and display changes. Check for **Private: ON** before sharing. If the status is OFF or there's a warning, hide Dot or share just one application. In private mode there are no spoken replies, separate reminder cards, tray icons or taskbar buttons. Look under **Routines → Activity** for reminders. Scheduled tasks continue. Other apps, sign-in pages, sounds, cursor movements and windows opened by routines can still be visible. Pause such routines before a call.

**Test.** Check the entire display from a phone joined to your own test meeting in Google Meet, Zoom and Teams separately. Open Chat, Settings, a dropdown, the file picker and a confirmation using dummy data. Hide and reopen Dot, then restart it. Check the phone after each step. Repeat for every recorder you use. [Microsoft documents limits to capture exclusion](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity). A verified flag cannot tell you what a particular meeting participant receives.

## 2. Memory and activity

Type **Remember that my project is Acorn**, then select **Save fact**. You can also enter a fact directly in **Tools → Memory**. Search, edit and delete from that page. Dot prompts before replacing or deleting saved content. Starting a new chat clears conversation context and preserves saved facts. Deleting a fact does not erase earlier visible replies, so start a new chat if needed.

Only explicitly saved facts enter the memory database. Dot filters common credentials, banking language and long digit strings. A filter cannot recognize every disguised secret. Never enter passwords, one-time codes or banking data. Local chat can use relevant facts. Online prompts, Gmail drafts, attachments, web content and routine results are separate. Memory is stored in `dot.sqlite` on D: with Windows user encryption for each fact. SQLite searches decrypted text in memory. **Tools → Action log** lists action types and times. It omits chat text, file contents, account names, audio and screen contents. The separate routine history retains the last 20 results.

**Test.** Save the example, quit Dot and reopen it. Ask **What is my project?**. Look up Acorn in Tools, change it, repeat the question, then delete the test fact.

## 3. Hey Dot

**Settings → Listen for “Hey Dot” offline** is off until you opt in. It uses the small English Vosk model in `D:\wt\Dot\models\vosk-model-small-en-us-0.15`. The microphone indicator on the orb means the detector is listening. The top microphone button mutes both recognition and speech. Hiding everything, locking the PC, entering Online, and enabling Google pause wake detection. Closing just chat leaves the orb available to hear the wake phrase.

**Test.** Enable the switch and choose **Test 10 times**. Say “Hey Dot” once at the start of each six-second interval. The result shows the number of intervals with a detection, extra detections and CPU for the Dot process. Aim for 9 or 10. Increase sensitivity if it misses the phrase or reduce it for false triggers. Repeat in ordinary room noise without saying the phrase to check for false triggers.

Outside the test, say “Hey Dot”, pause for **Listening**, then dictate one request. You can also tap the microphone or press **Ctrl + M**. Windows speech recognition runs locally. Review ordinary dictation and press **Enter** to send. **Shift + Enter** adds a line.

**If Dot hears the wrong words**, choose **Settings → Privacy and voice → Test voice** in local mode. Wait for **Listening…**, watch the microphone level and say “open Google Chrome”. The test only displays what Dot heard. It cannot launch an app or submit text. Leaving Settings clears the test transcript. If the bar stays flat, check the input device and volume in Windows sound settings.

Dot gives you extra time to finish the phrase and checks supported English audio a second time using the existing Vosk model on D:. The audio stays in memory during recognition. Dot does not save voice clips or transcripts to the activity log. When two readings differ, choose the alternate wording above the chat box to edit your draft. An uncertain or conflicting app command requires **Run now**. Windows speech still works if the optional model is unavailable.

### Open apps by voice

With Google online off, open **Settings → Privacy and voice**. Enable **Allow local computer control**, **Open apps by voice** and **Enable microphone and voice**. The wake word is optional. Turning off computer control also resets the voice-launch switch.

**Test.** In Chat, leave the text box empty and remove any attachments. Press **Ctrl + M**, wait for **Listening…**, then say **Open Chrome** or **Open Google Chrome**. A clear single-app command opens the installed app immediately. Dot passes no URL, file or arguments. The app you open may use the internet and can be visible in a screen share. Check **Tools → Action log** for the launch.

If the recognition score is low, check the app name and choose **Run now**. Typed requests still require review. Multi-step requests, scheduled commands and speech added to an existing draft stay in the text box. Disable **Open apps by voice** to review every launch.

## 4. Gmail and Google Calendar

**Stop screen sharing first.** Dot’s private mode does not cover the browser. Open **Settings → Google** and turn on **Enable Google online**. Below the sign-in form, open [**Setup guide**](GoogleSetup.html). Download your Google Desktop app OAuth client JSON to D: and keep it private. Choose **Import JSON** below the form once for all accounts. Until then, either sign-in button simply points you to setup.

Select only the permissions you need below the form. Both buttons use Google sign-in.

- **Continue with Google** lets you choose an account in the browser. Dot ignores anything in the Email field.
- To prefill Google’s sign-in page, type your primary address in **Email** and select **Continue with email** or press **Enter** in the field. After approval, the address goes in Google’s sign-in URL and may appear in browser history. Dot checks that Google’s verified address matches your entry.

With either choice, review the requested access in Dot and click **Approve** to open Google in your browser. Use your password, passkey or verification code only on `accounts.google.com`.

**Test sign-in.** For a new account, leave all three service options off and sign in. Check that your address appears with **Sign-in only**. The email field clears on success or when you turn Google off. Google starts off on every launch. Repeat sign-in for each additional account. Reconnecting replaces the permissions Dot uses for the chosen account. Windows Credential Manager stores the client secret and refresh tokens.

- **Allow sending Gmail** only requests Gmail sending in addition to identity. **Write email** opens an editable draft. **Draft locally from subject** sends just the subject to the local model. Up to five attachments totalling 8 MB are supported. Review the exact account, recipient, subject, body and attachment list.
- **Allow creating Calendar events** uses the owned-calendar permission. Google grants the ability to edit and delete events as part of this scope. Dot only inserts events on the primary calendar. It interprets times in Asia/Kolkata and sends invitations to the guests shown for approval.
- **Include read-only services** is optional and separate. It enables Gmail, Calendar, Drive metadata and Tasks reads. Try “Show my calendar” or “Search Gmail for invoices”. Google results are displayed as data. Google access pauses screen questions, chat attachments and desktop control.

**Test.** Choose **Write email → To myself**, enter a harmless subject and message, then **Review email**. Check all details and click **Approve**. Verify delivery in Gmail. Choose **New event → Test event** and check the time and empty guest list before approving. Confirm the entry in Google Calendar. If a network error interrupts a submission, inspect Sent or Calendar before retrying.

## 5. File organization

Enable **Settings → Allow local computer control**, turn off Google and remove any chat attachment. Open **Tools → Files**. Pick a separate folder on D: and preview the moves. Dot groups supported loose files by type, preserves filenames and skips existing destinations. Each batch lists up to 100 files. It never schedules automatic moves. Review and approve each batch. The undo history is saved with encrypted preferences. Use **Undo** to restore the latest batch first. Conflicts are skipped. Newly created category folders are removed on undo only if they are still the original empty folders.

**Test.** Use a disposable D: folder with a PDF and a picture. Check that preview has no side effects. Approve, then use Undo and compare the folder with the original.

## 6. Screen understanding

Local Chat can only see an area you select. **Share screen** or **Ctrl + Shift + S** opens the region selector. Asking “What is this error?” without an attachment also opens the selector. Drag around the error, leaving out sensitive information. **Esc** cancels. Use **Refresh area** when content changes in the same app. **Watch** updates the selected area on foreground window changes, with no continuous video. Keep Chat visible. **Pause** keeps the last frame for follow-ups. **×**, hiding the panel, a new chat, locking Windows or going online clears it. Removing an attachment leaves earlier replies visible until you clear the chat.

Windows OCR runs first. When text is missing or insufficient for a visual question, Dot can pass the image to your local vision model. Screen data never goes to the online providers. The app holds the current image in memory and does not save screenshots. Window and OCR checks try to block password managers, banking and private browsing. They can miss unlabelled content or block legitimate pages if browser mode is unclear. Pause and remove the selection before opening anything sensitive.

**Test.** Show an ordinary error such as “HTTP error 404 Not Found” in a text editor. Ask **What is this error?** and select the message. Confirm that the card says **Windows OCR**. Turn on **Watch**, bring another harmless window over the area, and check the new thumbnail. Choose **Pause** and switch windows again. The thumbnail should stay fixed.

## Chat and routines

Click **+** for a new chat. Try “Help me plan my day”, “Remind me to stretch in 20 minutes”, “Every weekday at 9 am, open Notepad then check my PC then remind me to stretch in 25 minutes” or “Take a note buy a charger”. **Routines → New routine** supports one-off, hourly, daily, weekday and weekly schedules. Times follow the PC clock. Dot must be running. A missed task catches up once when access returns.

Approved desktop actions use an allowlist. Examples include Notepad, Calculator, File Explorer, Paint, Word, Excel, PowerPoint, VS Code and VLC when installed in their supported locations. Only supported main windows can be minimized, maximized or restored. Dot does not run arbitrary shell commands. Changes in external apps can be visible to meeting participants.

**Chat** uses Ollama on this PC with cloud disabled. The preferred model is `qwen3.5:0.8b`. **Settings → Local AI** lets you change the installed model and the preferred online provider. **Online** is optional and uses your own provider API key. Check free-tier availability before use. Review the destination and exact message before sending. Each send is independent and excludes local chat, files and memory. Leaving Online clears unsaved keys and conversation text.

## Storage and building

Dot stores application data under `D:\wt\Dot\out\data` for your Windows user. Models and build files stay on D:. Windows manages credentials and its own system caches. Local mode controls Dot’s own requests, not network access by unrelated programs.

Quit Dot before publishing. Run `.\Build.ps1` in PowerShell with the .NET 10 SDK installed. Tests use isolated profiles, temporary test folders, fake account credentials, synthetic images and offline provider responses. UI snapshots are in `obj\screens`. Pass `-Live` to exercise local Ollama on synthetic inputs. The Vosk model above is required for the offline detector tests.

## 7. Skydive voice automation (hands-free mode)

Open **Skydive** and click **Test voice**. Wait for the listening indicator, then say “Open Chrome.” This checks one phrase locally, shows the transcript and interpretation, and stops. It never launches an app, sends a message, or reads your screen. **Talk** and **Ctrl + Alt + V** run real commands. Use **Stop** or **Esc** to cancel.

### Test each feature

1. **Teach a name.** Enter only the misheard name, such as “Anna Ya”, and the correct spelling, “Ananyasri”. Click **Save name**. Restart Dot and use **Test voice** with “Message Anna Ya saying hello.” Check the contact shown. Each spelling applies to a whole WhatsApp recipient or Chrome profile. It leaves the message body and dictation alone. You can remove a spelling after confirming the change.
2. **Choose a contact.** If two Quick contacts share a first name, type “Message Sam saying hello” with that first name and click **Run**. Choose a numbered match. Verify the name, saved phone number and text. Click **Cancel**. For a real WhatsApp send, click **Approve & Send** or say “send it” while listening at the final preview. “Message Sam” alone opens the chat. Use “saying” to separate a multiword name from a message.
3. **Retry unclear speech.** Try a short fragment such as “Dara Niz” with **Talk**. Unrecognized short voice fragments ask for a fuller command before OCR or AI planning. Questions and typed requests can still use the selected local model. Speech uses the existing small English Whisper model or Windows Speech when unavailable. Private mode silences spoken responses.
4. **Apps and controls.** Use **Test voice** with “Open Shakthi profile.” To perform it, use **Talk** with the Chrome profile picker open. Use a full name if several profiles or apps match. For screen commands, bring the intended window forward and say “Click” followed by a unique visible label. A change of target or a sensitive screen can stop an action.
5. **External requests.** Type “Ask Claude to explain gravity” and click **Run**. Check the destination and prompt, then click **Cancel**. Google searches, AI prompts and Gmail drafts require button approval. Without a Gmail connection, approval opens a draft in the browser. Connected Gmail displays the sender, recipient, subject and body. These services use the internet.

If Skydive cannot verify the WhatsApp number, conversation header, message field, or AI destination, check the draft in the app and finish manually. Some Windows apps hide these details from accessibility tools. An attempted send does not establish delivery.
