$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$runner = Join-Path $root 'benchmarks/KeepPC.Benchmarks/bin/Release/net11.0-windows/KeepPC.Benchmarks.exe'
$cases = @(& $runner --probe list | ConvertFrom-Json)
if ($LASTEXITCODE -or !$cases.Count -or ($cases | Group-Object Name | Where-Object Count -ne 1) -or
    ($cases | Where-Object { !$_.Description -or $_.Name -cnotmatch '^[a-z][a-z0-9-]*$' -or $_.Name -in 'all','list' })) {
  throw 'Проверьте имена и описания в ProbeCatalog.'
}

$compare = Join-Path $PSScriptRoot 'compare-probes.ps1'
$directory = [IO.Directory]::CreateDirectory((Join-Path $root ('bin/probes/check-' + [guid]::NewGuid().ToString('N'))))
$before = Join-Path $directory.FullName 'before.json'
$after = Join-Path $directory.FullName 'after.json'
$timeline = Join-Path $directory.FullName 'timeline.jsonl'
$picture = Join-Path $directory.FullName 'timeline.png'
$failed = Join-Path $directory.FullName 'result.json'
try {
  $PSNativeCommandUseErrorActionPreference = $false
  # Never attach to the test host or accept a PID with another scenario.
  & $runner --probe memory $directory.FullName 1 --process-id $PID 2>$null
  if ($LASTEXITCODE -ne 1 -or (Get-Content -LiteralPath $failed -Raw | ConvertFrom-Json).Status -ne 'failed' -or
      (Test-Path -LiteralPath $timeline)) { throw 'Принят посторонний процесс.' }
  & $runner --probe table $directory.FullName 1 --process-id $PID 2>$null
  if ($LASTEXITCODE -ne 2) { throw 'Номер процесса применён к другому сценарию.' }
  & $runner --probe memory $directory.FullName 1 --trace --process-id $PID 2>$null
  if ($LASTEXITCODE -ne 2) { throw 'Смешаны измерения разных процессов.' }
  & $runner --probe memory $directory.FullName 1 --monitor 2 2>$null
  if ($LASTEXITCODE -ne 2) { throw 'Номер монитора принят для пробы памяти.' }
  & $runner --probe table $directory.FullName 1 --monitor 0 2>$null
  if ($LASTEXITCODE -ne 2) { throw 'Принят недопустимый номер монитора.' }
  $sample = @{
    Scenario = $cases[0].Name
    Context = @{ Seconds = 1; Trace = $false; Runtime = '.NET'; Architecture = 'X64' }
    Status = 'passed'
    Results = @{ nested = @{ time = 4; start = 0 }; one = 1 }
  }
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $before
  $sample.Context.Timeline = $false
  $sample.Results = @{ nested = @{ time = 3; start = 1 }; two = 2 }
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  $diff = @(& $compare -Before $before -After $after -WarningAction Stop)
  if ($diff.Count -ne 2 -or ($diff | Where-Object Metric -eq 'nested.time').ChangePercent -ne -25 -or
      $null -ne ($diff | Where-Object Metric -eq 'nested.start').ChangePercent) {
    throw 'Неверное сравнение показателей проб.'
  }
  $sample.Context.Timeline = $true
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  $null = & $compare -Before $before -After $after -WarningVariable notices -WarningAction SilentlyContinue
  if ($notices.Count -ne 1 -or $notices[0].Message -notlike '*Timeline*') {
    throw 'Сравнение не предупредило о разных режимах записи.'
  }
  $sample.Context.RunningWindow = $true
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  $null = & $compare -Before $before -After $after -WarningVariable notices -WarningAction SilentlyContinue
  if ($notices.Count -ne 2 -or $notices[1].Message -notlike '*RunningWindow*') {
    throw 'Сравнение не предупредило о разных источниках данных.'
  }
  $sample.Context.Narrow = $true
  $sample.Context.Monitor = 2
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  $null = & $compare -Before $before -After $after -WarningVariable notices -WarningAction SilentlyContinue
  if ($notices.Count -ne 4 -or !($notices.Message -match 'Monitor') -or !($notices.Message -match 'Narrow')) {
    throw 'Сравнение пропустило различия в условиях показа.'
  }
  $plot = Join-Path $PSScriptRoot 'plot-probe.ps1'
  $sample.Results.timeline = @{ Points = 3 }
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  $points = foreach ($second in 0,1,3600) {
    @{ ElapsedSeconds = $second; CpuMs = 0; AllocatedBytes = $second * 128
       PrivateBytes = 2MB; WorkingSetBytes = 1MB; ManagedBytes = 0; Handles = 3; Activity = 'processes' }
  }
  $points | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content -LiteralPath $timeline
  $path = & $plot -ResultFile $after
  $image = [Drawing.Image]::FromFile($path)
  try {
    if ($path -ne $picture -or $image.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid) {
      throw 'Не удалось прочитать график пробы.'
    }
  }
  finally { $image.Dispose() }
  [IO.File]::Delete($picture)
  $measure = Join-Path $PSScriptRoot 'measure-probe.ps1'
  $summary = & $measure -ResultFile $after
  if ($null -ne $summary.CommittedBytes -or $null -ne $summary.FullObjectBytes -or $summary.ManagedBytes.Median -ne 0) {
    throw 'В старой записи пропущенные измерения смешаны с нулями.'
  }
  $sample.Results.timeline.ObservedFullCollections = 1
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  foreach ($i in 1,2) {
    $points[$i].CommittedBytes = $i * 512KB
    $points[$i].FullCollection = @{ Index = 4; HeapBytes = 300KB; FragmentedBytes = 20KB; ObjectBytes = 280KB }
  }
  $points | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content -LiteralPath $timeline
  $summary = & $measure -ResultFile $after -SkipSeconds 1
  if ($summary.Points -ne 2 -or $summary.FullObjectBytes.Count -ne 1 -or $summary.FullObjectBytes.First -ne 280KB -or
      $null -ne $summary.FullFragmentedBytes.Change -or $summary.PrivateMinusCommittedBytes.Change -ne -512KB) {
    throw 'Одна сборка учтена несколько раз или неверно рассчитана разность.'
  }
  $windows = @(& $measure -ResultFile $after -WindowSeconds 3599)
  if ($windows.Count -ne 2 -or $null -ne $windows[0].CommittedChangeBytes -or
      $windows[1].CommittedChangeBytes -ne 512KB -or $windows[1].Seconds -ne 3599) {
    throw 'Изменение памяти рассчитано по неверным границам.'
  }
  $null = & $plot -ResultFile $after -Memory -OutputPath $picture
  [IO.File]::Delete($picture)
  $points[2].FullCollection.FragmentedBytes++
  $points | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content -LiteralPath $timeline
  $rejected = $false
  try { $null = & $measure -ResultFile $after }
  catch { if ($_.Exception.Message -notlike '*полной сборке*') { throw }; $rejected = $true }
  if (!$rejected) { throw 'Приняты несовместимые размеры кучи.' }
  $points[2].FullCollection.FragmentedBytes--
  $points[1].Remove('CpuMs')
  $points | ForEach-Object { $_ | ConvertTo-Json -Compress } | Set-Content -LiteralPath $timeline
  $missing = $false
  try { & $plot -ResultFile $after }
  catch { if ($_.Exception.Message -notlike '*CpuMs*') { throw }; $missing = $true }
  if (!$missing -or (Test-Path -LiteralPath $picture)) { throw 'Пропуск в показаниях стал точкой графика.' }
  $sample.Scenario = 'other'
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  try { & $compare -Before $before -After $after }
  catch { if ($_.Exception.Message -like '*той же пробы*') { return }; throw }
  throw 'Сравнение разных сценариев должно завершаться ошибкой.'
}
finally {
  [IO.File]::Delete($failed)
  [IO.File]::Delete($before)
  [IO.File]::Delete($after)
  [IO.File]::Delete($picture)
  [IO.File]::Delete($timeline)
  $directory.Delete()
}
