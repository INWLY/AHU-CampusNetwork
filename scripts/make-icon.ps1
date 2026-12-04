param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'app.ico')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-PngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)

        $pad = [float]($size * 0.06)
        $w = [float]($size - $pad * 2)
        $r = [float]($size * 0.24)
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $path.AddArc($pad, $pad, $r * 2, $r * 2, 180, 90)
        $path.AddArc($pad + $w - $r * 2, $pad, $r * 2, $r * 2, 270, 90)
        $path.AddArc($pad + $w - $r * 2, $pad + $w - $r * 2, $r * 2, $r * 2, 0, 90)
        $path.AddArc($pad, $pad + $w - $r * 2, $r * 2, $r * 2, 90, 90)
        $path.CloseFigure()

        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.PointF(0, 0)),
            (New-Object System.Drawing.PointF($size, $size)),
            [System.Drawing.Color]::FromArgb(255, 37, 99, 235),
            [System.Drawing.Color]::FromArgb(255, 14, 165, 233)
        )
        $g.FillPath($brush, $path)
        $brush.Dispose()
        $path.Dispose()

        $cx = $size * 0.5
        $cy = $size * 0.68
        $stroke = [Math]::Max(2.0, $size * 0.085)
        $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [float]$stroke)
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

        foreach ($ratio in @(0.40, 0.25)) {
            $rad = $size * $ratio
            $rect = New-Object System.Drawing.RectangleF([float]($cx - $rad), [float]($cy - $rad), [float]($rad * 2), [float]($rad * 2))
            $g.DrawArc($pen, $rect, 222, 96)
        }
        $pen.Dispose()

        $dotR = [float]($size * 0.075)
        $g.FillEllipse([System.Drawing.Brushes]::White, [float]($cx - $dotR), [float]($cy - $dotR), [float]($dotR * 2), [float]($dotR * 2))

        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $arr = $ms.ToArray()
        return ,$arr
    } finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

$sizes = @(16, 32, 48)
$pngs = New-Object System.Collections.Generic.List[byte[]]
foreach ($s in $sizes) {
    [byte[]]$b = New-PngBytes $s
    $pngs.Add($b)
}

$outDir = Split-Path -Parent $OutputPath
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

$fs = [System.IO.File]::Create($OutputPath)
$bw = New-Object System.IO.BinaryWriter($fs)
try {
    $bw.Write([UInt16]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]$sizes.Count)

    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]
        $data = $pngs[$i]
        $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([UInt16]1)
        $bw.Write([UInt16]32)
        $bw.Write([UInt32]$data.Length)
        $bw.Write([UInt32]$offset)
        $offset += $data.Length
    }
    foreach ($data in $pngs) { $bw.Write($data) }
} finally {
    $bw.Dispose()
    $fs.Dispose()
}
Write-Output "Generated icon: $OutputPath ($((Get-Item $OutputPath).Length) bytes)"
