# Малює іконку програми (поворотна камера з антенами) і пакує її в src\app.ico з кількома розмірами.
param([string]$Out = (Join-Path $PSScriptRoot "..\src\app.ico"))
Add-Type -AssemblyName System.Drawing

function New-CameraBitmap([int]$S) {
    $bmp = New-Object Drawing.Bitmap $S, $S, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([Drawing.Color]::Transparent)
    $k = $S / 100.0
    function Get-IconRect($x, $y, $w, $h) { New-Object Drawing.RectangleF ([float]($x * $k)), ([float]($y * $k)), ([float]($w * $k)), ([float]($h * $k)) }
    function New-RoundPath($r, [float]$rad) {
        $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = $rad * 2
        $p.AddArc($r.X, $r.Y, $d, $d, 180, 90); $p.AddArc($r.Right - $d, $r.Y, $d, $d, 270, 90)
        $p.AddArc($r.Right - $d, $r.Bottom - $d, $d, $d, 0, 90); $p.AddArc($r.X, $r.Bottom - $d, $d, $d, 90, 90); $p.CloseFigure(); $p
    }
    $outline = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 30, 36, 48)), ([float][Math]::Max(1, 2.2 * $k))
    $body = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 201, 219, 245))
    $dark = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 58, 64, 80))
    $navy = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 24, 32, 56))
    $band = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 30, 36, 48))
    $ring = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 92, 124, 230))
    $ir = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 96, 102, 118))

    # Антени.
    foreach ($ax in 2, 88) { $a = New-RoundPath (Get-IconRect $ax 2 10 58) (3 * $k); $g.FillPath($body, $a); $g.DrawPath($outline, $a) }
    # Корпус: верхня «шапка» і купол.
    $top = New-RoundPath (Get-IconRect 13 12 74 34) (14 * $k); $g.FillPath($body, $top); $g.DrawPath($outline, $top)
    $dome = New-Object Drawing.Drawing2D.GraphicsPath
    $dome.AddArc((Get-IconRect 13 20 74 80), 180, -180); $dome.AddLine([float](87 * $k), [float](40 * $k), [float](13 * $k), [float](40 * $k)); $dome.CloseFigure()
    $g.FillPath($body, $dome); $g.DrawPath($outline, $dome)
    # Темна смуга.
    $g.FillRectangle($band, (Get-IconRect 8 37 84 6))
    # Блок об'єктива.
    $lens = New-RoundPath (Get-IconRect 25 50 50 48) (22 * $k); $g.FillPath($dark, $lens); $g.DrawPath($outline, $lens)
    $g.FillEllipse($navy, (Get-IconRect 30 62 40 36))
    $g.FillEllipse($ring, (Get-IconRect 40 69 20 20))
    $g.FillEllipse($navy, (Get-IconRect 45 74 10 10))
    $g.FillEllipse([Drawing.Brushes]::White, (Get-IconRect 48.5 76.5 4 4))
    if ($S -ge 32) { foreach ($p in @(@(34, 77), @(64, 77), @(37, 87), @(61, 87), @(44, 92), @(54, 92))) { $g.FillEllipse($ir, (Get-IconRect $p[0] $p[1] 4 4)) } }
    $g.Dispose(); return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $b = New-CameraBitmap $s; $ms = New-Object IO.MemoryStream; $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); , $ms.ToArray() }
$fs = [IO.File]::Create($Out); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
$preview = New-CameraBitmap 256; $preview.Save((Join-Path (Split-Path $Out) "app-preview.png"), [Drawing.Imaging.ImageFormat]::Png); $preview.Dispose()
"OK: $Out"
