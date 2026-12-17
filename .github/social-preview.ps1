using namespace System.Drawing
using namespace System.Drawing.Drawing2D

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing.Common
$canvas = [Bitmap]::new(1280, 640)
$g = [Graphics]::FromImage($canvas)
$g.SmoothingMode = 'AntiAlias'
$g.TextRenderingHint = 'AntiAliasGridFit'
$bg = [LinearGradientBrush]::new([Point]::new(0,0), [Point]::new(1240,620), [Color]::FromArgb(14,22,32), [Color]::FromArgb(11,51,60))
$g.FillRectangle($bg,0,0,1280,640)
$grid = [Pen]::new([Color]::FromArgb(25,150,220,220),1)
for ($x=760; $x -lt 1280; $x+=64) { $g.DrawLine($grid,$x,76,$x,564) }
for ($y=76; $y -le 564; $y+=61) { $g.DrawLine($grid,760,$y,1280,$y) }
$line = [Pen]::new([Color]::FromArgb(96,232,210),9)
$line.LineJoin = 'Round'
$g.DrawLines($line,[Point[]]@(
  [Point]::new(760,354), [Point]::new(848,354), [Point]::new(883,275),
  [Point]::new(915,399), [Point]::new(967,135), [Point]::new(1028,491),
  [Point]::new(1076,291), [Point]::new(1110,354), [Point]::new(1280,354)
))
$icon = [Icon]::new("$PSScriptRoot/../src/KeepPC.Wpf/Resources/KeepPC.ico",96,96)
$g.DrawIcon($icon,[Rectangle]::new(85,89,90,90))
function Draw-PreviewText([string]$Text,[int]$Size,[string]$Color,[int]$X,[int]$Y) {
  $font = [Font]::new('Segoe UI Semibold',$Size,[FontStyle]::Regular,[GraphicsUnit]::Pixel)
  $brush = [SolidBrush]::new([ColorTranslator]::FromHtml($Color))
  $g.DrawString($Text,$font,$brush,$X,$Y)
  $brush.Dispose()
  $font.Dispose()
}
Draw-PreviewText 'KeepPC' 134 '#FFF1D1' 72 170
Draw-PreviewText 'Монитор ресурсов Windows' 43 '#F1F6FA' 84 370
Draw-PreviewText 'История нагрузки   /   Процессы   /   CLI' 30 '#76E3D0' 86 461
$canvas.Save("$PSScriptRoot/social-preview.jpg",[Imaging.ImageFormat]::Jpeg)
$icon.Dispose()
$grid.Dispose()
$line.Dispose()
$bg.Dispose()
$g.Dispose()
$canvas.Dispose()
