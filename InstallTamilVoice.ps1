# Optional local Tamil speech for Dot. See docs/tamil-voice.md for credits and licenses.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$target = Join-Path $PSScriptRoot 'models\tamil-voice'
if (Test-Path -LiteralPath $target) {
    Write-Output "The voice folder already exists at $target. No files were changed."
    return
}

function Get-DotVoiceAsset([string]$Uri, [string]$File, [string]$Sha256) {
    if (!(Test-Path -LiteralPath $File)) {
        Write-Output "Downloading $([IO.Path]::GetFileName($File))"
        Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $File
    }
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Sha256) {
        throw "Integrity check failed for $File. Installation stopped."
    }
}

$scratch = Join-Path $PSScriptRoot '.build\tamil-install'
$stage = Join-Path $scratch 'voice'
[void][IO.Directory]::CreateDirectory($stage)
$zip = Join-Path $scratch 'piper.zip'
$base = 'https://huggingface.co/tinisoft/piper-ta_IN-rasa_male-medium/resolve/0b041f8e882b1e6f41f427169be25bcb0e94f352'
$model = 'ta_IN-rasa_male-medium.onnx'
Get-DotVoiceAsset 'https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip' $zip 'F3C58906402B24F3A96D92145F58ACBA6D86C9B5DB896D207F78DC80811EFCEA'
Get-DotVoiceAsset "$base/$model" "$stage\$model" '0DF057808D684CE59E3FD1CB02D6BFD5EF860D14A9E3C515C65CA5C61062CE39'
Get-DotVoiceAsset "$base/$model.json" "$stage\$model.json" 'B4E9C2B637D80F4A6DE1BE6FFD6C7AE1BC97A1420698E2BF9DF7FEDC352488D1'
Expand-Archive -LiteralPath $zip -DestinationPath $stage -Force
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
[IO.Directory]::Move($stage, $target)
Write-Output "Installed the offline Tamil voice at $target"
