param([string]$PreviewPath = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$frames = Join-Path $root 'assets\icon'
$ico = Join-Path $root 'assets\app.ico'
$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
Add-Type -AssemblyName System.Drawing

# Preserve the artist-exported PNGs byte for byte, including edge transparency.
$images = foreach ($n in $sizes) {
    $file = Join-Path $frames "$n.png"
    $bitmap = [Drawing.Bitmap]::FromFile($file)
    try {
        if ($bitmap.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid -or
            $bitmap.Width -ne $n -or $bitmap.Height -ne $n) { throw "Invalid icon frame $file" }
    } finally { $bitmap.Dispose() }
    ,([IO.File]::ReadAllBytes($file))
}

$buffer = New-Object IO.MemoryStream
$writer = New-Object IO.BinaryWriter($buffer)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dim = [byte]($sizes[$i] % 256)
        $writer.Write($dim)
        $writer.Write($dim)
        $writer.Write([uint16]0)
        $writer.Write([uint16]0)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image) }
    $writer.Flush()
    [IO.File]::WriteAllBytes($ico, $buffer.ToArray())
} finally { $writer.Dispose(); $buffer.Dispose() }
Write-Output "Generated $ico ($($sizes.Count) sizes)"

if ($PreviewPath) {
    Add-Type -Path (Join-Path $root 'src\SnapDeckArtwork.cs') -ReferencedAssemblies System.Drawing
    $sheet = New-Object Drawing.Bitmap(1240, 460)
    $g = [Drawing.Graphics]::FromImage($sheet)
    $source = [IO.File]::OpenRead((Join-Path $frames '256.png'))
    try {
        foreach ($side in @(0, 1)) {
            $x = $side * 620
            $base = if ($side) { '#191a1e' } else { '#f3f4f7' }
            $brush = New-Object Drawing.SolidBrush([Drawing.ColorTranslator]::FromHtml($base))
            try { $g.FillRectangle($brush, $x, 0, 620, 460) } finally { $brush.Dispose() }
            foreach ($state in @($true, $false)) {
                $y = if ($state) { 126 } else { 334 }
                $left = $x + 40
                foreach ($s in @(176, 96, 64, 40, 24, 16)) {
                    $source.Position = 0
                    $icon = [TableClipImg.SnapDeckArtwork]::Render($source, $s, $state)
                    try { $g.DrawImageUnscaled($icon, $left, [int]($y - $s / 2)) }
                    finally { $icon.Dispose() }
                    $left += $s + 25
                }
            }
        }
        $out = [IO.Path]::GetFullPath($PreviewPath)
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($out))
        $sheet.Save($out, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $source.Dispose(); $g.Dispose(); $sheet.Dispose() }
}
