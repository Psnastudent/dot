# Offline Tamil replies

Dot reads Tamil script aloud with a local male Piper voice. To install it, open PowerShell in the Dot source folder on D: and run [InstallTamilVoice.ps1](../InstallTamilVoice.ps1).

    .\InstallTamilVoice.ps1

The script downloads about 86 MB from GitHub and Hugging Face. It checks the SHA-256 hashes before unpacking the Windows x64 engine and voice into `models\tamil-voice`. The installed pack takes about 102 MB. The installer keeps the 22 MB engine archive in `.build\tamil-install` and leaves an existing installation alone. For a standalone copy, place the script next to Dot.exe and run it there before opening Dot.

1. Test away from a meeting. Keep **Private** on and ask “தமிழில் பதில் சொல்லுங்கள். நீங்கள் எப்படி இருக்கிறீர்கள்?” The reply should appear silently.
2. Turn **Private** off, enable voice and spoken replies, and repeat the question. Tamil script should use the local Tamil voice. Latin-script Tanglish uses the selected Windows voice.
3. Mute Dot during a reply. Speech should stop. Turn **Private** back on when finished.

The voice runs only during a reply. Dot sends the text through a local pipe and plays the generated audio from memory. When the pack is unavailable, Dot looks for a Tamil voice installed in Windows. Otherwise it shows the reply as text. Speech recognition uses a separate multilingual Whisper model.

## Credits

The installer fetches the unmodified [Tamil Rasa Male voice by tinisoft](https://huggingface.co/tinisoft/piper-ta_IN-rasa_male-medium), trained on [AI4Bharat Rasa](https://huggingface.co/datasets/ai4bharat/Rasa), under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The Rasa paper is by Praveen Srinivasa Varadhan, Ashwin Sankar, Giri Raju and Mitesh M. Khapra, [INTERSPEECH 2024](https://arxiv.org/abs/2407.14056).

The [Windows Piper release](https://github.com/rhasspy/piper/releases/tag/2023.11.14-2) comes from the archived [Rhasspy Piper project](https://github.com/rhasspy/piper). Its dependencies include [eSpeak NG](https://github.com/espeak-ng/espeak-ng) and [ONNX Runtime](https://github.com/microsoft/onnxruntime). The engine and model are downloaded separately from their publishers.
