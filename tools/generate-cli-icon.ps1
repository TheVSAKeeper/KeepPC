$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing.Common

$root = Split-Path -Parent $PSScriptRoot
$sourcePath = Join-Path $root 'src/KeepPC.Wpf/Resources/KeepPC.ico'
$targetPath = Join-Path $root 'src/KeepPC.Cli/KeepPC.ico'

$orange = [System.Drawing.Color]::FromArgb(253, 83, 39)
$navy = [System.Drawing.Color]::FromArgb(5, 14, 54)
$glyph = @(
  '........',
  '.#......',
  '..#.....',
  '...#....',
  '..#.....',
  '.#......',
  '....###.',
  '........'
)

function Get-SourceBitmap($entry) {
  if ($entry.Bytes[0] -eq 0x89) {
    $stream = [System.IO.MemoryStream]::new($entry.Bytes)
    $image = [System.Drawing.Bitmap]::FromStream($stream)
    $bitmap = $image.Clone([System.Drawing.Rectangle]::new(0, 0, $entry.W, $entry.H), [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $image.Dispose()
    $stream.Dispose()
    return $bitmap
  }
  $headerSize = [BitConverter]::ToUInt32($entry.Bytes, 0)
  $width = [BitConverter]::ToInt32($entry.Bytes, 4)
  $height = [BitConverter]::ToInt32($entry.Bytes, 8) / 2
  $bitmap = [System.Drawing.Bitmap]::new($width, $height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $data = $bitmap.LockBits([System.Drawing.Rectangle]::new(0, 0, $width, $height), [System.Drawing.Imaging.ImageLockMode]::WriteOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $buffer = [byte[]]::new($data.Stride * $height)
  $stride = $width * 4
  for ($y = 0; $y -lt $height; $y++) {
    [Array]::Copy($entry.Bytes, $headerSize + ($height - 1 - $y) * $stride, $buffer, $y * $data.Stride, $stride)
  }
  [System.Runtime.InteropServices.Marshal]::Copy($buffer, 0, $data.Scan0, $buffer.Length)
  $bitmap.UnlockBits($data)
  return $bitmap
}

function New-RoundedPath($x, $y, $size, $radius) {
  $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
  $diameter = $radius * 2
  $path.AddArc($x, $y, $diameter, $diameter, 180, 90)
  $path.AddArc($x + $size - $diameter, $y, $diameter, $diameter, 270, 90)
  $path.AddArc($x + $size - $diameter, $y + $size - $diameter, $diameter, $diameter, 0, 90)
  $path.AddArc($x, $y + $size - $diameter, $diameter, $diameter, 90, 90)
  $path.CloseFigure()
  return $path
}

function Get-DibBytes($bitmap) {
  $size = $bitmap.Width
  $stream = [System.IO.MemoryStream]::new()
  $writer = [System.IO.BinaryWriter]::new($stream)
  $writer.Write([uint32]40)
  $writer.Write([int32]$size)
  $writer.Write([int32]($size * 2))
  $writer.Write([uint16]1)
  $writer.Write([uint16]32)
  $writer.Write([uint32]0)
  $writer.Write([uint32]($size * $size * 4))
  $writer.Write([int32]0)
  $writer.Write([int32]0)
  $writer.Write([uint32]0)
  $writer.Write([uint32]0)
  for ($y = $size - 1; $y -ge 0; $y--) {
    for ($x = 0; $x -lt $size; $x++) {
      $pixel = $bitmap.GetPixel($x, $y)
      $writer.Write($pixel.B)
      $writer.Write($pixel.G)
      $writer.Write($pixel.R)
      $writer.Write($pixel.A)
    }
  }
  $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
  for ($y = $size - 1; $y -ge 0; $y--) {
    $row = [byte[]]::new($maskStride)
    for ($x = 0; $x -lt $size; $x++) {
      if ($bitmap.GetPixel($x, $y).A -lt 128) {
        $row[[int][Math]::Floor($x / 8)] = $row[[int][Math]::Floor($x / 8)] -bor (1 -shl (7 - ($x % 8)))
      }
    }
    $writer.Write($row)
  }
  $writer.Flush()
  $bytes = $stream.ToArray()
  $writer.Dispose()
  $stream.Dispose()
  return , $bytes
}

$sourceBytes = [System.IO.File]::ReadAllBytes($sourcePath)
$sourceCount = [BitConverter]::ToUInt16($sourceBytes, 4)
$sourceEntries = @()
for ($i = 0; $i -lt $sourceCount; $i++) {
  $offset = 6 + 16 * $i
  $width = $sourceBytes[$offset]
  if ($width -eq 0) { $width = 256 }
  $height = $sourceBytes[$offset + 1]
  if ($height -eq 0) { $height = 256 }
  $length = [BitConverter]::ToUInt32($sourceBytes, $offset + 8)
  $dataOffset = [BitConverter]::ToUInt32($sourceBytes, $offset + 12)
  $bytes = [byte[]]::new($length)
  [Array]::Copy($sourceBytes, $dataOffset, $bytes, 0, $length)
  $sourceEntries += [pscustomobject]@{ W = $width; H = $height; Bytes = $bytes }
}

$images = @()
foreach ($entry in $sourceEntries) {
  $size = $entry.W
  $original = Get-SourceBitmap $entry
  $canvas = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $graphics = [System.Drawing.Graphics]::FromImage($canvas)
  $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
  $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
  $graphics.Clear([System.Drawing.Color]::Transparent)
  $graphics.DrawImage($original, 0, 0, $size, $size)

  $ratio = if ($size -le 32) { 0.48 } else { 0.46 }
  $badge = [Math]::Max(8, [Math]::Round($size * $ratio))
  $margin = [Math]::Max(1, [Math]::Round($size * 0.045))
  $left = $size - $margin - $badge
  $top = $size - $margin - $badge
  $path = New-RoundedPath $left $top $badge ([Math]::Max(1.5, $badge * 0.22))
  $brush = [System.Drawing.SolidBrush]::new($orange)
  $graphics.FillPath($brush, $path)
  $brush.Dispose()
  $path.Dispose()

  if ($size -le 20) {
    for ($dy = 0; $dy -lt $badge; $dy++) {
      $sy = [Math]::Min(7, [int][Math]::Floor($dy * 8 / $badge))
      for ($dx = 0; $dx -lt $badge; $dx++) {
        $sx = [Math]::Min(7, [int][Math]::Floor($dx * 8 / $badge))
        if ($glyph[$sy][$sx] -eq '#') {
          $canvas.SetPixel($left + $dx, $top + $dy, $navy)
        }
      }
    }
  }
  else {
    $stroke = [Math]::Max(1.0, $badge * 0.115)
    $pen = [System.Drawing.Pen]::new($navy, [single]$stroke)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $p1 = [System.Drawing.PointF]::new([single]($left + 0.23 * $badge), [single]($top + 0.27 * $badge))
    $p2 = [System.Drawing.PointF]::new([single]($left + 0.50 * $badge), [single]($top + 0.50 * $badge))
    $p3 = [System.Drawing.PointF]::new([single]($left + 0.23 * $badge), [single]($top + 0.73 * $badge))
    $graphics.DrawLines($pen, [System.Drawing.PointF[]]@($p1, $p2, $p3))
    $p4 = [System.Drawing.PointF]::new([single]($left + 0.55 * $badge), [single]($top + 0.73 * $badge))
    $p5 = [System.Drawing.PointF]::new([single]($left + 0.80 * $badge), [single]($top + 0.73 * $badge))
    $graphics.DrawLine($pen, $p4, $p5)
    $pen.Dispose()
  }
  $graphics.Dispose()

  for ($y = 0; $y -lt $size; $y++) {
    for ($x = 0; $x -lt $size; $x++) {
      $alpha = $original.GetPixel($x, $y).A
      if ($alpha -eq 0) {
        $canvas.SetPixel($x, $y, [System.Drawing.Color]::FromArgb(0, 0, 0, 0))
      }
      elseif ($alpha -lt 255) {
        $pixel = $canvas.GetPixel($x, $y)
        $newAlpha = [int][Math]::Round($pixel.A * $alpha / 255)
        $canvas.SetPixel($x, $y, [System.Drawing.Color]::FromArgb($newAlpha, $pixel.R, $pixel.G, $pixel.B))
      }
    }
  }
  $original.Dispose()

  if ($size -ge 256) {
    $stream = [System.IO.MemoryStream]::new()
    $canvas.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $stream.ToArray()
    $stream.Dispose()
    $images += [pscustomobject]@{ W = $size; H = $size; Bytes = $bytes }
  }
  else {
    $images += [pscustomobject]@{ W = $size; H = $size; Bytes = (Get-DibBytes $canvas) }
  }
  $canvas.Dispose()
}

$output = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($output)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
  $writer.Write([byte]$(if ($image.W -eq 256) { 0 } else { $image.W }))
  $writer.Write([byte]$(if ($image.H -eq 256) { 0 } else { $image.H }))
  $writer.Write([byte]0)
  $writer.Write([byte]0)
  $writer.Write([uint16]1)
  $writer.Write([uint16]32)
  $writer.Write([uint32]$image.Bytes.Length)
  $writer.Write([uint32]$offset)
  $offset += $image.Bytes.Length
}
foreach ($image in $images) {
  $writer.Write($image.Bytes)
}
$writer.Flush()
[System.IO.File]::WriteAllBytes($targetPath, $output.ToArray())
$writer.Dispose()
$output.Dispose()
