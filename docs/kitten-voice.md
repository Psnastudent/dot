# Offline English voices for Skydive

Dot uses the [KittenTTS voice family supported by VoiceStudio](https://github.com/debpalash/VoiceStudio/blob/main/docs/engines/kittentts.md). The default **Nano 0.8 INT8** pack favors fast replies on an i3. The larger **Mini 0.8** pack uses VoiceStudio’s original starter model. Both generate English speech on the laptop’s CPU, with the same eight speaker names. No VoiceStudio server, Python installation, GPU, account, recording or API key is needed. Tamil script uses the separate [offline Tamil Piper voice](tamil-voice.md). The English presets do not speak Tamil natively.

## Choose a voice

1. Open **Settings → Skydive → Spoken voice**. If you see the KittenTTS choices, skip installation. Dot uses **Bella** by default when this pack is available and you have no saved voice selection.
2. Choose **Bella**, **Jasper**, **Luna**, **Bruno**, **Rosie**, **Hugo**, **Kiki** or **Leo**. Start with **Speed** at zero.
3. Away from a screen share or meeting, turn **Private** off, enable voice and spoken replies, and select **Preview**. Try a second voice at the same speed to compare. Keep the one you prefer.
4. In **Skydive → Chat only**, type “How are you today?” and then “Can you say that more casually?” to check conversational delivery. Test Tamil separately with “தமிழில் பதில் சொல்லுங்கள். நீங்கள் எப்படி இருக்கிறீர்கள்?”
5. Turn **Private** back on. Replies and previews should stay silent. The microphone is unnecessary for a typed conversation.

## Install the optional pack on Windows x64

Save your work and quit Dot first. Keep [InstallKittenVoice.ps1](../InstallKittenVoice.ps1) beside `Dot.csproj` in the source tree or beside `Dot.exe` in a standalone folder on D:. Open PowerShell in that folder. Choose one command for a fresh installation.

| Voice pack | PowerShell command | Download | Installed |
| --- | --- | ---: | ---: |
| Nano 0.8 INT8 (recommended) | `.\InstallKittenVoice.ps1` | 106 MB | 42 MB |
| Mini 0.8 | `.\InstallKittenVoice.ps1 -Mini` | 160 MB | 96 MB |

These approximate sizes include ONNX Runtime and assume the installer can reuse the pronunciation files in `models\tamil-voice\piper`. Otherwise it downloads a further **22 MB** Piper archive and installs **18 MB** of eSpeak NG files under `models\kitten-voice\piper`. You can use English independently of the Tamil voice.

The installer downloads from Hugging Face and GitHub, checks SHA-256 digests and stages files in a new `.build\kitten-install-…` directory on D:. It leaves the downloaded archives there. Allow about **175 MB** of free space for Nano or **220 MB** for Mini. Restart Dot after installation.

### Existing installations

Both commands leave any existing `models\kitten-voice` folder untouched. An existing Mini installation still works. Nano stores its model and matching `voices.npz` in the `nano` subfolder. Mini keeps its pair directly in `models\kitten-voice`. If both pairs are present, Dot prefers Nano. To switch packs, quit Dot and keep a backup of the entire existing folder under a different name on D: before running the desired installer command. Keep each model with its own voice file.

If voices are missing, check that the app and pack are in the same installation, the installer completed successfully, and the shared Tamil engine is still present if reused. For a silent preview, check Private mode, the voice toggle, spoken replies and your audio output before changing files.

## Sources and credits

- **KittenML** provides the [Nano 0.8 INT8 checkpoint](https://huggingface.co/KittenML/kitten-tts-nano-0.8-int8/tree/84781d74e29ee25217551556398b42f80593a813) and [Mini 0.8 checkpoint](https://huggingface.co/KittenML/kitten-tts-mini-0.8/tree/c02725660cea441db4c383af69f1f26f5cd00947), each with its own eight preset voice embeddings, under [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0). The installer downloads the selected files unchanged from KittenML.
- **KittenML, KittenTTS 0.8**. Dot’s C# adapter in [KittenVoice.cs](../Skydive/KittenVoice.cs) adapts the checkpoint vocabulary, phoneme token ordering, input boundaries and length-based voice selection from `TextCleaner` and `_prepare_inputs` in [KittenML’s ONNX reference implementation](https://github.com/KittenML/KittenTTS/blob/0.8/kittentts/onnx_model.py), licensed under [Apache 2.0](https://github.com/KittenML/KittenTTS/blob/0.8/LICENSE). Dot uses native eSpeak NG phonemization and reads the selected voice vector directly from the preset archive. VoiceStudio is the reference for engine and voice selection.
- **Microsoft ONNX Runtime 1.23.2** is distributed under the [MIT license](https://github.com/microsoft/onnxruntime/blob/v1.23.2/LICENSE). The installer extracts the CPU runtime, `LICENSE` and `ThirdPartyNotices.txt` from the [Windows x64 release](https://github.com/microsoft/onnxruntime/releases/tag/v1.23.2).
- **Rhasspy Piper** supplies the [Windows archive](https://github.com/rhasspy/piper/releases/tag/2023.11.14-2). That version of Piper is [MIT licensed](https://github.com/rhasspy/piper/blob/2023.11.14-2/LICENSE.md), copyright 2022 Michael Hansen. The separate [eSpeak NG library and data](https://github.com/espeak-ng/espeak-ng) handle pronunciation. See the [GPL v3 license](https://github.com/espeak-ng/espeak-ng/blob/master/COPYING) and upstream notices for these components.
