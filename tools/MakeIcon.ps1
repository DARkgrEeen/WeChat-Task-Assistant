#Requires -Version 5.1
# Regenerate the application icon from its 35-unit WPF vector drawing.
# Windows PowerShell: powershell.exe -NoProfile -STA -File .\tools\MakeIcon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase, PresentationCore, System.Drawing

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$visual = [Windows.Media.DrawingVisual]::new()
$drawing = $visual.RenderOpen()
try {
    $blue = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(36, 93, 245))
    $drawing.DrawRoundedRectangle($blue, $null, [Windows.Rect]::new(0, 0, 35, 35), 8, 8)
    foreach ($stroke in @(
        @{ Path = 'M 9,22 L9,11 Q9,8 12,8 H21'; Width = 2.4 }
        @{ Path = 'M 12,19 L17,24 L27,12'; Width = 3.2 }
    )) {
        $pen = [Windows.Media.Pen]::new([Windows.Media.Brushes]::White, $stroke.Width)
        $pen.StartLineCap = $pen.EndLineCap = [Windows.Media.PenLineCap]::Round
        $pen.LineJoin = [Windows.Media.PenLineJoin]::Round
        $drawing.DrawGeometry($null, $pen, [Windows.Media.Geometry]::Parse($stroke.Path))
    }
} finally { $drawing.Close() }

# Supersample the vector drawing independently for each display size.
$frames = @{}
foreach ($size in $sizes) {
    $edge = 8 * $size
    $scale = $edge / 35.0
    $visual.Transform = [Windows.Media.ScaleTransform]::new($scale, $scale)
    $target = [Windows.Media.Imaging.RenderTargetBitmap]::new($edge, $edge, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($visual)
    $scaled = [Windows.Media.Imaging.TransformedBitmap]::new($target, [Windows.Media.ScaleTransform]::new(0.125, 0.125))
    $image = [Windows.Media.Imaging.FormatConvertedBitmap]::new($scaled, [Windows.Media.PixelFormats]::Bgra32, $null, 0)
    $stream = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($stream)
    try {
        if ($size -eq 256) {
            $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
            $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
            $png.Save($stream)
        } else {
            # Native 32-bit ICO DIB, bottom-up BGRA followed by the aligned AND mask.
            $stride = 4 * $size
            $maskStride = [int](4 * [Math]::Ceiling($size / 32.0))
            $pixels = [byte[]]::new($stride * $size)
            $mask = [byte[]]::new($maskStride * $size)
            $image.CopyPixels($pixels, $stride, 0)
            $writer.Write([int]40)
            $writer.Write([int]$size)
            $writer.Write([int](2 * $size))
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([int]0)
            $writer.Write([int]$pixels.Length)
            $writer.Write([byte[]]::new(16))
            for ($row = 0; $row -lt $size; $row++) {
                $pos = ($size - 1 - $row) * $stride
                $writer.Write($pixels, $pos, $stride)
                for ($x = 0; $x -lt $size; $x++) {
                    if ($pixels[$pos + 4 * $x + 3] -eq 0) {
                        $i = $row * $maskStride + ($x -shr 3)
                        $mask[$i] = $mask[$i] -bor (128 -shr ($x % 8))
                    }
                }
            }
            $writer.Write($mask)
        }
        $writer.Flush()
        $frames[$size] = $stream.ToArray()
    } finally { $writer.Dispose(); $stream.Dispose() }
}

$file = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Length)
    $offset = 6 + 16 * $sizes.Length
    foreach ($size in $sizes) {
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frames[$size].Length)
        $writer.Write([int]$offset)
        $offset += $frames[$size].Length
    }
    foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
    $writer.Flush()
    $bytes = $file.ToArray()
} finally { $writer.Dispose(); $file.Dispose() }

# Verify every embedded frame, including the 256px PNG that Windows Explorer
# uses. Older System.Drawing readers interpret its zero size byte literally.
$inputStream = [IO.MemoryStream]::new($bytes, $false)
try {
    $decoder = [Windows.Media.Imaging.IconBitmapDecoder]::new($inputStream,
        [Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
        [Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
    $decodedSizes = @($decoder.Frames | ForEach-Object { $_.PixelWidth } | Sort-Object)
    if (($decodedSizes -join ',') -ne ($sizes -join ',')) { throw "Unexpected icon sizes: $decodedSizes." }
} finally { $inputStream.Dispose() }

# Decode the DIB frames with the same Windows icon API used for the tray.
foreach ($size in ($sizes | Where-Object { $_ -lt 256 })) {
    $inputStream = [IO.MemoryStream]::new($bytes, $false)
    try {
        $icon = [Drawing.Icon]::new($inputStream, $size, $size)
        try {
            $bitmap = $icon.ToBitmap()
            try {
                $center = $bitmap.GetPixel(3 * $size / 4, 3 * $size / 4)
                if ($icon.Width -ne $size -or $icon.Height -ne $size -or
                    $bitmap.GetPixel(0, 0).A -ne 0 -or $center.A -ne 255 -or
                    $center.R -ne 36 -or $center.G -ne 93 -or $center.B -ne 245) {
                    throw "Icon frame validation failed at $size px ($center)."
                }
            } finally { $bitmap.Dispose() }
        } finally { $icon.Dispose() }
    } finally { $inputStream.Dispose() }
}
$destination = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\WeChatTaskAssistant.ico'
[IO.File]::WriteAllBytes($destination, $bytes)
Write-Output "Verified and wrote $destination ($($sizes -join ', ') px)."
