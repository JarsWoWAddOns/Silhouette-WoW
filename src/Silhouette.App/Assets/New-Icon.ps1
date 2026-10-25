<#
.SYNOPSIS
    Draws the Silhouette icon (stroked S + slate shadow S) and packs silhouette.ico.

.DESCRIPTION
    Same look as the ThumbRat icons - rounded navy tile, flat orange + slate strokes,
    96 unit design grid. Every size is drawn straight from the vector so small ones
    stay crisp. Only needs re-running if the art changes.
#>

[CmdletBinding()]
param(
    [int[]]$Sizes = @(16, 20, 24, 32, 48, 64, 128, 256)
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root   = $PSScriptRoot
$pngDir = Join-Path $root 'png'
$icoOut = Join-Path $root 'silhouette.ico'
New-Item -ItemType Directory -Force $pngDir | Out-Null

$tile   = [System.Drawing.ColorTranslator]::FromHtml('#1B2430')
$orange = [System.Drawing.ColorTranslator]::FromHtml('#F26A1B')
$slate  = [System.Drawing.ColorTranslator]::FromHtml('#4A5A6C')

# S = two arcs that meet in the middle, in the 96 grid
function New-SPath {
    param(
        [Parameter(Mandatory)][float]$Dx,
        [Parameter(Mandatory)][float]$Dy
    )
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 15
    # top bowl, starts upper right and runs over the top and down the left to the middle
    $p.AddArc(48 - $r + $Dx, 33 - $r + $Dy, $r * 2, $r * 2, 330, -240)
    # bottom bowl, from the middle round the right and back to lower left
    $p.AddArc(48 - $r + $Dx, 63 - $r + $Dy, $r * 2, $r * 2, 270, 240)
    $p
}

function New-IconBitmap {
    param([Parameter(Mandatory)][int]$Size)

    $bmp = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode   = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)
        $s = $Size / 96.0
        $g.ScaleTransform($s, $s)

        # rounded tile, rx 21 like thumbrat
        $rx = 21
        $tilePath = New-Object System.Drawing.Drawing2D.GraphicsPath
        $tilePath.AddArc(0, 0, $rx * 2, $rx * 2, 180, 90)
        $tilePath.AddArc(96 - $rx * 2, 0, $rx * 2, $rx * 2, 270, 90)
        $tilePath.AddArc(96 - $rx * 2, 96 - $rx * 2, $rx * 2, $rx * 2, 0, 90)
        $tilePath.AddArc(0, 96 - $rx * 2, $rx * 2, $rx * 2, 90, 90)
        $tilePath.CloseFigure()
        $tb = New-Object System.Drawing.SolidBrush $tile
        $g.FillPath($tb, $tilePath)
        $tb.Dispose(); $tilePath.Dispose()

        # strokes get a bit fatter at tiny sizes so they dont vanish
        $width = [math]::Max(10, 1.6 / $s)

        # shadow S, skipped when its too small to read as a shadow
        if ($Size -ge 32) {
            $shadow = New-SPath -Dx 5 -Dy 5
            $pen = New-Object System.Drawing.Pen $slate, $width
            $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
            $g.DrawPath($pen, $shadow)
            $pen.Dispose(); $shadow.Dispose()
        }

        $main = New-SPath -Dx 0 -Dy 0
        $pen = New-Object System.Drawing.Pen $orange, $width
        $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
        $g.DrawPath($pen, $main)
        $pen.Dispose(); $main.Dispose()
    }
    finally { $g.Dispose() }
    $bmp
}

# 32bpp bottom-up BGRA + empty AND mask, same as thumbrat's packer
function Get-DibBytes {
    param([Parameter(Mandatory)][System.Drawing.Bitmap]$Bitmap)
    $w = $Bitmap.Width; $h = $Bitmap.Height
    $stride = $w * 4
    $maskStride = [int][math]::Floor(($w + 31) / 32) * 4
    $buf = New-Object byte[] (40 + $stride * $h + $maskStride * $h)
    [BitConverter]::GetBytes([int]40).CopyTo($buf, 0)
    [BitConverter]::GetBytes([int]$w).CopyTo($buf, 4)
    [BitConverter]::GetBytes([int]($h * 2)).CopyTo($buf, 8)
    [BitConverter]::GetBytes([uint16]1).CopyTo($buf, 12)
    [BitConverter]::GetBytes([uint16]32).CopyTo($buf, 14)
    $rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
    $bits = $Bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        for ($y = 0; $y -lt $h; $y++) {
            $row = [IntPtr]::Add($bits.Scan0, ($h - 1 - $y) * $bits.Stride)
            [Runtime.InteropServices.Marshal]::Copy($row, $buf, 40 + $y * $stride, $stride)
        }
    }
    finally { $Bitmap.UnlockBits($bits) }
    ,$buf
}

$frames = @()
$blobs = @()
try {
    foreach ($size in $Sizes) {
        $bmp = New-IconBitmap -Size $size
        $frames += $bmp
        $bmp.Save((Join-Path $pngDir "icon-$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        if ($size -ge 256) {
            $ms = New-Object IO.MemoryStream
            try { $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $blobs += , $ms.ToArray() }
            finally { $ms.Dispose() }
        }
        else { $blobs += , (Get-DibBytes -Bitmap $bmp) }
    }

    # big one for readmes etc
    $big = New-IconBitmap -Size 512
    $big.Save((Join-Path $pngDir 'icon-512.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $big.Dispose()

    $fs = [IO.File]::Create($icoOut)
    $w = New-Object IO.BinaryWriter $fs
    try {
        $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
        $offset = 6 + $frames.Count * 16
        for ($i = 0; $i -lt $frames.Count; $i++) {
            $w.Write([byte]$(if ($frames[$i].Width -ge 256) { 0 } else { $frames[$i].Width }))
            $w.Write([byte]$(if ($frames[$i].Height -ge 256) { 0 } else { $frames[$i].Height }))
            $w.Write([byte]0); $w.Write([byte]0)
            $w.Write([uint16]1); $w.Write([uint16]32)
            $w.Write([int]$blobs[$i].Length); $w.Write([int]$offset)
            $offset += $blobs[$i].Length
        }
        foreach ($b in $blobs) { $w.Write($b, 0, $b.Length) }
    }
    finally { $w.Dispose(); $fs.Dispose() }
}
finally {
    foreach ($f in $frames) { if ($f) { $f.Dispose() } }
}

Write-Host "OK - $icoOut ($([math]::Round((Get-Item $icoOut).Length / 1KB, 1)) KB)" -ForegroundColor Green
