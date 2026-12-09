Add-Type -AssemblyName System.Drawing

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngs = @()

foreach ($size in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $color = [System.Drawing.Color]::FromArgb(53, 199, 119)
    $margin = [float]([Math]::Max(1, $size * 0.06))

    if ($size -ge 32) {
        $glow = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(40, $color))
        $g.FillEllipse($glow, 0, 0, $size, $size)
        $glow.Dispose()
    }

    $dot = New-Object System.Drawing.SolidBrush($color)
    $g.FillEllipse($dot, $margin, $margin, ($size - 2 * $margin), ($size - 2 * $margin))
    $dot.Dispose()

    if ($size -ge 32) {
        $hl = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(70, 255, 255, 255))
        $g.FillEllipse($hl, ($size * 0.30), ($size * 0.26), ($size * 0.28), ($size * 0.20))
        $hl.Dispose()
    }

    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()

    $pngs += ,$ms.ToArray()
    $ms.Dispose()
}

# Сборка ICO: заголовок, каталог, PNG-данные
$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($out)

$writer.Write([UInt16]0)              # reserved
$writer.Write([UInt16]1)              # type = icon
$writer.Write([UInt16]$sizes.Count)   # count

$offset = 6 + 16 * $sizes.Count

for ($i = 0; $i -lt $sizes.Count; $i++) {
    $size = $sizes[$i]
    $data = $pngs[$i]

    $dim = if ($size -ge 256) { 0 } else { $size }
    $writer.Write([byte]$dim)         # width
    $writer.Write([byte]$dim)         # height
    $writer.Write([byte]0)            # palette
    $writer.Write([byte]0)            # reserved
    $writer.Write([UInt16]1)          # planes
    $writer.Write([UInt16]32)         # bpp
    $writer.Write([UInt32]$data.Length)
    $writer.Write([UInt32]$offset)

    $offset += $data.Length
}

foreach ($data in $pngs) { $writer.Write($data) }

$writer.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'app.ico'), $out.ToArray())
$writer.Dispose()
$out.Dispose()

"app.ico: $((Get-Item (Join-Path $PSScriptRoot 'app.ico')).Length) bytes"
