# Rebuild the application icon with Windows Presentation Foundation.
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName PresentationCore,WindowsBase
$images = @()
foreach ($size in 16, 24, 32, 48, 64, 128, 256) {
    $visual = [System.Windows.Media.DrawingVisual]::new()
    $drawing = $visual.RenderOpen()
    $drawing.PushTransform([System.Windows.Media.ScaleTransform]::new($size / 64.0, $size / 64.0))
    $bg = [System.Windows.Media.LinearGradientBrush]::new(
        [System.Windows.Media.ColorConverter]::ConvertFromString("#18B7FA"),
        [System.Windows.Media.ColorConverter]::ConvertFromString("#2856ED"), 60)
    $drawing.DrawRoundedRectangle($bg, $null,[System.Windows.Rect]::new(0,0,64,64),17,17)
    $pen = [System.Windows.Media.Pen]::new([System.Windows.Media.Brushes]::White,5.0)
    $pen.StartLineCap = $pen.EndLineCap = $pen.LineJoin = "Round"
    $drawing.DrawGeometry($null, $pen, [System.Windows.Media.Geometry]::Parse("M 32,14 L 32,38 M 21,28 L 32,39 L 43,28 M 15,40 L 15,44 Q 15,50 21,50 L 43,50 Q 49,50 49,44 L 49,40"))
    $drawing.Pop()
    $drawing.Close()
    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $png = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $buffer = [System.IO.MemoryStream]::new()
    $png.Save($buffer)
    $images += ,$buffer.ToArray()
    $buffer.Dispose()
}
$stream = [System.IO.File]::Create((Join-Path $PSScriptRoot 'Logo.ico'))
$writer = [System.IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    $i = 0
    foreach ($size in 16, 24, 32, 48, 64, 128, 256) {
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
        $i++
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image) }
}
finally { $writer.Dispose() }
