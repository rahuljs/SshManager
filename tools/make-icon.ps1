# Draws the SSH Manager icon (amber rounded square, white ">_" prompt, key notch) and writes a
# multi-size .ico with PNG frames. Run from anywhere:  pwsh tools/make-icon.ps1
param([string]$Out = (Join-Path $PSScriptRoot '..\src\SshManager.App\Assets\app.ico'))

Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 48, 64, 128, 256

function New-Frame([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square with a top-to-bottom amber gradient.
    $pad = [Math]::Max(0.5, $s * 0.04); $r = $s * 0.22
    $rect = New-Object System.Drawing.RectangleF $pad, $pad, ($s - 2 * $pad), ($s - 2 * $pad)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $top = [System.Drawing.Color]::FromArgb(255, 0xF7, 0xC3, 0x2E)
    $bottom = [System.Drawing.Color]::FromArgb(255, 0xD9, 0x8E, 0x04)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $top, $bottom, 90
    $g.FillPath($brush, $path)

    # ">" chevron and "_" cursor in white.
    $w = [Math]::Max(1.6, $s * 0.11)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $w
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($s * 0.24), ($s * 0.30)),
        (New-Object System.Drawing.PointF ($s * 0.46), ($s * 0.50)),
        (New-Object System.Drawing.PointF ($s * 0.24), ($s * 0.70))))
    $g.DrawLine($pen, ($s * 0.54), ($s * 0.70), ($s * 0.76), ($s * 0.70))

    # Small key notch (ring) top-right, only where it stays legible.
    if ($s -ge 32) {
        $kw = [Math]::Max(1.2, $s * 0.045)
        $kp = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(235, 255, 255, 255)), $kw
        $k = $s * 0.15
        $g.DrawEllipse($kp, ($s * 0.64), ($s * 0.20), $k, $k)
        $g.DrawLine($kp, ($s * 0.64 + $k / 2), ($s * 0.20 + $k), ($s * 0.64 + $k / 2), ($s * 0.46))
        $kp.Dispose()
    }
    $pen.Dispose(); $brush.Dispose(); $path.Dispose(); $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    , $ms.ToArray()
}

$frames = foreach ($s in $sizes) { , (New-Frame $s) }

# ICO container: header, one directory entry per frame, then the PNG data.
$fs = [System.IO.File]::Create((Resolve-Path -LiteralPath (Split-Path $Out)).Path + '\' + (Split-Path $Out -Leaf))
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $frames[$i].Length
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($f in $frames) { $bw.Write([byte[]]$f) }
$bw.Dispose()
Write-Host "Wrote $Out ($((Get-Item $Out).Length) bytes, sizes $($sizes -join ', '))"

# Also a 256 px PNG for the README.
$png = Join-Path (Split-Path $Out) 'app-256.png'
[System.IO.File]::WriteAllBytes($png, $frames[-1])
