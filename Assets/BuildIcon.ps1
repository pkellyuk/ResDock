# Run in Windows PowerShell (STA) to regenerate all PNG-compressed ICO frames.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$drawing = [Windows.Markup.XamlReader]::Parse((Get-Content "$PSScriptRoot\ResDock.vector.xml" -Raw))
$sizes = 16,20,24,32,40,48,64,96,128,256
$stream = [IO.MemoryStream]::new()
$ico = [IO.BinaryWriter]::new($stream)
$ico.Write([uint16]0)
$ico.Write([uint16]1)
$ico.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
$images = [Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.PushTransform([Windows.Media.ScaleTransform]::new($size / 64, $size / 64))
    $context.DrawDrawing($drawing)
    $context.Pop()
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $png = [IO.MemoryStream]::new()
    $encoder.Save($png)
    $images.Add($png.ToArray())
    $ico.Write([byte]($size % 256))
    $ico.Write([byte]($size % 256))
    $ico.Write([uint16]0)
    $ico.Write([uint16]1)
    $ico.Write([uint16]32)
    $ico.Write([uint32]$png.Length)
    $ico.Write([uint32]$offset)
    $offset += $png.Length
    $png.Dispose()
}
foreach ($bytes in $images) { $ico.Write($bytes) }
[IO.File]::WriteAllBytes("$PSScriptRoot\ResDock.ico", $stream.ToArray())
$ico.Dispose()
