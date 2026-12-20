[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$ResultFile,
  [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $ResultFile
$report = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -AsHashtable
if (!$report.Context.Timeline -or $report.Status -cnotin 'passed','partial') {
  throw 'Выберите result.json завершённой пробы с ключом -Timeline.'
}
$inputPath = Join-Path $file.DirectoryName 'timeline.jsonl'
if (!$OutputPath) { $OutputPath = Join-Path $file.DirectoryName 'timeline.png' }
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$rows = @(Get-Content -LiteralPath $inputPath | ConvertFrom-Json -AsHashtable)
if ($rows.Count -lt 2 -or $rows.Count -ne $report.Results.timeline.Points) { throw 'Запись точек неполная.' }
$fields = 'ElapsedSeconds','CpuMs','AllocatedBytes','WorkingSetBytes','PrivateBytes','ManagedBytes','Handles'
$previous = $null
foreach ($row in $rows) {
  foreach ($field in $fields) {
    $value = $row[$field]
    if (($value -isnot [long] -and $value -isnot [double]) -or ![double]::IsFinite($value) -or $value -lt 0) {
      throw "Нет показания $field."
    }
  }
  if ($previous -and ($row.ElapsedSeconds -le $previous.ElapsedSeconds -or
      $row.CpuMs -lt $previous.CpuMs -or $row.AllocatedBytes -lt $previous.AllocatedBytes)) {
    throw 'Нарушена последовательность точек.'
  }
  $previous = $row
}

$duration = $rows[-1].ElapsedSeconds - $rows[0].ElapsedSeconds
$left = 335
$width = 970
$positions = [single[]]::new($rows.Count)
for ($i = 0; $i -lt $rows.Count; $i++) {
  $positions[$i] = $left + $width * ($rows[$i].ElapsedSeconds - $rows[0].ElapsedSeconds) / $duration
}
$bitmap = [Drawing.Bitmap]::new(1360, 1000)
$draw = [Drawing.Graphics]::FromImage($bitmap)
$draw.SmoothingMode = 'AntiAlias'
$draw.TextRenderingHint = 'AntiAliasGridFit'
$draw.Clear([Drawing.Color]::White)
$muted = '#536881'
$ink = '#142C45'
$grid = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#DAE4EC'))
function Write-ProbeText($Text, $X, $Y, $Size, $Color = $ink, $Style = 'Regular', [switch]$Center) {
  $font = [Drawing.Font]::new('Segoe UI', $Size, [Drawing.FontStyle]$Style, [Drawing.GraphicsUnit]::Pixel)
  $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($Color))
  try {
    if ($Center) { $X -= $draw.MeasureString([string]$Text, $font).Width / 2 }
    $draw.DrawString([string]$Text, $font, $brush, [single]$X, [single]$Y)
  }
  finally { $font.Dispose(); $brush.Dispose() }
}

function Get-ProbeTime($Seconds) {
  if ($duration -lt 60) { return "{0:0.##} с" -f $Seconds }
  $span = [TimeSpan]::FromSeconds([math]::Round($Seconds))
  return '{0}:{1:00}:{2:00}' -f [math]::Floor($span.TotalHours), $span.Minutes, $span.Seconds
}

function Write-ProbeSeries($Index, $Title, $Field, $Unit, $Divisor, $Color, [switch]$Rate) {
  $top = 150 + $Index * 130
  $bottom = $top + 96
  $values = [double[]]::new($rows.Count)
  for ($i = [int]$Rate.IsPresent; $i -lt $rows.Count; $i++) {
    $v = $rows[$i][$Field]
    if ($Rate) {
      $v = ($v - $rows[$i - 1][$Field]) / ($rows[$i].ElapsedSeconds - $rows[$i - 1].ElapsedSeconds)
    }
    $values[$i] = $v / $Divisor
  }
  $peak = ($values | Measure-Object -Maximum).Maximum
  $scale = if ($peak -gt 0) { 96 / $peak } else { 0 }
  $value = if ($Rate) { ($rows[-1][$Field] - $rows[0][$Field]) / $Divisor / $duration } else { $values[-1] }
  $label = if ($Rate) { 'В среднем' } else { 'В конце' }
  Write-ProbeText $Title 42 $top 19 $ink Bold
  Write-ProbeText ("{0:0.##} {1}" -f $value, $Unit) 40 ($top+25) 27 $Color Bold
  Write-ProbeText ("{0}   ·   Пик {1:0.##}" -f $label, $peak) 42 ($top+66) 16 $muted
  foreach ($y in $top, ($top+48), $bottom) { $draw.DrawLine($grid, $left, $y, ($left+$width), $y) }
  for ($i = 0; $i -le 5; $i++) {
    $x = $left + $i * $width / 5
    $draw.DrawLine($grid, $x, $top, $x, $bottom)
    if ($Index -eq 5) { Write-ProbeText (Get-ProbeTime ($i * $duration / 5)) $x ($bottom+10) 16 $muted -Center }
  }
  $points = [Collections.Generic.List[Drawing.PointF]]::new()
  for ($i = [int]$Rate.IsPresent; $i -lt $rows.Count; $i++) {
    $y = $bottom - $values[$i] * $scale
    if ($Rate) { $points.Add([Drawing.PointF]::new($positions[$i-1], $y)) }
    $points.Add([Drawing.PointF]::new($positions[$i], $y))
  }
  $pen = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml($Color), 2.8)
  $pen.LineJoin = 'Round'
  try { $draw.DrawLines($pen, $points.ToArray()) }
  finally { $pen.Dispose() }
}

try {
  Write-ProbeText 'KeepPC   /   Ресурсы процесса' 40 22 30 $ink Bold
  $notes = if ($report.Results.trace) { '   ·   С профилированием' }
  if ($report.Status -eq 'partial') { $notes += '   ·   Часть данных недоступна' }
  Write-ProbeText ("Проба {0}   ·   {1}   ·   Замеров {2}{3}" -f $report.Scenario,(Get-ProbeTime $duration),$rows.Count,$notes) 42 70 18 $muted
  $stages = @{ monitor = 'Монитор'; processes = 'Процессы'; minimized = 'Свёрнуто'; settings = 'Настройки' }
  for ($i = 0; $i -lt $rows.Count; $i++) {
    $key = $rows[$i].Activity
    if (!$key -or !$stages.ContainsKey($key)) { continue }
    $x = $positions[$i]
    while ($i + 1 -lt $rows.Count -and $rows[$i + 1].Activity -eq $key) { $i++ }
    $length = $positions[$i] - $x
    if ($length -lt 96) { continue }
    $band = if ($key -in 'processes','settings') { [Drawing.Brushes]::WhiteSmoke } else { [Drawing.Brushes]::AliceBlue }
    $draw.FillRectangle($band, [single]$x, 106, [single]$length, 790)
    $draw.DrawLine($grid, [single]$x, 106, [single]$x, 896)
    Write-ProbeText $stages[$key] ($x+$length/2) 111 16 $muted Bold -Center
  }
  Write-ProbeSeries 0 'Процессор' CpuMs 'мс/с' 1 '#1664B2' -Rate
  Write-ProbeSeries 1 'Частная память' PrivateBytes 'МиБ' 1MB '#097659'
  Write-ProbeSeries 2 'Рабочий набор' WorkingSetBytes 'МиБ' 1MB '#157286'
  Write-ProbeSeries 3 'Память .NET' ManagedBytes 'МиБ' 1MB '#6943B2'
  Write-ProbeSeries 4 'Выделения .NET' AllocatedBytes 'МиБ/с' 1MB '#A6480B' -Rate
  Write-ProbeSeries 5 'Дескрипторы' Handles '' 1 '#536881'
  Write-ProbeText 'Время от начала записи. У каждого графика своя шкала от нуля до пика.' 42 954 17 $muted
  $stream = [IO.File]::Open($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
  try { $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png) }
  finally { $stream.Dispose() }
  $target
}
finally { $grid.Dispose(); $draw.Dispose(); $bitmap.Dispose() }
