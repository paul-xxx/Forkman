#requires -Version 5.1
# gen-icon.ps1 - draws the application icon (cassette glyph, accent RGB 222,145,44) and
# writes it for both platforms:
#   Windows: src\Walkman.Player.Win\assets\app\walkman.ico (+ 256 png previews)
#   Android: src\Walkman.Player.Android\Resources\drawable-*\ic_launcher.png
# ASCII only: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.
[CmdletBinding()]
param([string]$Root = '')

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrEmpty($Root)) { $Root = Split-Path -Parent $PSScriptRoot }
Add-Type -AssemblyName System.Drawing

$LogoPath = Join-Path $Root 'assets\ui\no_track.png'
$Accent = [System.Drawing.Color]::FromArgb(255, 222, 145, 44)   # RGB 222,145,44
$Ink    = [System.Drawing.Color]::FromArgb(255, 22, 22, 22)

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    # тёмная плашка со скруглением
    $r = [single](56 * $size / 256.0)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($size - $d, 0, $d, $d, 270, 90)
    $path.AddArc($size - $d, $size - $d, $d, $d, 0, 90)
    $path.AddArc(0, $size - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $plate = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 10, 10, 10))
    $g.FillPath($plate, $path)
    $plate.Dispose()
    $path.Dispose()

    # знак WALKMAN: берём белую заглушку обложки и перекрашиваем в акцент
    $logo = [System.Drawing.Image]::FromFile($LogoPath)
    $pad = [int](28 * $size / 256.0)
    $side = $size - 2 * $pad
    $tint = New-Object System.Drawing.Bitmap $side, $side
    $tg = [System.Drawing.Graphics]::FromImage($tint)
    $tg.DrawImage($logo, 0, 0, $side, $side)
    $tg.Dispose()
    $logo.Dispose()

    # знак лежит серым на сером (фон 38, штрих до 77) — фон делаем прозрачным, штрих золотым
    for ($y = 0; $y -lt $side; $y++) {
        for ($x = 0; $x -lt $side; $x++) {
            $c = $tint.GetPixel($x, $y)
            $k = ($c.R - 38.0) / 39.0
            if ($k -lt 0) { $k = 0 }
            if ($k -gt 1) { $k = 1 }
            if ($k -lt 0.08) { $tint.SetPixel($x, $y, [System.Drawing.Color]::FromArgb(0, 222, 145, 44)); continue }
            $alpha = [int](255 * [Math]::Pow($k, 0.75))
            $tint.SetPixel($x, $y, [System.Drawing.Color]::FromArgb($alpha, 222, 145, 44))
        }
    }
    $g.DrawImage($tint, $pad, $pad, $side, $side)
    $tint.Dispose()

    $g.Dispose()
    return $bmp
}
# --- Windows .ico (PNG-compressed entries: 16..256) --------------------------
$win = Join-Path $Root 'src\Walkman.Player.Win\assets\app'
if (-not (Test-Path $win)) { New-Item -ItemType Directory -Path $win -Force | Out-Null }
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , @{ Size = $s; Bytes = $ms.ToArray() }
    $ms.Dispose()
    $bmp.Dispose()
}

$ico = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $ico
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $dim = if ($p.Size -ge 256) { 0 } else { $p.Size }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$p.Bytes.Length); $bw.Write([uint32]$offset)
    $offset += $p.Bytes.Length
}
foreach ($p in $pngs) { $bw.Write($p.Bytes) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $win 'walkman.ico'), $ico.ToArray())
$bw.Dispose(); $ico.Dispose()
Write-Host ("windows: walkman.ico ({0} bytes)" -f (Get-Item (Join-Path $win 'walkman.ico')).Length)

# previews used by the Discord presence / taskbar
foreach ($name in @(@{ File = 'walkman-256.png'; Size = 256 }, @{ File = 'walkman.png'; Size = 512 })) {
    $bmp = New-IconBitmap $name.Size
    $bmp.Save((Join-Path $win $name.File), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("windows: " + $name.File)
}

# --- Android mipmaps ---------------------------------------------------------
$res = Join-Path $Root 'src\Walkman.Player.Android\Resources'
$map = @(
    @{ Dir = 'drawable-mdpi';    Size = 48 },
    @{ Dir = 'drawable-hdpi';    Size = 72 },
    @{ Dir = 'drawable-xhdpi';   Size = 96 },
    @{ Dir = 'drawable-xxhdpi';  Size = 144 },
    @{ Dir = 'drawable-xxxhdpi'; Size = 192 },
    @{ Dir = 'mipmap-mdpi';      Size = 48 },
    @{ Dir = 'mipmap-hdpi';      Size = 72 },
    @{ Dir = 'mipmap-xhdpi';     Size = 96 },
    @{ Dir = 'mipmap-xxhdpi';    Size = 144 },
    @{ Dir = 'mipmap-xxxhdpi';   Size = 192 }
)
foreach ($m in $map) {
    $dir = Join-Path $res $m.Dir
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bmp = New-IconBitmap $m.Size
    $bmp.Save((Join-Path $dir 'ic_launcher.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}
Write-Host ("android: ic_launcher.png in {0} folders" -f $map.Count)

# контрол-лист, чтобы глазами проверить результат
$sheet = New-Object System.Drawing.Bitmap 640, 200
$sg = [System.Drawing.Graphics]::FromImage($sheet)
$sg.Clear([System.Drawing.Color]::FromArgb(255, 40, 40, 40))
$x = 10
foreach ($s in 32, 48, 72, 96, 144, 192, 256) {
    $bmp = New-IconBitmap $s
    $sg.DrawImage($bmp, $x, (200 - $s) / 2)
    $bmp.Dispose()
    $x += $s + 12
}
$sg.Dispose()
$sheet.Save((Join-Path $Root 'assets\_icon-sheet.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sheet.Dispose()
Write-Host 'assets\_icon-sheet.png'
