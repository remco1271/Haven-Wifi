# Turns assets\icon.svg (simple filled paths only) into assets\icon.ico with all sizes Windows uses.
Add-Type -AssemblyName PresentationCore, WindowsBase
$dir = Join-Path $PSScriptRoot '..\assets'
[xml]$svg = Get-Content (Join-Path $dir 'icon.svg') -Raw
$box = [double]($svg.svg.viewBox -split ' ')[2]
$frames = foreach ($n in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $v = New-Object Windows.Media.DrawingVisual
    $c = $v.RenderOpen()
    $c.PushTransform((New-Object Windows.Media.ScaleTransform ($n / $box), ($n / $box)))
    foreach ($p in $svg.svg.path) {
        $brush = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($p.fill))
        $c.DrawGeometry($brush, $null, [Windows.Media.Geometry]::Parse('F1 ' + $p.d))
    }
    $c.Close()
    $b = New-Object Windows.Media.Imaging.RenderTargetBitmap $n, $n, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($v)
    $e = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
    $m = New-Object IO.MemoryStream
    $e.Save($m)
    [pscustomobject]@{ Size = $n; Data = $m.ToArray() }
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create((Join-Path $dir 'icon.ico')))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
$at = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $w.Write([byte]($f.Size % 256)); $w.Write([byte]($f.Size % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$f.Data.Length); $w.Write([uint32]$at); $at += $f.Data.Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f.Data) }
$w.Close()
