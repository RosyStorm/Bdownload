# Generate a high-DPI side panel with the project's own icon.
using namespace System.Drawing
using namespace System.Drawing.Drawing2D
param([Parameter(Mandatory)][string]$Destination)
$canvas = [Bitmap]::new(328, 628, [Imaging.PixelFormat]::Format24bppRgb)
$draw = [Graphics]::FromImage($canvas)
$fill = [LinearGradientBrush]::new([Rectangle]::new(0,0,328,628),
    [Color]::FromArgb(222,248,255), [Color]::FromArgb(154,183,255), [single]68)
$stroke = [Pen]::new([Color]::FromArgb(170,255,255,255), 2)
$logo = [Icon]::new("$PSScriptRoot\..\src\Logo.ico", 128, 128)
try {
    $draw.SmoothingMode = [SmoothingMode]::AntiAlias
    $draw.FillRectangle($fill, 0, 0, 328, 628)
    foreach ($r in 112, 156, 216, 300, 398) {
        $draw.DrawEllipse($stroke, (164-$r), (263-$r), (2*$r), (2*$r))
    }
    $draw.FillEllipse([Brushes]::White, 74, 173, 180, 180)
    $draw.DrawIcon($logo, 100, 199)
    $draw.FillEllipse([Brushes]::White, 35, 161, 14, 14)
    $draw.FillEllipse([Brushes]::White, 269, 443, 16, 16)
    $canvas.Save($Destination, [Imaging.ImageFormat]::Bmp)
} finally {
    $logo.Dispose()
    $stroke.Dispose()
    $fill.Dispose()
    $draw.Dispose()
    $canvas.Dispose()
}
