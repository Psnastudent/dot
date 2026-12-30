# Optional English voices for Windows x64. Use -Mini for the larger model.
# See docs/kitten-voice.md for the KittenML and runtime credits.
param([switch]$Mini)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not [Environment]::Is64BitOperatingSystem -or $PSScriptRoot -notlike 'D:\*') {
    throw 'Run this script from the Dot folder on D: on 64-bit Windows.'
}

$models = Join-Path $PSScriptRoot 'models'
$target = Join-Path $models 'kitten-voice'
$build = Join-Path $PSScriptRoot '.build'
# Avoid redirects through junctions or symbolic links, including parent folders.
for ($folder = [IO.DirectoryInfo]::new($PSScriptRoot); $null -ne $folder; $folder = $folder.Parent) {
    if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Use a local folder on D: instead of $folder." }
}
foreach ($folder in $models, $build) {
    if ((Test-Path -LiteralPath $folder) -and ((Get-Item -Force -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Use a local folder on D: instead of $folder."
    }
}
if (Test-Path -LiteralPath $target) {
    Write-Output "The voice folder already exists at $target. No files were changed."
    return
}

function Get-DotKittenAsset([string]$Uri, [string]$File, [string]$Sha256) {
    if (Test-Path -LiteralPath $File) { throw "Refusing to overwrite $File." }
    Write-Output "Downloading $([IO.Path]::GetFileName($File))"
    Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $File
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Sha256) {
        throw "Integrity check failed for $File. Installation stopped."
    }
}

function Test-DotEnglishPhonemes([string]$Engine) {
    foreach ($name in 'espeak-ng.dll', 'espeak-ng-data\en_dict', 'espeak-ng-data\phontab',
             'espeak-ng-data\phonindex', 'espeak-ng-data\phondata', 'espeak-ng-data\lang\gmw\en-US') {
        if (-not [IO.File]::Exists((Join-Path $Engine $name))) { return $false }
    }
    $hash = (Get-FileHash -LiteralPath (Join-Path $Engine 'espeak-ng.dll') -Algorithm SHA256).Hash
    return $hash -eq '9588480F8197DF62FD8461A8431F8EAEC6E8E7749C5FFCBE7FEE656FE40A2189'
}

# Build a fresh pack on the same drive. Directory.Move refuses a competing install.
$scratch = Join-Path $build ('kitten-install-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $scratch 'voice'
[void][IO.Directory]::CreateDirectory($stage)
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
try {
    $env:TEMP = $env:TMP = $scratch
    if ($Mini) {
        $weights = $stage
        $base = 'https://huggingface.co/KittenML/kitten-tts-mini-0.8/resolve/c02725660cea441db4c383af69f1f26f5cd00947'
        $model = 'kitten_tts_mini_v0_8.onnx'
        $modelHash = '0F5BBAE4FC4800C98DBC544A87ECFA79510DE2FB8222DB30D12E5BFE9177DF91'
        $stylesHash = '40AD2638952B77B7B2F30127E2608E169FC69DD256B53BD8AAA3409A33193C42'
    } else {
        $weights = Join-Path $stage 'nano'
        [void][IO.Directory]::CreateDirectory($weights)
        $base = 'https://huggingface.co/KittenML/kitten-tts-nano-0.8-int8/resolve/84781d74e29ee25217551556398b42f80593a813'
        $model = 'kitten_tts_nano_v0_8.onnx'
        $modelHash = 'F7B0AFCBEE92870B32B8E0276D855B954DC25470C9F051B376AC7EEE537C76FC'
        $stylesHash = '8AA7CEE235ABB0739CB51E6559685F65A4DACD95568833D05699B1633F519B3F'
    }
    Get-DotKittenAsset "$base/$model" "$weights\$model" $modelHash
    Get-DotKittenAsset "$base/voices.npz" "$weights\voices.npz" $stylesHash

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $runtime = 'onnxruntime-win-x64-1.23.2'
    $zip = Join-Path $scratch "$runtime.zip"
    Get-DotKittenAsset "https://github.com/microsoft/onnxruntime/releases/download/v1.23.2/$runtime.zip" $zip '0B38DF9AF21834E41E73D602D90DB5CB06DBD1CA618948B8F1D66D607AC9F3CD'
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($entry in 'lib/onnxruntime.dll', 'LICENSE', 'ThirdPartyNotices.txt') {
            $file = $archive.GetEntry("$runtime/$entry")
            if ($null -eq $file) { throw "Missing ONNX Runtime file $entry." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($file, (Join-Path $stage $file.Name))
        }
    } finally { $archive.Dispose() }
    if ((Get-FileHash -LiteralPath "$stage\onnxruntime.dll" -Algorithm SHA256).Hash -ne 'DEC964AB1EE36CC9B0AE247D13B376627992FC57DEC0454354017AB8FD84F1EA') {
        throw 'ONNX Runtime library failed verification.'
    }

    if (-not (Test-DotEnglishPhonemes (Join-Path $models 'tamil-voice\piper'))) {
        $zip = Join-Path $scratch 'piper.zip'
        Get-DotKittenAsset 'https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip' $zip 'F3C58906402B24F3A96D92145F58ACBA6D86C9B5DB896D207F78DC80811EFCEA'
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            # Only eSpeak NG is needed from the verified Piper archive.
            foreach ($file in $archive.Entries) {
                if (!$file.Name -or ($file.FullName -ne 'piper/espeak-ng.dll' -and !$file.FullName.StartsWith('piper/espeak-ng-data/'))) { continue }
                $path = [IO.Path]::GetFullPath((Join-Path $stage $file.FullName))
                if (!$path.StartsWith("$stage\piper\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe Piper archive path.' }
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
                [IO.Compression.ZipFileExtensions]::ExtractToFile($file, $path)
            }
        } finally { $archive.Dispose() }
        if (-not (Test-DotEnglishPhonemes "$stage\piper")) { throw 'English pronunciation data failed verification.' }
    }
    [void][IO.Directory]::CreateDirectory($models)
    [IO.Directory]::Move($stage, $target)
    Write-Output "Installed the English voices at $target. Restart Dot to choose a voice."
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
