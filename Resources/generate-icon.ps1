# Generates Resources\app.ico (+ app.png, package logos) — a Windows 11 style rounded-square tile in a warm clay
# gradient with two stacked account avatars (front white, back translucent) and, from 32px up, a small dark
# "swap" badge (⇄) at the bottom-right. Regenerate after tweaking the design:  powershell Resources\generate-icon.ps1
# Each size is drawn at 4x and scaled down (supersampling) so curves stay smooth; small sizes drop the badge
# so the avatars stay readable in the tray.
#   -Preview <png> : also writes a preview sheet (all sizes on dark and light backgrounds) for checking the design.
param([string]$Preview)

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$outPath = Join-Path $PSScriptRoot 'app.ico'
$sizes   = @(16, 20, 24, 32, 40, 48, 64, 128, 256)

function C([int]$a, [int]$r, [int]$g, [int]$b) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }
$clayTop    = C 255 0xE8 0x92 0x70
$clayBottom = C 255 0xBF 0x55 0x37
$white      = C 255 0xFF 0xFF 0xFF
$backFill   = C 150 0xFF 0xF1 0xEA
$badgeFill  = C 255 0x26 0x26 0x2B

function New-RoundRect([double]$x, [double]$y, [double]$w, [double]$h, [double]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Avatar = head circle + shoulders (a half-pill). (cx, top) are the head centre x and head top; u = head radius.
function New-Avatar([double]$cx, [double]$cy, [double]$u) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddEllipse($cx - $u, $cy - $u, 2 * $u, 2 * $u)
    $bw = $u * 3.3; $bh = $u * 1.75; $top = $cy + $u * 1.32
    $body = New-Object System.Drawing.Drawing2D.GraphicsPath
    $body.AddArc($cx - $bw / 2, $top, $bw, $bh * 2, 180, 180)
    $body.CloseFigure()
    $p.AddPath($body, $false)
    return $p
}

function Draw-Icon([System.Drawing.Graphics]$g, [double]$S, [bool]$badge) {
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality

    # Tile: rounded square + vertical clay gradient + subtle darker rim (the faint top sheen comes after the avatars).
    $inset = $S * 0.035; $size = $S - 2 * $inset; $radius = $S * 0.225
    $tile = New-RoundRect $inset $inset $size $size $radius
    $rect = New-Object System.Drawing.RectangleF([float]$inset, [float]$inset, [float]$size, [float]$size)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $clayTop, $clayBottom, [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
    $g.FillPath($grad, $tile)

    $rim = New-Object System.Drawing.Pen((C 60 0x7A 0x2E 0x18), [float]([Math]::Max(1.0, $S * 0.012)))
    $g.DrawPath($rim, $tile)

    # Avatars. Everything below is clipped to the tile so the shoulders end at its edge.
    $g.SetClip($tile)
    $back  = New-Avatar ($S * 0.375) ($S * 0.335) ($S * 0.105)
    $front = New-Avatar ($S * 0.565) ($S * 0.445) ($S * 0.125)
    $g.FillPath((New-Object System.Drawing.SolidBrush($backFill)), $back)
    # Cut-out around the front avatar in the tile's own gradient so the two read as separate layers.
    $cut = New-Object System.Drawing.Pen($grad, [float]($S * 0.07))
    $cut.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPath($cut, $front)
    $g.FillPath((New-Object System.Drawing.SolidBrush($white)), $front)

    # Faint top sheen, painted over the avatars so the cut-out (drawn with the plain gradient) matches the tile around it.
    $sheenRect = New-Object System.Drawing.RectangleF([float]$inset, [float]$inset, [float]$size, [float]($size * 0.55))
    $sheen = New-Object System.Drawing.Drawing2D.LinearGradientBrush($sheenRect, (C 34 255 255 255), (C 0 255 255 255), [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
    $g.FillRectangle($sheen, $sheenRect)

    if ($badge) {
        # Swap badge: dark disc with a tile-coloured ring, two opposing arrows (⇄).
        $bcx = $S * 0.765; $bcy = $S * 0.765; $br = $S * 0.175
        $ring = New-Object System.Drawing.Pen($grad, [float]($S * 0.05))
        $g.DrawEllipse($ring, [float]($bcx - $br), [float]($bcy - $br), [float](2 * $br), [float](2 * $br))
        $g.FillEllipse((New-Object System.Drawing.SolidBrush($badgeFill)), [float]($bcx - $br), [float]($bcy - $br), [float](2 * $br), [float](2 * $br))

        $t = [Math]::Max(1.2, $S * 0.03)
        $pen = New-Object System.Drawing.Pen($white, [float]$t)
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
        $len = $br * 1.05; $gap = $br * 0.34; $head = $br * 0.36
        $x0 = $bcx - $len / 2; $x1 = $bcx + $len / 2
        $y0 = $bcy - $gap; $y1 = $bcy + $gap
        # top arrow → right
        $g.DrawLine($pen, [float]$x0, [float]$y0, [float]$x1, [float]$y0)
        $g.DrawLines($pen, [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF([float]($x1 - $head), [float]($y0 - $head))),
            (New-Object System.Drawing.PointF([float]$x1, [float]$y0)),
            (New-Object System.Drawing.PointF([float]($x1 - $head), [float]($y0 + $head)))))
        # bottom arrow ← left
        $g.DrawLine($pen, [float]$x1, [float]$y1, [float]$x0, [float]$y1)
        $g.DrawLines($pen, [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF([float]($x0 + $head), [float]($y1 - $head))),
            (New-Object System.Drawing.PointF([float]$x0, [float]$y1)),
            (New-Object System.Drawing.PointF([float]($x0 + $head), [float]($y1 + $head)))))
    }
    $g.ResetClip()
}

function New-Frame([int]$S) {
    $scale = 4
    $big = New-Object System.Drawing.Bitmap(($S * $scale), ($S * $scale), [System.Drawing.Imaging.PixelFormat]::Format32bppPArgb)
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.Clear([System.Drawing.Color]::Transparent)
    Draw-Icon $g ($S * $scale) ($S -ge 32)
    $g.Dispose()

    $bmp = New-Object System.Drawing.Bitmap($S, $S, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $attrs = New-Object System.Drawing.Imaging.ImageAttributes
    $attrs.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY) # no dark fringe at the edges
    $g.DrawImage($big, (New-Object System.Drawing.Rectangle(0, 0, $S, $S)), 0, 0, $big.Width, $big.Height, [System.Drawing.GraphicsUnit]::Pixel, $attrs)
    $g.Dispose(); $big.Dispose()
    return $bmp
}

# Build an ICO whose frames are PNG-encoded (Windows Vista+ supports PNG in ICO).
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Frame $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $bmp.Dispose(); $ms.Dispose()
}

$fs = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)              # reserved
$bw.Write([UInt16]1)              # type = icon
$bw.Write([UInt16]$sizes.Count)   # count
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $bytes = $pngs[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([Byte]$dim); $bw.Write([Byte]$dim)   # width, height
    $bw.Write([Byte]0); $bw.Write([Byte]0)         # palette, reserved
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)    # planes, bpp
    $bw.Write([UInt32]$bytes.Length)
    $bw.Write([UInt32]$offset)
    $offset += $bytes.Length
}
foreach ($bytes in $pngs) { $bw.Write($bytes) }
$bw.Flush()
[System.IO.File]::WriteAllBytes($outPath, $fs.ToArray())
$bw.Dispose(); $fs.Dispose()
Write-Output "Wrote $outPath ($([Math]::Round((Get-Item $outPath).Length / 1KB, 1)) KB, $($sizes.Count) frames)"

# Large PNG for in-app use (Settings > About). WPF's Image picks the smallest ICO frame and upscales it,
# which looks blurry — a 256px PNG scaled down stays sharp at any DPI.
$bmp = New-Frame 256
$bmp.Save((Join-Path $PSScriptRoot 'app.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Output "Wrote $(Join-Path $PSScriptRoot 'app.png')"

# Package logos for the sparse package (Installer\Package) — same drawing, PNG.
$logoDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'Installer\Package\shell'
New-Item -ItemType Directory -Force $logoDir | Out-Null
foreach ($logo in @(@{ Name = 'Logo44.png'; Size = 44 }, @{ Name = 'Logo150.png'; Size = 150 }, @{ Name = 'StoreLogo.png'; Size = 50 })) {
    $bmp = New-Frame $logo.Size
    $bmp.Save((Join-Path $logoDir $logo.Name), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}
Write-Output "Wrote package logos to $logoDir"

if ($Preview) {
    # Preview sheet: every size at 1:1 on a dark and a light strip, plus the 256px frame.
    $sheet = New-Object System.Drawing.Bitmap(900, 420)
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.Clear((C 255 0x1E 0x1E 0x1F))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush((C 255 0xF3 0xF3 0xF3))), 0, 210, 600, 210)
    $x = 16
    foreach ($s in @(16, 20, 24, 32, 40, 48, 64, 128)) {
        $f = New-Frame $s
        $g.DrawImage($f, $x, 20); $g.DrawImage($f, $x, 230)
        $f.Dispose(); $x += $s + 14
    }
    $f = New-Frame 256
    $g.DrawImage($f, 620, 80)
    $f.Dispose(); $g.Dispose()
    $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
    Write-Output "Wrote preview $Preview"
}
