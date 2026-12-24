# Render the same vector art used for the floating button as a multiresolution Windows icon.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$art = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText((Join-Path $PSScriptRoot "Aurora.xaml")))
$sizes = 16,24,32,48,64,128,256
$frames = [System.Collections.Generic.List[byte[]]]::new()
foreach ($px in $sizes) {
    $art.Measure([Windows.Size]::new($px, $px))
    $art.Arrange([Windows.Rect]::new(0,0,$px,$px))
    $art.UpdateLayout()
    $surface = [Windows.Media.Imaging.RenderTargetBitmap]::new($px,$px,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $surface.Render($art)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($surface))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    $frames.Add($stream.ToArray())
    $stream.Dispose()
}
$file = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'Dot.ico')))
try {
    $file.Write([uint16]0)
    $file.Write([uint16]1)
    $file.Write([uint16]$sizes.Length)
    $offset = 6 + 16 * $sizes.Length
    for ($i = 0; $i -lt $sizes.Length; $i++) {
        $size = [byte]($sizes[$i] % 256)
        $file.Write([byte[]]@($size,$size,0,0,1,0,32,0))
        $file.Write([int]$frames[$i].Length)
        $file.Write([int]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $file.Write($frame) }
} finally { $file.Dispose() }
