# Generates src/JetKVM.Desktop/Assets/app.ico (PNG-compressed, multi-size).
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\src\JetKVM.Desktop\Assets\app.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $f = $s / 256.0
    # Background tile: deep blue gradient
    $bg = New-RoundedPath (8 * $f) (8 * $f) (240 * $f) (240 * $f) (56 * $f)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 30, 90, 220)), ([System.Drawing.Color]::FromArgb(255, 5, 25, 70)), 60
    $g.FillPath($brush, $bg)
    # Monitor
    $mon = New-RoundedPath (48 * $f) (62 * $f) (160 * $f) (104 * $f) (14 * $f)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 235, 242, 255))), $mon)
    $scr = New-RoundedPath (60 * $f) (74 * $f) (136 * $f) (80 * $f) (6 * $f)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 12, 40, 110))), $scr)
    # Stand
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 235, 242, 255))), [float](116 * $f), [float](166 * $f), [float](24 * $f), [float](22 * $f))
    $base = New-RoundedPath (84 * $f) (186 * $f) (88 * $f) (14 * $f) (7 * $f)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 235, 242, 255))), $base)
    # Lightning bolt ("jet") on the screen
    $bolt = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF (136 * $f), (80 * $f)),
        (New-Object System.Drawing.PointF (104 * $f), (120 * $f)),
        (New-Object System.Drawing.PointF (126 * $f), (120 * $f)),
        (New-Object System.Drawing.PointF (116 * $f), (148 * $f)),
        (New-Object System.Drawing.PointF (152 * $f), (106 * $f)),
        (New-Object System.Drawing.PointF (130 * $f), (106 * $f)))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 80, 200, 255))), $bolt)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $pngs += , $ms.ToArray()
}

$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
Write-Host "Wrote $out"
