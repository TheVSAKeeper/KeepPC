[CmdletBinding()]
param(
  [Parameter(Mandatory)][string[]]$ResultFile,
  [ValidateRange(0, [int]::MaxValue)][int]$SkipSamples = 0,
  [switch]$ByOrder,
  [ValidateRange(0, [double]::MaxValue)][double]$ThresholdMs
)

$ErrorActionPreference = 'Stop'
$groups = [ordered]@{}
$paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$threshold = $PSBoundParameters.ContainsKey('ThresholdMs')

function Add-Observation([string]$Metric, $Value) {
  if (($Value -isnot [long] -and $Value -isnot [int] -and $Value -isnot [double]) -or
      ![double]::IsFinite($Value) -or $Value -lt 0) {
    throw "Проверьте показатель $Metric в строке $line файла $source."
  }
  $group = $groups[$Metric] ??= @{
    Values = [Collections.Generic.List[double]]::new()
    Peak = -1
    AtLeast = 0
  }
  if ($Value -gt $group.Peak) {
    $group.Peak = $Value
    $group.PeakRun = $run
    $group.PeakLine = $line
  }
  if ($threshold -and $Value -ge $ThresholdMs) { $group.AtLeast++ }
  $group.Values.Add($Value)
}

function Add-WindowsSample($Row) {
  foreach ($name in 'TotalMs','IntervalMs','PauseMs','QueryMs','ParseMs','CpuSensorMs','Processes','Attempts','SnapshotBytes','ThreadBytes') {
    Add-Observation $name $Row[$name]
  }
  if ($null -ne $Row.AdaptersMs) { Add-Observation 'AdaptersMs' $Row.AdaptersMs }
  if (!$stages.Count -or $Row.Stages.Count -ne $stages.Count) { throw 'Изменился состав этапов сбора.' }
  $total = 0.0
  foreach ($stage in $stages) {
    Add-Observation "stage-$stage.Ms" $Row.Stages[$stage]
    $total += $Row.Stages[$stage]
  }
  # Sampler times are expressed in milliseconds with TimeSpan tick precision.
  if ([math]::Round($total * 10000) -ne [math]::Round($Row.TotalMs * 10000)) {
    throw 'Сумма длительностей этапов не совпала со временем сбора.'
  }
  if ($Row.Disks -isnot [array] -or $Row.DiskCount -isnot [long] -or $Row.DiskSensors -isnot [long]) {
    throw 'Нет сведений о дисках.'
  }
  $disks = [Collections.Generic.HashSet[long]]::new()
  $known = 0
  foreach ($disk in $Row.Disks) {
    if ($disk.Number -isnot [long] -or $disk.Number -lt 0 -or !$disks.Add($disk.Number) -or
        $disk.Available -isnot [bool] -or $disk.Error -isnot [long] -or
        ($disk.Available -and ($null -eq $disk.QueryMs -or $disk.Error -ne 0)) -or
        (($null -eq $disk.QueryMs) -ne ($null -eq $disk.CloseMs))) {
      throw 'Противоречивые данные об опросе диска.'
    }
    if ($disk.Available) { $known++ }
    $key = "disk-$($disk.Number)"
    Add-Observation "$key.OpenMs" $disk.OpenMs
    if ($null -ne $disk.QueryMs) {
      Add-Observation "$key.QueryMs" $disk.QueryMs
      Add-Observation "$key.CloseMs" $disk.CloseMs
    }
  }
  if ($known -ne $Row.DiskSensors -or $disks.Count -gt $Row.DiskCount) { throw 'Не совпало число датчиков.' }
}

function Add-TableAction($Row) {
  $key = $Row.Action
  $time = $Row.Timing
  if ($key -cnotin 'wheel','page','select','sort','refresh' -or $time.Operation -cne $key -or
      $Row.Reverse -isnot [bool] -or $Row.Round -isnot [long] -or $time.InputInsideHandler -ne $false -or
      $Row.Round -lt -$settings.WarmupRounds -or $Row.Round -ge $settings.MeasuredRounds -or
      !$actions.Add("$key/$($Row.Round)/$($Row.Reverse)")) {
    throw 'Нарушена последовательность действий с таблицей.'
  }
  if ($Row.Round -lt 0) { return }
  if ($ByOrder) { $key += $(if ($Row.Reverse) { '.reverse' } else { '.forward' }) }
  Add-Observation "$key.AllocatedBytes" $time.DispatcherAllocatedBytes
  Add-Observation "$key.Realized" $Row.Realized
  if ($null -eq $context.Monitor) {
    if ($null -ne $Row.RenderingGapMs -or $null -ne $Row.ToRenderingMs) { throw 'Замер показа получен на скрытом столе.' }
    return
  }
  foreach ($name in 'InputWaitMs','RenderingGapMs','ToRenderingMs') { Add-Observation "$key.$name" $Row[$name] }
  foreach ($name in 'HandlerMs','WpfIdleMs','MaximumGapMs','GcAtEndMs') { Add-Observation "$key.$name" $time[$name] }
  if ($null -eq $time.InputQueuedMs -or $null -eq $time.InputMs -or
      [math]::Round($Row.InputWaitMs * 10000) -ne [math]::Round(($time.InputMs - $time.InputQueuedMs) * 10000)) {
    throw 'Не совпало ожидание ввода в очереди.'
  }
  Add-Observation "$key.InputPeriods" ($Row.InputWaitMs / $period)
  Add-Observation "$key.RenderingPeriods" ($Row.RenderingGapMs / $period)
}

$signature = $null
$run = 0
foreach ($path in $ResultFile) {
  $run++
  $file = Get-Item -LiteralPath $path
  if (!$paths.Add($file.FullName)) { throw 'Один результат указан дважды.' }
  $report = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -AsHashtable
  $context = $report.Context
  if (!$context -or $report.Status -cnotin 'passed','partial' -or $report.Scenario -cnotin 'windows','table') {
    throw 'Выберите result.json завершённой пробы windows или table.'
  }
  if ($report.Status -eq 'partial') { Write-Warning "$path. $($report.Unavailable -join ' ')" }
  $table = $report.Scenario -ceq 'table'
  $conditions = [ordered]@{ Scenario = $report.Scenario }
  foreach ($field in 'Build','Trace','Timeline','Runtime','Architecture','Monitor','Narrow') {
    $conditions[$field] = $context[$field]
  }
  if ($ResultFile.Count -gt 1) {
    foreach ($name in 'Probe','Desktop','Collector','Windows','Core') {
      if (!$context.Modules -or !$context.Modules[$name]) {
        throw 'Для объединения серий нужны идентификаторы модулей. Проверьте каждый запуск отдельно.'
      }
      $conditions[$name] = $context.Modules[$name]
    }
  }
  if ($table) {
    if ($SkipSamples) { throw 'Для таблицы прогрев исключается автоматически.' }
    $source = Join-Path $file.DirectoryName 'actions.jsonl'
    $settings = $report.Results.actions
    foreach ($field in 'Width','Height','FontSize','Dpi','RenderingTier','Orders','WarmupRounds','MeasuredRounds') {
      $conditions[$field] = $settings[$field]
    }
    $count = $settings.Count
    if ($settings.Orders -ne 2 -or $settings.WarmupRounds -lt 0 -or $settings.MeasuredRounds -lt 1 -or
        $count -ne 10 * ($settings.WarmupRounds + $settings.MeasuredRounds)) {
      throw 'Неполная серия действий с таблицей.'
    }
    $actions = [Collections.Generic.HashSet[string]]::new()
    $period = $report.Results.'rendering-baseline'.MedianMs
    if ($null -ne $context.Monitor -and !($period -gt 0)) { throw 'Пропущен исходный интервал отрисовки.' }
  }
  else {
    if ($ByOrder) { throw 'Два порядка действий есть только у пробы table.' }
    $source = Join-Path $file.DirectoryName 'samples.jsonl'
    $count = $report.Results.sample.Count
    $stages = @($report.Results.Keys | Where-Object { $_ -clike 'stage-*' } | ForEach-Object { $_.Substring(6) })
    if ($count -ne $context.Seconds -or $SkipSamples -ge $count) { throw 'Не хватает замеров Windows.' }
  }
  $current = $conditions | ConvertTo-Json -Compress
  $signature ??= $current
  if ($signature -cne $current) { throw 'Условия серий различаются. Сравните запуски через compare-probes.ps1.' }
  $line = 0
  $previous = $null
  Get-Content -LiteralPath $source | ConvertFrom-Json -AsHashtable | ForEach-Object {
    $line++
    if ($table) { Add-TableAction $_ }
    else {
      if (!$_.CapturedAtUtc -or ($previous -and $_.CapturedAtUtc -le $previous)) { throw 'Нарушена хронология замеров Windows.' }
      $previous = $_.CapturedAtUtc
      if ($line -gt $SkipSamples) { Add-WindowsSample $_ }
    }
  }
  if ($line -ne $count) { throw "Число строк в $source не совпало со сводкой." }
}

foreach ($key in $groups.Keys) {
  $group = $groups[$key]
  $values = $group.Values
  $values.Sort()
  $n = $values.Count
  $i = $n -shr 1
  [pscustomobject]@{
    Metric = $key
    Count = $n
    Minimum = $values[0]
    Median = if ($n % 2) { $values[$i] } else { ($values[$i - 1] + $values[$i]) / 2 }
    P95 = $values[[math]::Ceiling($n * 0.95) - 1]
    P99 = $values[[math]::Ceiling($n * 0.99) - 1]
    Maximum = $values[$n - 1]
    Mean = [Linq.Enumerable]::Average($values)
    AtLeast = if ($threshold -and $key -like '*Ms') { $group.AtLeast }
    PeakRun = $group.PeakRun
    PeakLine = $group.PeakLine
  }
}
