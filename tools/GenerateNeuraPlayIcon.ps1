param(
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\Assets\NeuraPlay.ico'),
    [string]$PreviewPath = (Join-Path $PSScriptRoot '..\Assets\NeuraPlay-preview.png')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$visual = [System.Windows.Media.DrawingVisual]::new()
$context = $visual.RenderOpen()

$tileBrush = [System.Windows.Media.LinearGradientBrush]::new()
$tileBrush.StartPoint = [System.Windows.Point]::new(0, 0)
$tileBrush.EndPoint = [System.Windows.Point]::new(1, 1)
$tileBrush.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(16, 36, 59), 0))
$tileBrush.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(7, 17, 29), 1))

$logoBrush = [System.Windows.Media.LinearGradientBrush]::new()
$logoBrush.StartPoint = [System.Windows.Point]::new(0, 0)
$logoBrush.EndPoint = [System.Windows.Point]::new(1, 1)
$logoBrush.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(138, 215, 255), 0))
$logoBrush.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(52, 140, 245), 0.55))
$logoBrush.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(47, 98, 236), 1))

$outlineBrush = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(36, 68, 102))
$outlinePen = [System.Windows.Media.Pen]::new($outlineBrush, 3)
$context.DrawRoundedRectangle($tileBrush, $outlinePen, [System.Windows.Rect]::new(8, 8, 240, 240), 58, 58)

$logoGeometry = [System.Windows.Media.Geometry]::Parse('M54,190 L54,66 L91,66 L165,154 L165,66 L202,66 L202,190 L166,190 L91,102 L91,190 Z')
$context.DrawGeometry($logoBrush, $null, $logoGeometry)
$accent = [System.Windows.Media.Geometry]::Parse('M167,154 L191,182 L165,182 L143,156 Z')
$accentBrush = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(105, 216, 255))
$context.DrawGeometry($accentBrush, $null, $accent)
$context.Close()

$bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new(256, 256, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($visual)
$pngEncoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
$pngEncoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$pngStream = [System.IO.MemoryStream]::new()
$pngEncoder.Save($pngStream)
$pngBytes = $pngStream.ToArray()

$outDir = Split-Path -Parent $OutputPath
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
[System.IO.File]::WriteAllBytes($PreviewPath, $pngBytes)

$iconStream = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($iconStream)
$writer.Write([UInt16]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]1)
$writer.Write([Byte]0)
$writer.Write([Byte]0)
$writer.Write([Byte]0)
$writer.Write([Byte]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]32)
$writer.Write([UInt32]$pngBytes.Length)
$writer.Write([UInt32]22)
$writer.Write($pngBytes)
$writer.Flush()
[System.IO.File]::WriteAllBytes($OutputPath, $iconStream.ToArray())

$writer.Dispose()
$iconStream.Dispose()
$pngStream.Dispose()
Write-Output "Created $OutputPath"
