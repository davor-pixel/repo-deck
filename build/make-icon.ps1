<#
.SYNOPSIS
  Regenerates src/RepoDeck/Assets/RepoDeck.ico (sizes 16, 24, 32, 48, 64, 256) with System.Drawing.
.PARAMETER PreviewDir
  Optional folder for icon-preview-256.png and icon-preview-sizes.png (not committed).
.EXAMPLE
  pwsh build/make-icon.ps1
#>
param(
    [string]$OutFile = (Join-Path $PSScriptRoot '..\src\RepoDeck\Assets\RepoDeck.ico'),
    [string]$PreviewDir
)

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$sizes = 16, 24, 32, 48, 64, 256
$colorA = [System.Drawing.Color]::FromArgb(0x47, 0x3E, 0xA8)
$colorB = [System.Drawing.Color]::FromArgb(0x2F, 0x28, 0x7A)

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

# The glyph is the letter R drawn as a Git branch: a stem, a bowl that comes back to it and a leg
# that branches off, with a commit dot at each end. It is drawn on a 64-unit grid and scaled; the
# corner radius, line width and dot size are picked for each size so small ones stay clear.
function Get-Layout([int]$s) {
    switch ($s) {
        16  { return @{ Radius = 3.5; Pen = 2.0;  Dot = 7.6 } }
        24  { return @{ Radius = 5;   Pen = 2.4;  Dot = 7.0 } }
        32  { return @{ Radius = 7;   Pen = 2.8;  Dot = 6.6 } }
        48  { return @{ Radius = 10;  Pen = 3.9;  Dot = 6.2 } }
        64  { return @{ Radius = 14;  Pen = 5.0;  Dot = 6.0 } }
        default { return @{ Radius = 58; Pen = 20; Dot = 6.0 } }
    }
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $L = Get-Layout $s
    $k = $s / 64.0

    $bgPath = New-RoundedPath 0 0 $s $s $L.Radius
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $colorA, $colorB, 55.0
    $g.FillPath($brush, $bgPath)

    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(0xCE, 0xCB, 0xF6)), ([single]$L.Pen)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'

    # Stem, bowl and leg of the R.
    $g.DrawLine($pen, [single](22 * $k), [single](15 * $k), [single](22 * $k), [single](49 * $k))
    $bowl = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bowl.AddLine([single](22 * $k), [single](15 * $k), [single](33 * $k), [single](15 * $k))
    $bowl.AddArc([single](24 * $k), [single](15 * $k), [single](18 * $k), [single](18 * $k), 270, 180)
    $bowl.AddLine([single](33 * $k), [single](33 * $k), [single](22 * $k), [single](33 * $k))
    $g.DrawPath($pen, $bowl)
    $g.DrawLine($pen, [single](33 * $k), [single](33 * $k), [single](44 * $k), [single](49 * $k))

    # A commit dot at each end: where the branch starts, and its two tips.
    $r = $L.Dot * $k
    $dots = @(
        @(22, 15, [System.Drawing.Color]::White),
        @(22, 49, [System.Drawing.Color]::FromArgb(0xEF, 0x9F, 0x27)),
        @(44, 49, [System.Drawing.Color]::FromArgb(0x5D, 0xCA, 0xA5)))
    foreach ($d in $dots) {
        $b = New-Object System.Drawing.SolidBrush $d[2]
        $g.FillEllipse($b, [single]($d[0] * $k - $r), [single]($d[1] * $k - $r), [single]($r * 2), [single]($r * 2))
        $b.Dispose()
    }

    $bowl.Dispose(); $pen.Dispose()
    $g.Dispose(); $brush.Dispose(); $bgPath.Dispose()
    return $bmp
}
# Write the .ico by hand: each size is stored as its own PNG image.
$pngs = @()
$bitmaps = @{}
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $bitmaps[$s] = $bmp
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $ms.Dispose()
}

$outDir = Split-Path -Parent ([System.IO.Path]::GetFullPath($OutFile))
New-Item -ItemType Directory -Force $outDir | Out-Null
$fs = [System.IO.File]::Create([System.IO.Path]::GetFullPath($OutFile))
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Dispose(); $fs.Dispose()
Write-Host "Wrote $OutFile"

if ($PreviewDir) {
    New-Item -ItemType Directory -Force $PreviewDir | Out-Null
    $bitmaps[256].Save((Join-Path $PreviewDir 'icon-preview-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)

    # Sizes side by side on light and dark: actual size on top, magnified (nearest neighbour) below.
    $pad = 20
    $colW = 150
    $sheetW = $pad + $sizes.Count * $colW
    $half = 360
    $sheet = New-Object System.Drawing.Bitmap $sheetW, ($half * 2), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.SmoothingMode = 'AntiAlias'
    $backs = @([System.Drawing.Color]::FromArgb(243, 243, 243), [System.Drawing.Color]::FromArgb(32, 32, 32))
    for ($b = 0; $b -lt 2; $b++) {
        $g.FillRectangle((New-Object System.Drawing.SolidBrush $backs[$b]), 0, $b * $half, $sheetW, $half)
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $s = $sizes[$i]
            $x = $pad + $i * $colW
            $g.InterpolationMode = 'NearestNeighbor'
            $g.PixelOffsetMode = 'Half'
            $g.InterpolationMode = if ($s -gt 64) { 'HighQualityBicubic' } else { 'NearestNeighbor' }
            $show = [Math]::Min($s, 128)
            $g.DrawImage($bitmaps[$s], $x, $b * $half + 20, $show, $show)
            $mag = [Math]::Min(128, $s * [Math]::Max(1, [Math]::Floor(128 / $s)))
            $g.DrawImage($bitmaps[$s], $x, $b * $half + 190, $mag, $mag)
        }
    }
    $g.Dispose()
    $sheet.Save((Join-Path $PreviewDir 'icon-preview-sizes.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
}
foreach ($b in $bitmaps.Values) { $b.Dispose() }
