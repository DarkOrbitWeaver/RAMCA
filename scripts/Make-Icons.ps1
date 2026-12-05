param()
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assetDir = Join-Path $root 'src\Ramca.Desktop\Assets'
[void][IO.Directory]::CreateDirectory($assetDir)
$logo = [Drawing.Image]::FromFile((Join-Path $root 'logo.png'))
function Write-Icon([string]$Path, [bool]$WindowMark) {
    $frames = @()
    foreach ($size in @(16,20,24,32,40,48,64,128,256)) {
        $image = New-Object Drawing.Bitmap($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [Drawing.Graphics]::FromImage($image)
        $memory = New-Object IO.MemoryStream
        try {
            $g.Clear([Drawing.Color]::Transparent)
            $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            if ($WindowMark) {
                $factor = $size / 20.0
                $g.ScaleTransform($factor,$factor)
                $pen = New-Object Drawing.Pen([Drawing.ColorTranslator]::FromHtml('#8fb8ee'),1.6)
                try {
                    $pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
                    $g.DrawPolygon($pen,[Drawing.PointF[]]@(
                        (New-Object Drawing.PointF(10,2)),(New-Object Drawing.PointF(18,10)),
                        (New-Object Drawing.PointF(10,18)),(New-Object Drawing.PointF(2,10))))
                    $g.DrawPolygon($pen,[Drawing.PointF[]]@(
                        (New-Object Drawing.PointF(10,6)),(New-Object Drawing.PointF(14,10)),
                        (New-Object Drawing.PointF(10,14)),(New-Object Drawing.PointF(6,10))))
                } finally { $pen.Dispose() }
            } else {
                $ratio = [Math]::Min($size / [double]$logo.Width,$size / [double]$logo.Height)
                $width = [int][Math]::Round($logo.Width*$ratio)
                $height = [int][Math]::Round($logo.Height*$ratio)
                $g.DrawImage($logo,[Drawing.Rectangle]::new([int](($size-$width)/2),[int](($size-$height)/2),$width,$height))
            }
            $image.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
            $frames += [PSCustomObject]@{ Size=$size; Bytes=$memory.ToArray() }
        } finally { $memory.Dispose(); $g.Dispose(); $image.Dispose() }
    }
    $stream = [IO.File]::Open($Path,[IO.FileMode]::Create,[IO.FileAccess]::Write)
    $writer = New-Object IO.BinaryWriter($stream)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$frames.Count)
        $offset = 6 + 16*$frames.Count
        foreach ($frame in $frames) {
            $dimension = if ($frame.Size -eq 256) { 0 } else { $frame.Size }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$frame.Bytes.Length); $writer.Write([uint32]$offset)
            $offset += $frame.Bytes.Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
    } finally { $writer.Dispose(); $stream.Dispose() }
}
try {
    Write-Icon (Join-Path $assetDir 'RAMCA-app.ico') $false
    Write-Icon (Join-Path $assetDir 'RAMCA-window.ico') $true
    Get-ChildItem $assetDir -Filter '*.ico' | Select-Object Name,Length
} finally { $logo.Dispose() }
