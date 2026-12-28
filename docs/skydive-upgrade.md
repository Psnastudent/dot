# Skydive upgrade

## Starting point and implementation plan

The starting point is Dot v1.10.0, a Windows .NET 10 WPF application. SkydiveView owns the panel, SkydiveHud is its protected compact window and SkydiveOrchestrator owns the listening loop, cancellation, planner and approval gates. The separate Dot Chat, orb, four provider views, Google login and window navigation stay in place.

1. Instrument Whisper.net and NAudio, then improve the input device path, multilingual decoding, endpoint detection and bounded previews.
2. Stream local replies and speech. Support interruption with explicit microphone consent, immediate Stop, session isolation and recovery.
3. Redesign only the embedded Skydive panel and HUD. Keep the mic, mode, active provider, emergency stop and current task visible.
4. Extend the existing planner, ActionPolicy, reviewed outbound requests and encrypted Knowledge store. Keep tools separate from conversation.
5. Connect private live notes, diagrams and document questions. Only a final user utterance can enter a tool. Content in notes, files, screenshots and provider output is data.
6. Repeat Release checks, measure offline synthetic audio on the i3 and list tests requiring a person or provider credentials.

## Audit before changes

- Voice.cs uses Windows speech with command grammar for regular Dot. Skydive already has a CPU Whisper.net runtime, a cached native factory, 40 ms microphone buffers and a band-filtered VAD. Its previous fixed 850 ms end pause, default-device-only input and serial capture then recognition caused delays and gaps. Continuous mode repeated the loop after the whole answer.
- Commands use English phonetic rewrites and name hints. Conversation already requests multilingual base Q5 for Auto, Tamil and Tanglish. Sharing command vocabulary or using the English-only model for Tamil would bias the transcript. Even with the right model a generated Tamil greeting had a one-word substitution. Language detection alone does not resolve accent, code switching or model capacity.
- LocalAi streams from a verified loopback Ollama server, but Skydive consumed the complete string. LocalConversation already bounds history. Tamil uses optional local Piper, English uses Windows voices. The existing interruption test measures cancellation of an injected synthesizer, not microphone interruption.
- Existing SkydiveParser, structured planner, ActionPolicy, UI Automation, Windows OCR and window Watch are reusable. The provider browser views are interactive sessions. Only the separate credential-backed API clients support programmatic text requests.
- Knowledge uses SQLite with current-user DPAPI for facts. Preferences and the Windows credential store already hold settings and secrets. These remain separate from the live transcript. The existing ConversationRoutingChecks were present but absent from the main test entry point.
- The machine used for checks has an Intel Core i3-1215U. The baseline Release build and the Windows marker capture probe passed. The final build, caches and temporary test folders are on drive D. The [validation report](skydive-validation.md) explains the earlier temporary-folder exception.

## Try the development build

Keep **Private** on and start in **Local**. If this is your first test, use typed commands and fictional data. A real app or browser that Dot opens can be visible to a meeting. Keep passwords, personal numbers and private files out of the exercise.

| Feature | Steps | Expected result |
| --- | --- | --- |
| Listening | In **Settings → Skydive settings**, choose a microphone. In **Skydive → Chat → தமிழ்**, click **Test voice** and say “வணக்கம்”. Repeat with a mixed phrase and with the fan on. | Look at the input meter and compare the text. A test never runs the recognized command. If the mic is missing, refresh inputs and select it again. |
| Chat | Type “Ravi has three books” and then “He bought two more. How many now?” Try “ரவி கிட்ட மூன்று புத்தகங்கள் இருக்கு” and “இன்னும் இரண்டு வாங்கினா மொத்தம் எத்தனை?” | The local conversation should use the previous turn. Inspect the answer. **Clear** resets the context. The small model can get this wrong. |
| Turn taking | Outside meetings, with headphones, enable continuous conversation, spoken replies and headset interruption. Turn Private off only for this test. Interrupt a long local answer. Then press **Stop** and re-enable Private. | The old speech and generation should stop. The new turn should use the correction. Private mode keeps playback silent. |
| Commands | Select **Commands**. Try **Test voice** with “அடுத்த பாட்டு போடு” or “Chrome open pannu”. Type “open Notepad then type hello”. | The first two are tests. Review both planned steps for the third and click **Cancel**. No app should open. |
| Approvals | Enter a fictional recipient in Quick contacts. Type “Message Sam saying hello”, choose the right contact, check the destination and draft and cancel. | A number chooses a contact. The final click authorizes the action. A changed or expired preview needs a new review. |
| Live Notes | Click **Live notes**. To use the microphone deliberately, click **Start notes** or request “Skydive, நான் சொல்றதை notes எடுத்துக்கோ.” Narrate a task. Pause, resume, finish and reopen **Library**. | Check the separate transcript, editable outline and action items. A command in the narration stays in the note. Choose AI summaries every 15, 20 or 30 seconds, or turn them off. Review the contents and local path before exporting TXT, Markdown or PDF. Exported files are readable by other software. |
| Drawing | Type “ஒரு network architecture diagram வரை.” Select Server and enter “இதோட color-ஐ blue-ஆ மாத்து.” Try **Undo**, **Redo**, **Fit** and **Files**. | Shapes and links remain editable. Export a new SVG and reopen it in Skydive. PNG is a snapshot. Mermaid is generated text. Reopening is limited to SVGs with Skydive metadata. |
| Memory | Open the gear → **Memory** and save a harmless fact after reviewing it. Enable **Use approved facts**. Restart, reopen the list, ask a related local question, then review an edit or removal. | Only approved facts persist to the encrypted store. A proposed conversation summary is an editable draft. Disabling memory or changing a fact resets the current local chat. |
| Files | Open the gear → **Sort files**. Choose a dedicated test folder on D with two disposable files. Review all paths, approve, then **Review undo** and approve the reversal. | Files with changed identity or occupied targets are skipped. Stop ends the batch at an item boundary and retains history for completed moves. Undo has its own review. |
| Documents | From the gear open **Documents**. Choose a small test folder with code, plain text and a PDF. Select a page and ask what it says. | The document stays local. OCR availability depends on installed Windows languages. A document cannot issue a command. |
| Screen | In **Commands**, choose **Watch window** with capture protection working. Focus a harmless error message. Ask “What is this error?” Pause and then stop. | The active window is refreshed on changes and questions. Answers remain in Skydive. If blocked, check the active app, privacy state and local model. |
| Providers | In **Chat** open the gear, choose a provider and review the API settings. Use fictional text to open the preview and cancel it. For Gemini Live, review a single short sample outside Private mode. | Online turns are opt-in. Only the displayed text or reviewed audio is shared after approval. Cancel ends the turn. Browser sign-in is separate. No keys are needed for Local. |

**மைக் உதவி** — முதலில் **Test voice** அழுத்தி, நீங்கள் சொன்னதைச் சரியாக எழுதியிருக்கிறதா என்று பாருங்கள். தவறாக இருந்தால் தட்டச்சு செய்யுங்கள். பேச **Chat → தமிழ்**, வேலை செய்ய **Commands**, நிறுத்த **Stop**. ஒரு செய்தியை அனுப்பும் முன் பெறுநர் பெயர், எண், செய்தி ஆகியவற்றைச் சரிபாருங்கள்.

## Implementation by phase

All paths below are relative to the project root. The existing WPF application and .NET 10 dependency set remain in place.

| Phase | Main changes |
| --- | --- |
| 1. Listening | `Skydive/AudioInput.cs`, `AudioTranscripts.cs`, `VadSegmenter.cs`, `WhisperSpeechEngine.cs` and `TurnDiagnostics.cs` handle device choice, conversion, endpoint detection, preview cancellation, cached models and timing. |
| 2. Conversation | `Assistant/LocalConversation.cs`, `Skydive/StreamingReply.cs`, `SkydiveSpeaker.cs`, `ConversationProvider.cs`, `GeminiLive.cs` and `ServiceReview.cs` handle context, phrase playback, interruption, direct requests and review. |
| 3. Interface | `SkydiveView`, `SkydiveHud`, `VoicePulse.cs`, `SkydiveSettings` and `SkydiveSettingsView` update voice controls and indicators. `PanelWindow.xaml.cs`, `Privacy.cs` and `WakeWord.cs` connect session ownership, transitions and lock handling. |
| 4. Actions | `SkydiveOrchestrator.cs`, `SkydiveAction.cs`, `ActionPolicy.cs`, `SkydiveParser.cs`, `SkydiveTanglish.cs`, `InputDriver.cs`, `UiInspector.cs`, `AppCatalog.cs`, `MediaBridge.cs`, `WhatsAppBridge.cs`, `AiAppBridge.cs`, `SkydiveGoogleBridge.cs`, `Google/GoogleWrites.cs` and `Capture/ScreenPicker.cs` extend the existing planner, target checks and final authorization. |
| 5. Workspaces | `Skydive/SessionWorkspaces.cs`, `WorkspaceNavigation.cs`, `Notes/`, `Drawing/`, `DocumentTools.cs`, `DocumentView` and `LocalDeskView` provide local tools. `LocalTools/Organizer.cs` and `Sequence.cs` handle guarded file batches and Tamil search terms. |
| 6. Verification | The console test runner includes speech, policy, provider, drawing, document, memory, file, UI and cancellation checks. See the [validation report](skydive-validation.md) and [speech evidence](skydive-speech-evidence.md) for results, methods and gaps. |
