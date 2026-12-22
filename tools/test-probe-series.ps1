$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$measure = Join-Path $PSScriptRoot 'measure-probe-series.ps1'
$directory = [IO.Directory]::CreateDirectory((Join-Path $root ('bin/probes/series-' + [guid]::NewGuid().ToString('N'))))
$file = Join-Path $directory.FullName 'result.json'
$other = Join-Path $directory.FullName 'other.json'
$samples = Join-Path $directory.FullName 'samples.jsonl'
$actions = Join-Path $directory.FullName 'actions.jsonl'

function Assert-Refused([string]$Expected, [string[]]$Files = @($file)) {
  try { $null = & $measure -ResultFile $Files }
  catch { if ($_.Exception.Message -like $Expected) { return }; throw }
  throw "Приняты неполные данные. Ожидалось сообщение «$Expected»."
}

try {
  $report = @{
    Scenario = 'windows'
    Context = @{ Seconds = 4; Modules = @{ Probe = 'a'; Desktop = 'b'; Collector = 'c'; Windows = 'd'; Core = 'e' } }
    Status = 'passed'
    Results = @{ sample = @{ Count = 4 }; 'stage-Disks' = @{}; 'stage-ProcessSnapshot' = @{} }
  }
  $report | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $file
  $rows = foreach ($i in 0..3) {
    $query = @(500, $null, 0, 287)[$i]
    $open = $null -ne $query
    $known = $i -eq 2
    $time = 1.0 + $query
    @{
      CapturedAtUtc = [datetime]::UnixEpoch.AddSeconds($i)
      TotalMs = 3 + $time; IntervalMs = 1000; PauseMs = 0; QueryMs = 2; ParseMs = 1; CpuSensorMs = 0
      Processes = 3; Attempts = 1; SnapshotBytes = 512; ThreadBytes = 100
      Stages = @{ Disks = $time; ProcessSnapshot = 3 }
      DiskCount = 1; DiskSensors = [int]$known
      Disks = @(@{ Number = 4; OpenMs = 0.5; QueryMs = $query; CloseMs = if ($open) { 0.25 }
          Available = $known; Error = if ($known) { 0 } else { 1 } })
    }
  }
  $rows | ForEach-Object { $_ | ConvertTo-Json -Compress -Depth 5 } | Set-Content -LiteralPath $samples
  $data = & $measure -ResultFile $file -SkipSamples 1 -ThresholdMs 287
  $disk = $data | Where-Object Metric -eq 'disk-4.QueryMs'
  if ($disk.Count -ne 2 -or $disk.Minimum -ne 0 -or $disk.Median -ne 143.5 -or $disk.P95 -ne 287 -or
      $disk.P99 -ne 287 -or $disk.AtLeast -ne 1 -or $disk.PeakLine -ne 4 -or
      ($data | Where-Object Metric -eq 'disk-4.CloseMs').Count -ne 2 -or ($data | Where-Object Metric -eq 'AdaptersMs')) {
    throw 'Перепутаны прогрев, пропуск запроса или нулевой замер.'
  }
  $report.Context.Modules.Windows = 'f'
  $report | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $other
  Assert-Refused '*Условия серий*' @($file, $other)
  $rows[1].Disks[0].Available = $true
  $rows | ForEach-Object { $_ | ConvertTo-Json -Compress -Depth 5 } | Set-Content -LiteralPath $samples
  Assert-Refused '*опросе диска*'

  $report.Scenario = 'table'
  $report.Context.Monitor = 2
  $report.Results = @{
    actions = @{ Count = 20; Orders = 2; WarmupRounds = 1; MeasuredRounds = 1 }
    'rendering-baseline' = @{ MedianMs = 10 }
  }
  $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $file
  $rows = foreach ($reverse in $false,$true) {
    foreach ($round in -1,0) {
      foreach ($key in 'wheel','select','sort','refresh','page') {
        $wait = if ($round -lt 0) { 100 } elseif ($reverse) { 6 } else { 4 }
        @{
          Round = $round; Reverse = $reverse; Action = $key; Realized = 12; InputWaitMs = $wait
          RenderingGapMs = 10; ToRenderingMs = 9
          Timing = @{ Operation = $key; DispatcherAllocatedBytes = 2048; HandlerMs = 2; WpfIdleMs = 8; MaximumGapMs = 7
              GcAtEndMs = 0; InputQueuedMs = 1; InputMs = $wait + 1; InputInsideHandler = $false }
        }
      }
    }
  }
  $rows | ForEach-Object { $_ | ConvertTo-Json -Depth 4 -Compress } | Set-Content -LiteralPath $actions
  $data = & $measure -ResultFile $file
  $forward = & $measure -ResultFile $file -ByOrder | Where-Object Metric -eq 'wheel.forward.InputWaitMs'
  if (($data | Where-Object Metric -eq 'wheel.InputPeriods').Median -ne 0.5 -or $forward.Median -ne 4 -or
      ($data | Where-Object Metric -eq 'page.RenderingPeriods').Count -ne 2) {
    throw 'Перепутаны порядок действий, время ввода или интервал отрисовки.'
  }
  $rows[-1] = $rows[-2]
  $rows | ForEach-Object { $_ | ConvertTo-Json -Depth 4 -Compress } | Set-Content -LiteralPath $actions
  Assert-Refused '*последовательность действий*'
}
finally {
  [IO.File]::Delete($file)
  [IO.File]::Delete($other)
  [IO.File]::Delete($samples)
  [IO.File]::Delete($actions)
  $directory.Delete()
}
