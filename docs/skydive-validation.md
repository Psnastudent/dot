# Skydive development build review

This is a focused follow-up to the preliminary review and the handoff. The source baseline is Dot v1.10.0 at `e0c9a92`. The results cover the local working tree. They do not certify a published version, all desktop applications, or the behavior of a meeting client.

**Bottom line.** The Release suite and both Windows probes passed. The highest remaining reliability risk is speech recognition. Use **Test voice** before enabling hands-free operation, and type names, numbers or important instructions. See [speech evidence](skydive-speech-evidence.md) and the [feature test guide](skydive-upgrade.md).

## What was already documented

The baseline README and guide describe Chat, Skydive, Routines, Settings, local Ollama and Whisper, voice commands, provider browser sign-in, privacy and screen access. Source inspection also found encrypted facts, action history, file undo, an action policy and time-limited confirmation. The old walkthrough remains a guide to the earlier release. Its screenshots and the handoff’s pass count are not evidence of this build.

The handoff reported a native shutdown problem around PDF rendering. The working tree uses the Windows PDF renderer on D3D11 WARP, GDI text rendering for note PDF export, and explicit WPF shutdown in the test runner. The full recheck exited normally. The original native thread trace and the handoff’s standalone desktop test were not independently reproduced.

## Measured on Windows

| Check | Result | What was exercised |
| --- | --- | --- |
| Release build with warnings treated as errors | Passed with 0 warnings and 0 errors | App and test project using .NET 10 WPF |
| Full offline suite | 56 PASS groups, process exit 0 in 37.364 s on the final run | WPF panels, local speech sample, simulated services, planning, credentials, files, notes, drawings, OCR, PDF and legacy Dot checks. Groups contain multiple assertions. |
| Windows capture probe | Exit 0 | A known background marker remained visible through an excluded layered window. The separate window tests check styles and protection. |
| Windows control probe | Exit 0 | A synthetic second process exposed real Windows UI Automation controls. The fixture moved between displays at 120 and 144 DPI, equivalent to 125% and 150%. |
| Local packaging | Passed | The Release publish folder contained 42 files. A separate copy with the test runner loaded the published Dot assemblies, opened the off-screen panel, exercised the new workspaces and exited 0. The executable, desktop runtime manifest, Google setup file, Vosk, SQLite, Whisper and WebView2 loaders were present. The embedded icon and compiled WPF resources were checked. |
| Archive | 24,072,711 bytes | All 42 ZIP entries matched their staged SHA-256 digests. The ZIP excludes tests, user data, replay audio, screenshots, credentials, databases and model weights. It requires an installed .NET 10 Windows Desktop runtime and the relevant optional local models. |

The first combined control probe could not obtain foreground focus. A separate retry passed. The fixture now validates that the new window belongs to its own child process before explicitly focusing it during setup. The final combined run passed, including the subsequent intentional focus loss. A separate Gemini selector check needed a WPF layout pass before asserting child visibility. The final run exercised that check with the rendered panel.

Build and package outputs are on drive D. In early runs, two inherited fixture tests explicitly created small temporary sample folders under Windows Local AppData on drive C, bypassing the redirected temporary directory. Their cleanup blocks ran. No matching leftover folders were found. Both fixtures were changed to use the isolated D-drive test root before the final runs. Path validation still checks that protected locations are refused.

## Findings and test boundaries

### Localized controls and monitor changes

- **Observed in code.** A blocklist alone cannot cover unknown languages or icon semantics. The final gate accepts known navigation names only with an enabled, accessible UIA role, stable runtime ID, safe metadata, matching bounds, a matching hit test and unchanged monitor identity, device name, rectangle and effective DPI. OCR can assist discovery. It cannot authorize a click. Unlabelled elements are excluded. Icon-only controls with an unknown or generic accessible name stay manual. A graphic with a verified accessible navigation name can be treated like that named control.
- **Exercised.** The child window's Tamil Settings button (அமைப்புகள்) was invoked exactly once. Other callbacks totalled zero. Cases included Tamil Send (அனுப்பு), Spanish Enviar, an arrow symbol, an unnamed button, an unknown label, a misleading Help control with a send identifier, OCR-only data, a cancelled token, relabelling, replacement at the original bounds, resize, relocation and focus loss. The check also supplied stale monitor data at fixed coordinates. Negative-origin and 200% overlay math were evaluated separately with synthetic geometry.
- **Limit.** No monitor was physically unplugged, and no scale setting was changed on the laptop. Windows accessibility providers can expose incomplete or deceptive details. The probe never clicked a real messaging or checkout app. A last-moment change after validation remains possible because separate applications do not share a transaction.

### Plans, approvals, history and Stop

- **Observed in code.** The policy stores a complete resolved action for up to two minutes. Draft text, recipient, sender, provider, API route, model, credential revision and applicable close destination participate in validation. A pending action is consumed once. Voice can select a numbered contact or cancel. A spoken “send it” or “close it” cannot approve. The displayed action summary is checked against the original. A changed contact requires review again.
- **At the destination.** Gmail checks the approved sender and rechecks after token acquisition. A browser Gmail draft discloses that its URL can remain in history. WhatsApp rechecks the active chat, header, editor, document, visible Send control, display and exact draft. The external AI application path asks for review again with the resolved window and chat location. It verifies the editor, approved text, focus and URL before submitting. A generic Return shortcut is restricted to recognized local document editors. Ctrl+S receives a separate window-specific review. Neither an application title nor a Send-button click proves delivery.
- **Exercised.** Tests changed displayed text, model settings, key contents under an unchanged key ID, selected contact, sender availability, target identity and expiry. The Gmail stub received no second write when approval failed at the last check. Synthetic WhatsApp controls covered Tamil, ambiguous recipients and changed drafts. A changed start window, pointer takeover or mid-plan focus switch aborted simulated execution. Stop cancelled a plan preview and the speech queue. Pre-cancelled file moves, undo and cleanup preserved pending history for a retry.
- **Limits.** The planner allows up to five steps. A multi-step plan stops at a sensitive step. Some requests need to be issued separately to show the full draft. Approval of a plan does not authorize a later send. Undo is scoped to drawings and reviewed file batches. Stopping a batch takes effect between file operations. A previously submitted request, an in-progress write or a shortcut already delivered to another app cannot be recalled. A preview of Ctrl+S identifies the window and shortcut. The target application controls the actual file write. Use the app directly to inspect an exact document diff.

### Speech, privacy and providers

- **Exercised.** The audio tests inject a preview reading “send it”, then simulate interruption, input loss or the recording limit. No actionable final result was produced. Ambiguous Windows Speech results were also rejected. Test voice, notes and drawing bypass normal command execution. Sentence playback begins before the complete response in the injected speech test. The speech benchmark used recorded and generated inputs with no microphone or real speaker output.
- **Recognition.** Six public human recordings were reused across clean, synthetic fan and synthetic office conditions. Speech detection improved from 15/18 to 18/18 on those samples. There were 77 word edits per 78 reference words in fixed Tamil and 92/78 in Auto. No full original transcript was exact. Detection alone cannot establish intent accuracy. The [measurement notes](skydive-speech-evidence.md) explain mixed-script scoring and tuning on one of the clips. No representative spontaneous Tanglish conversation or real-room echo test was available. A long pause can still cause a partial thought to look like a complete turn.
- **Latency.** The human replay medians were 1.419 s for Tamil and 3.422 s for Auto, excluding end-of-speech detection. The local small model produced the first token in 32.323 s cold and a median 1.518 s warm. A generated tone interrupted synthesis after 144–184 ms plus 3–39 ms for cancellation. Time to audible playback and the 1–2 s end-to-end goal remain unverified. The local Tamil and English arithmetic follow-ups were correct. The Tanglish example echoed the question.
- **Privacy.** Private mode suppresses spoken replies. Watch is opt-in, requires working protection, uses foreground changes or explicit questions and drops transient pixels. OCR, document text, notes and provider replies are kept outside the command planner. A local-only access transition stops active work. Assembly and UI checks covered credential storage, invalidated previews, disabled access, a synthetic sensitive screen and cancellation. Detection of sensitive text is heuristic. Do not dictate secrets, and remember that exported files are readable outside the app.
- **Providers.** Simulated OAuth, text APIs, HTTP errors, Gemini Live WebSocket messages and browser destination checks passed. Local chat remains available without a key. An interrupted online request may already have reached the provider. Declining approval ends the turn without sending. Browser sessions and direct API credentials are separate. The [Gemini Live WebSocket interface](https://aistudio.google.com/docs/live-api/get-started-websocket) is used for a single approved clip with [manual activity boundaries](https://aistudio.google.com/docs/live-api/capabilities#disable-automatic-vad). An always-open remote microphone, live video stream, provider tool execution and automatic retries are outside this build.
- **Not verified live.** No external email, WhatsApp message, Calendar event, provider login or API call was made for this verification. No external app was opened to perform a real task. Browser controls and account permissions may differ. Test meeting privacy from a second device using only harmless content, including the mini HUD, options and approvals. A Windows marker pass cannot guarantee invisibility in Meet, Teams, Zoom, OBS or hardware recording.

## Acceptance checklist

| Requested scenario | Evidence level | Remaining check |
| --- | --- | --- |
| 1–2. Tamil conversation and mixed speech | Recorded speech and text dialogue tested separately. Poor ASR result. | Consented spontaneous Tamil and Tanglish turns, exact entity and intent scoring |
| 3. Interruption | Synthetic onset, cancelled synthesis and streaming queue tests | Headset and speaker echo, latency at the listener |
| 4. Related follow-ups | Local arithmetic example and controlled history tests | Broader conversational quality, especially Tanglish |
| 5. Narration to notes | Synthetic segment delivery, redaction, outline, encrypted reopen and exports | Sustained microphone narration and factual accuracy of periodic summaries |
| 6–7. Generate and edit drawings | Final Tamil input routed to the WPF canvas. Shape edits, undo, redo, SVG, PNG and Mermaid tested. | Live voice accuracy for edits. General image generation and arbitrary SVG editing are outside scope. |
| 8. Screen explanation | Synthetic OCR, sensitive-window rules, stale Watch session and local routing | A live question over a chosen application and Tamil PDF OCR with the appropriate Windows language pack |
| 9. Multi-step PC work | Deterministic and model-plan fixtures, cancellation, UIA fixture | Real workflow across supported applications with permissions |
| 10. Network loss | Injected HTTP and socket failures | Physical network disconnect during an authenticated session |
| 11–12. Approval and cancellation | Changed drafts, destinations, fixture callbacks and task cancellation | Real services and delivery receipts |
| 13–15. Responsiveness, providers, compatibility | Clean test exit, WPF panels, legacy tests and framework-dependent packaging | Extended idle load, clean-machine install, provider accounts and a visual review on the user's preferred layout |

## Repeat the checks

Use PowerShell from the repository root. Keep build and temporary paths on drive D using the environment setup at the top of `Build.ps1`. These commands assume the existing package restore. Use a separate empty staging location when the installed app is open. The control probe briefly shows two test windows on an unlocked desktop. Do not run it during a meeting.

```powershell
dotnet build .\Tests\Dot.Tests.csproj -c Release --no-restore -warnaserror
$suite = '.\Tests\bin\Release\net10.0-windows10.0.19041.0\Dot.Tests.exe'
& $suite '.\obj\skydive-qa'
& $suite --capture-probe
& $suite --control-probe
dotnet publish .\Dot.csproj -c Release --no-restore -o .\.build\skydive-release\app -p:DebugType=None -warnaserror
```

The local test logs are under `.build` with names `skydive-final.log`, `skydive-capture.log` and `skydive-control.log`. The app ZIP is in `.build/skydive-release/`. The [manual exercises](skydive-upgrade.md) use harmless inputs. No installation or GitHub release is part of this verification.
