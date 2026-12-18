# Regenerates assets\AppRelo.ico (a "C" drive moving out to another drive).
# Usage: pwsh -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'assets'
New-Item -ItemType Directory -Force $outDir | Out-Null

function New-RoundedRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Everything is drawn on a 256 x 256 design grid and scaled, so every size keeps the same bold shapes.
function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($size / 256.0, $size / 256.0)

    # background tile
    $bgPath = New-RoundedRect 4 4 248 248 48
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush((New-Object System.Drawing.PointF(0, 0)), (New-Object System.Drawing.PointF(256, 256)),
        [System.Drawing.Color]::FromArgb(255, 38, 132, 235), [System.Drawing.Color]::FromArgb(255, 12, 58, 150))
    $g.FillPath($bg, $bgPath)

    # white "C" ring (source drive), opening towards the right
    $cPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 30)
    $cPen.StartCap = 'Flat'; $cPen.EndCap = 'Flat'
    $g.DrawArc($cPen, 34, 30, 108, 108, 45, 270)

    # orange arrow leaving the "C" towards the destination drive
    $orange = [System.Drawing.Color]::FromArgb(255, 255, 160, 20)
    $aPen = New-Object System.Drawing.Pen($orange, 26)
    $aPen.StartCap = 'Round'
    $g.DrawLine($aPen, 130, 84, 184, 126)
    $head = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(222, 150)),
        (New-Object System.Drawing.PointF(160, 148)),
        (New-Object System.Drawing.PointF(204, 96)))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush($orange)), $head)

    # destination drive (bottom right): white body, green capacity bar, LED
    $drivePath = New-RoundedRect 100 172 148 68 18
    $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)), $drivePath)
    $barPath = New-RoundedRect 116 196 84 20 10
    $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 40, 175, 90))), $barPath)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 40, 175, 90))), 214, 197, 18, 18)

    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    if ($s -eq 256) { $bmp.Save((Join-Path $outDir 'AppRelo-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

# ICO container with PNG-compressed images
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($out)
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
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $outDir 'AppRelo.ico'), $out.ToArray())
Write-Host "Wrote $(Join-Path $outDir 'AppRelo.ico')"
