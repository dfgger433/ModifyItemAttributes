#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$texturesRoot = Join-Path $projectRoot 'resourcepacks/default/assets/modifyitemattributes/textures/gui'
$panelsDir = Join-Path $texturesRoot 'panels'
$spritesDir = Join-Path $texturesRoot 'sprites'
[IO.Directory]::CreateDirectory($panelsDir) | Out-Null
[IO.Directory]::CreateDirectory($spritesDir) | Out-Null

# Pure-.NET deterministic RGBA PNG writer (no external Python/GDI dependencies).
$crcTable = [uint32[]]::new(256)
for ($n = 0; $n -lt 256; $n++) {
    [uint32]$c = $n
    for ($k = 0; $k -lt 8; $k++) {
        if (($c -band 1) -ne 0) { $c = [uint32](0xEDB88320u -bxor ($c -shr 1)) }
        else { $c = [uint32]($c -shr 1) }
    }
    $crcTable[$n] = $c
}

function Get-Crc32([byte[]]$bytes) {
    [uint32]$c = 0xFFFFFFFFu
    foreach ($b in $bytes) { $c = $crcTable[($c -bxor $b) -band 0xFF] -bxor ($c -shr 8) }
    return ($c -bxor 0xFFFFFFFFu)
}

function Write-BigEndianUInt32([IO.Stream]$stream, [uint32]$value) {
    $stream.WriteByte([byte](($value -shr 24) -band 0xFF))
    $stream.WriteByte([byte](($value -shr 16) -band 0xFF))
    $stream.WriteByte([byte](($value -shr 8) -band 0xFF))
    $stream.WriteByte([byte]($value -band 0xFF))
}

function Write-PngChunk([IO.Stream]$stream, [string]$type, [byte[]]$data) {
    Write-BigEndianUInt32 $stream ([uint32]$data.Length)
    $typeBytes = [Text.Encoding]::ASCII.GetBytes($type)
    $combined = [byte[]]::new(4 + $data.Length)
    [Array]::Copy($typeBytes, 0, $combined, 0, 4)
    if ($data.Length -gt 0) { [Array]::Copy($data, 0, $combined, 4, $data.Length) }
    $stream.Write($combined, 0, $combined.Length)
    Write-BigEndianUInt32 $stream (Get-Crc32 $combined)
}

function Write-RgbaPng([string]$path, [int]$width, [int]$height, [byte[]]$rgba) {
    $raw = [byte[]]::new($height * (1 + $width * 4))
    $stride = $width * 4
    for ($y = 0; $y -lt $height; $y++) {
        $dst = $y * (1 + $stride)
        $raw[$dst] = 0
        [Array]::Copy($rgba, $y * $stride, $raw, $dst + 1, $stride)
    }

    $zlib = [IO.MemoryStream]::new()
    $zlib.WriteByte(0x78)
    $zlib.WriteByte(0x01)
    $deflate = [IO.Compression.DeflateStream]::new($zlib, [IO.Compression.CompressionLevel]::Optimal, $true)
    $deflate.Write($raw, 0, $raw.Length)
    $deflate.Dispose()
    [uint32]$s1 = 1
    [uint32]$s2 = 0
    foreach ($b in $raw) {
        $s1 = ($s1 + $b) % 65521u
        $s2 = ($s2 + $s1) % 65521u
    }
    Write-BigEndianUInt32 $zlib (($s2 -shl 16) -bor $s1)

    $png = [IO.MemoryStream]::new()
    $sig = [byte[]](137, 80, 78, 71, 13, 10, 26, 10)
    $png.Write($sig, 0, $sig.Length)

    $ihdr = [IO.MemoryStream]::new()
    Write-BigEndianUInt32 $ihdr ([uint32]$width)
    Write-BigEndianUInt32 $ihdr ([uint32]$height)
    $ihdr.WriteByte(8)
    $ihdr.WriteByte(6)
    $ihdr.WriteByte(0)
    $ihdr.WriteByte(0)
    $ihdr.WriteByte(0)
    Write-PngChunk $png 'IHDR' $ihdr.ToArray()
    Write-PngChunk $png 'IDAT' $zlib.ToArray()
    Write-PngChunk $png 'IEND' ([byte[]]@())

    [IO.File]::WriteAllBytes($path, $png.ToArray())
}

function New-Canvas([int]$w, [int]$h) {
    return @{ W = $w; H = $h; Data = [byte[]]::new($w * $h * 4) }
}

function Set-Px($canvas, [int]$x, [int]$y, [byte[]]$color) {
    if ($x -lt 0 -or $y -lt 0 -or $x -ge $canvas.W -or $y -ge $canvas.H) { return }
    $i = ($y * $canvas.W + $x) * 4
    $canvas.Data[$i] = $color[0]
    $canvas.Data[$i + 1] = $color[1]
    $canvas.Data[$i + 2] = $color[2]
    $canvas.Data[$i + 3] = $color[3]
}

function Fill-Rect($canvas, [int]$rx, [int]$ry, [int]$rw, [int]$rh, [byte[]]$color) {
    for ($y = $ry; $y -lt $ry + $rh; $y++) {
        for ($x = $rx; $x -lt $rx + $rw; $x++) { Set-Px $canvas $x $y $color }
    }
}

function Draw-Panel($canvas, [int]$rx, [int]$ry, [int]$rw, [int]$rh, [byte[]]$bg, [byte[]]$border, [byte[]]$topEdge, [byte[]]$leftAccent = $null, [int]$accentWidth = 3) {
    Fill-Rect $canvas $rx $ry $rw $rh $bg
    Fill-Rect $canvas $rx $ry $rw 1 $border
    Fill-Rect $canvas $rx ($ry + $rh - 1) $rw 1 $border
    Fill-Rect $canvas $rx $ry 1 $rh $border
    Fill-Rect $canvas ($rx + $rw - 1) $ry 1 $rh $border
    if ($null -ne $topEdge) { Fill-Rect $canvas ($rx + 1) ($ry + 1) ($rw - 2) 1 $topEdge }
    if ($null -ne $leftAccent) { Fill-Rect $canvas ($rx + 1) ($ry + 1) $accentWidth ($rh - 2) $leftAccent }
}

$ground        = [byte[]](26, 36, 47, 250)
$groundBorder  = [byte[]](66, 94, 120, 255)
$groundTop     = [byte[]](145, 209, 255, 255)
$trayBg        = [byte[]](34, 47, 60, 245)
$trayBorder    = [byte[]](55, 76, 96, 255)
$trayHighlight = [byte[]](44, 60, 76, 255)
$cardBg        = [byte[]](42, 57, 71, 248)
$cardBorder    = [byte[]](64, 86, 108, 255)
$cardHighlight = [byte[]](52, 70, 87, 255)
$selBg         = [byte[]](30, 43, 56, 255)
$selBorder     = [byte[]](102, 138, 172, 255)
$lilac         = [byte[]](227, 169, 211, 255)
$blue          = [byte[]](145, 209, 255, 255)
$warning       = [byte[]](255, 184, 129, 255)

# 1. window_frame.png (32x32)
$canvas = New-Canvas 32 32
Draw-Panel $canvas 0 0 32 32 $ground $groundBorder $groundTop
Fill-Rect $canvas 1 2 30 2 $groundTop
Write-RgbaPng (Join-Path $panelsDir 'window_frame.png') 32 32 $canvas.Data

# 2. section_tray.png (24x24)
$canvas = New-Canvas 24 24
Draw-Panel $canvas 0 0 24 24 $trayBg $trayBorder $trayHighlight
Write-RgbaPng (Join-Path $panelsDir 'section_tray.png') 24 24 $canvas.Data

# 3. card_row.png (24x24)
$canvas = New-Canvas 24 24
Draw-Panel $canvas 0 0 24 24 $cardBg $cardBorder $cardHighlight
Write-RgbaPng (Join-Path $panelsDir 'card_row.png') 24 24 $canvas.Data

# 4. card_row_selected.png (24x24)
$canvas = New-Canvas 24 24
Draw-Panel $canvas 0 0 24 24 $selBg $selBorder $trayHighlight $lilac 3
Write-RgbaPng (Join-Path $panelsDir 'card_row_selected.png') 24 24 $canvas.Data

# 5. status_banner.png (24x24)
$canvas = New-Canvas 24 24
Draw-Panel $canvas 0 0 24 24 $ground $groundBorder $trayHighlight $lilac 3
Write-RgbaPng (Join-Path $panelsDir 'status_banner.png') 24 24 $canvas.Data

# 6. buttons.png (48x120: normal, hover, blue, lilac, warning)
$canvas = New-Canvas 48 120
Draw-Panel $canvas 0 0   48 24 ([byte[]](48, 65, 82, 255))   ([byte[]](82, 108, 134, 255))  ([byte[]](64, 86, 108, 255))
Draw-Panel $canvas 0 24  48 24 ([byte[]](60, 82, 104, 255))  ([byte[]](120, 168, 206, 255)) ([byte[]](78, 106, 132, 255))
Draw-Panel $canvas 0 48  48 24 ([byte[]](46, 78, 104, 255))  $blue                          ([byte[]](68, 114, 148, 255))
Draw-Panel $canvas 0 72  48 24 ([byte[]](82, 56, 78, 255))   $lilac                         ([byte[]](114, 78, 108, 255))
Draw-Panel $canvas 0 96  48 24 ([byte[]](96, 62, 42, 255))   $warning                       ([byte[]](128, 84, 58, 255))
Write-RgbaPng (Join-Path $spritesDir 'buttons.png') 48 120 $canvas.Data

# 7. input_field.png (48x48: normal, focused)
$canvas = New-Canvas 48 48
Draw-Panel $canvas 0 0  48 24 ([byte[]](18, 26, 35, 255)) ([byte[]](66, 92, 116, 255))  ([byte[]](14, 21, 29, 255))
Draw-Panel $canvas 0 24 48 24 ([byte[]](22, 32, 43, 255)) $blue                         ([byte[]](16, 24, 34, 255))
Write-RgbaPng (Join-Path $spritesDir 'input_field.png') 48 48 $canvas.Data

Write-Output "Generated default workbench textures under: $texturesRoot"
