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
$colorA = [System.Drawing.Color]::FromArgb(0x2F, 0x7D, 0xD1)
$colorB = [System.Drawing.Color]::FromArgb(0x1B, 0x5F, 0xAE)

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

# The glyph is a small deck of three cards (the repositories at a glance), each a rectangle
# x1, y1, x2, y2, radius, back to front. Small sizes use whole pixels so nothing is blurry.
function Get-Layout([int]$s) {
    switch ($s) {
        16  { return @{ Radius = 3.5; Lines = 0; LineH = 0; Cards = @(@(4,3,12,7,1), @(3,5,13,9,1), @(2,7,14,13,1)) } }
        24  { return @{ Radius = 5;   Lines = 0; LineH = 0; Cards = @(@(7,4,17,8,1.5), @(5,7,19,11,1.5), @(3,10,21,20,2)) } }
        32  { return @{ Radius = 7;   Lines = 2; LineH = 2; Cards = @(@(9,5,23,10,2), @(6,9,26,14,2), @(4,13,28,27,3)) } }
        48  { return @{ Radius = 10;  Lines = 2; LineH = 3; Cards = @(@(13,8,35,16,3), @(9,14,39,22,3), @(6,20,42,40,4)) } }
        64  { return @{ Radius = 14;  Lines = 2; LineH = 4; Cards = @(@(16,11,48,21,5), @(12,21,52,31,5), @(8,31,56,53,7)) } }
        default { return @{ Radius = 58; Lines = 2; LineH = 14; Cards = @(@(64,44,192,100,14), @(48,84,208,140,16), @(32,124,224,212,20)) } }
    }
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $L = Get-Layout $s
    $k = if ($s -gt 64) { $s / 256.0 } else { 1.0 }

    $bgPath = New-RoundedPath 0 0 $s $s ($L.Radius * $k)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $colorA, $colorB, 55.0
    $g.FillPath($brush, $bgPath)

    $fills = @(
        (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0x8F, 0xBB, 0xEA))),
        (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0xCF, 0xE3, 0xF8))),
        [System.Drawing.Brushes]::White)
    for ($i = 0; $i -lt 3; $i++) {
        $c = $L.Cards[$i]
        $p = New-RoundedPath ($c[0] * $k) ($c[1] * $k) (($c[2] - $c[0]) * $k) (($c[3] - $c[1]) * $k) ($c[4] * $k)
        $g.FillPath($fills[$i], $p)
        $p.Dispose()
    }

    if ($L.Lines -gt 0) {
        # Two short lines on the front card.
        $c = $L.Cards[2]
        $lineBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0x2A, 0x74, 0xC4))
        $x1 = $c[0] + ($c[2] - $c[0]) * 0.22
        $h = $L.LineH
        $cardH = $c[3] - $c[1]
        $y1 = $c[1] + $cardH * 0.30
        $y2 = $y1 + $h * 2
        if ($s -le 64) { $x1 = [Math]::Round($x1); $y1 = [Math]::Round($y1); $y2 = [Math]::Round($y2) }
        $w1 = ($c[2] - $c[0]) * 0.56
        $w2 = ($c[2] - $c[0]) * 0.36
        if ($s -le 64) { $w1 = [Math]::Round($w1); $w2 = [Math]::Round($w2) }
        foreach ($ln in @(@($y1, $w1), @($y2, $w2))) {
            $lp = New-RoundedPath ($x1 * $k) ($ln[0] * $k) ($ln[1] * $k) ($h * $k) ($h * $k / 2)
            $g.FillPath($lineBrush, $lp)
            $lp.Dispose()
        }
        $lineBrush.Dispose()
    }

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
