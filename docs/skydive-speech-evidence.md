# Skydive speech evidence on the i3

**The small local model was unreliable for these recordings.** Fixed Tamil was generally faster than Auto. Neither mode produced a complete exact transcript on any of the six original human recordings. Keep the transcript visible, check names and numbers, and use typed corrections for important actions. These observations do not establish a general accuracy rate for Tamil speakers.

## Human recordings and added noise

The inputs were six public Common Voice Tamil recordings from the [ASR-Tamil-cleaned test split](https://huggingface.co/datasets/Prajwal-143/ASR-Tamil-cleaned/viewer/default/test), totaling 26.1 seconds. Rows 17, 81, 95 and 99 were Tamil. Row 7 included English words written in Tamil script and row 438 included English names in Latin script. Speaker IDs were unavailable. This gives limited mixed-language coverage. Spontaneous Tanglish, live commands, room acoustics and the laptop microphone remain untested.

| Input | Tamil edits / words | Auto edits / words | Tamil median decode | Auto median decode |
| --- | ---: | ---: | ---: | ---: |
| Original audio | 26 / 26 | 28 / 26 | 1.592 s | 3.422 s |
| Synthetic fan, 15 dB SNR | 25 / 26 | 26 / 26 | 1.602 s | 4.167 s |
| Synthetic office noise, 10 dB SNR | 26 / 26 | 38 / 26 | 1.339 s | 3.073 s |
| All conditions | 77 / 78 | 92 / 78 | 1.419 s | 3.422 s |

- The same six recordings were reused in each condition. The revised conversation capture stage returned audio in 18 of 18 trials. Its reported trailing silence ranged from 680 to 1,160 ms.
- Both language modes received the same captured samples. Tamil returned text for 18 of 18 submitted segments and Auto for 15 of 18. Auto returned empty text for row 438 in every condition despite 7 seconds of captured input. The medians include these empty responses. The longest decode took 13.194 seconds.
- Word error rate was 98.7% for Tamil and 117.9% for Auto. Insertions can raise this measure above 100%. Script and spelling matter heavily. For example, Auto recognized “third floor” in English on row 7 while the reference used Tamil script. That still counts as word errors. No semantic matching or command execution was scored.
- The full rerun took 118 seconds. At 116 seconds the harness had used 437 CPU seconds across eight logical processors, about 47% of total capacity. Its sampled peak working set was 293 MiB. A separate `dotnet` process was observed during the run. The conditions ran in fixed order, with varying clip length and uncontrolled system load. Neither faster later runs nor differences from the earlier benchmark demonstrate a speed improvement.

### Why one recording was missed

In the first run only 15 of 18 trials produced audio. The 4.54-second row 99 failed in all three conditions. Replaying its original waveform through an instrumented copy of `VadSegmenter` showed a strong low-frequency onset. The first frames fell below the required speech-band ratio, raising the estimated noise floor from about 0.004 to 0.027. At most two consecutive frames qualified where three were required.

The revised adaptive detector slows that noise estimate for strong low-band input while preserving the onset thresholds. With 800 ms of pre-roll it retained audio from 1.52 s, before the strong onset at 1.68 s. Row 99 then produced 2.96, 2.96 and 3.12 seconds of input respectively. All three yielded incorrect text. Earlier exact word edits were 78/78 for Tamil and 85/78 for Auto. The improved detection did not translate into reliable recognition, and Auto made more word errors. The revised detector was tuned using this sample, so these six recordings are no longer an independent evaluation set.

A separate noise-only check tested 12 simulated profiles with five seeds in each focus mode, 12 seconds of input followed by 2 seconds of silence. Before and after the change, the detector completed false segments in 21/60 soft, 5/60 focused and 0/60 strict trials. All five focused detections were a modulated 260 Hz traffic-like tone. Several profiles were deterministic. These are counts of completed segments on test signals. They cannot establish a real-room false activation rate or show that an action would run.

## Synthetic speech and local conversation

Five synthetic samples covered a greeting and four short Piper utterances, including one mixed-language sentence. All five triggered speech detection. Clip duration was 1.40–2.35 s and trailing silence was 680–1,040 ms.

| Mode | Median decode | Range | Word edits / 21 |
| --- | ---: | ---: | ---: |
| Tamil | 1.639 s | 1.118–1.858 s | 16 |
| Auto | 3.699 s | 3.089–4.492 s | 15 |

The isolated speech process reached a peak working set of 287 MiB. During synthetic decoding its CPU use was 38.7–50.2% of total logical CPU capacity. These values exclude the separate local model and speech synthesis processes. The synthetic clips and human recordings differ in length and content, so their latencies are not directly comparable.

Three timed interruption trials used a strong 950 Hz tone after a weaker tone with a fixed reported playback level. Each triggered once after 144–184 ms. Cancelling the running Piper synthesis took another 3–39 ms. Rendering a separate short Tamil reply to a complete audio buffer took 1.811–2.166 s. No audio was played. This leaves audible response latency, acoustic echo rejection and actual speech interruption unverified.

With local Ollama and `qwen3.5:0.8b`, the first cold text response began after 32.323 s. Five subsequent first-content times ranged from 1.062 to 1.969 s with a median of 1.518 s. Two-turn Tamil and English questions about three books plus two more produced the expected counts. The corresponding typed Tanglish replies largely repeated the questions. These timings do not demonstrate a one-to-two-second voice round trip.

## How the measurements were checked

1. The local .NET 10 Release harness linked Skydive's capture, speech and conversation code on Windows with an i3-1215U and eight logical processors. It reused Whisper.net 1.9.6 and multilingual `ggml-base-q5_1.bin`. The harness used audio samples in memory, with no live microphone, account, or desktop action.
2. The six original files were checked against the local SHA-256 manifest, and their filenames and references against the cached test rows. To repeat the selection, use Common Voice Tamil file numbers 26854276, 26344324, 26756634, 28718077, 32208899 and 25961344 in the row order above.
3. Convert each to 16 kHz mono signed 16-bit PCM. Add 600 ms of silence before and 2,080 ms after. Process 40 ms frames through `CaptureUtteranceAsync`. For the two noise conditions, use a seeded noise bed over the padded sample, scaling to the target RMS ratio across the original clip. The fan used 110 and 220 Hz tones plus filtered noise. The office simulation used filtered noise and short impulses. These were synthesized approximations.
4. Run `TranscribeConversationAsync` for Tamil and Auto on each returned segment. Measure decode time separately from capture and endpoint delay. Normalize to Unicode NFC, lowercase, tokenize runs of letters, combining marks or digits, then sum word-level Levenshtein edits. Count missing transcripts as deletions. Divide by total reference words for the condition.
5. The review recomputed every word-edit count from the saved text, matched both sets of 36 human-condition records to their console logs and verified all ten synthetic scores. The synthetic scores predate the noise-floor adjustment. Under the ignored `.build/phase6-audio` folder, `human/wer.tsv` is the initial run and `human/verified-wer.tsv` is the post-change run. The local harness, media, hypotheses and timing logs stay out of the distributable app. Changes to the speech pipeline require a fresh run before claiming improvement.

## What a completed recording means

The human replay ended on a VAD pause. It did not click a button, dispatch an action or interpret the transcripts as commands. The following boundaries are visible in source and can be checked separately.

- `WhisperSpeechEngine.CaptureAsync` keeps interim text in a display callback. In ordinary voice turns a hard recording limit or an interrupted input stream without a natural endpoint rejects the utterance. A silence timeout returns no command audio. Live Notes has its own queue and can flush a final fragment on an explicit finish. That queue goes to notes only.
- `AudioPipelineChecks.CheckIncompleteTurnsAsync` injects the preview “send it” and exercises Stop, simulated disconnect and a recording limit. Its assertions require a cleared preview and no final endpoint. `SkydiveAcceptanceChecks` injects complete strings into the orchestrator. These tests cover separate boundaries. They do not measure whether a human pause in the middle of a sentence will be misidentified as a final endpoint.
- `SkydiveOrchestrator.AcceptedFallback` checks whether the Windows speech result needs review, has an alternative or falls outside its confidence range before allowing a non-test command. This branch is separate from the Whisper recording benchmarks.

For a future consented microphone test, use **Test voice** with unrelated private content closed. Repeat each phrase in quiet and with a fan, include native Tamil and spontaneous Tanglish speakers, and score missed speech, false starts, command intent and exact recipient names separately. Verify that stopping mid-phrase never submits a command. Keep sensitive actions behind an explicit review regardless of speech accuracy.
