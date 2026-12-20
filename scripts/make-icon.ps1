# Draws DiskDeck's icon (an orange-to-pink rounded square holding white treemap tiles) as icon-256.png
# + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\DiskDeck\Assets'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function Add-Round($p, [float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
  $p.AddArc($x, $y, $r * 2, $r * 2, 180, 90)
  $p.AddArc($x + $w - $r * 2, $y, $r * 2, $r * 2, 270, 90)
  $p.AddArc($x + $w - $r * 2, $y + $h - $r * 2, $r * 2, $r * 2, 0, 90)
  $p.AddArc($x, $y + $h - $r * 2, $r * 2, $r * 2, 90, 90)
  $p.CloseFigure()
}

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  Add-Round $p (10 * $f) (10 * $f) (236 * $f) (236 * $f) (48 * $f)
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF ([float](256 * $f)), ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0xF5, 0x8A, 0x3B)), ([System.Drawing.Color]::FromArgb(255, 0xD9, 0x3A, 0x7A))
  $g.FillPath($grad, $p)
  # a treemap: one big block, a tall one and a stack of small ones, each a see-through white tile
  $tiles = @(@(40, 40, 104, 176, 235), @(152, 40, 64, 96, 170), @(152, 144, 64, 34, 130), @(152, 184, 30, 32, 110), @(188, 184, 28, 32, 90))
  foreach ($t in $tiles) {
    $tp = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-Round $tp ($t[0] * $f) ($t[1] * $f) ($t[2] * $f) ($t[3] * $f) ([Math]::Max(1.5, 10 * $f))
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($t[4], 255, 255, 255))), $tp)
  }
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
