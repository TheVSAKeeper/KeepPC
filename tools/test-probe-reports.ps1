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
try {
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
  $sample.Scenario = 'other'
  $sample | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $after
  try { & $compare -Before $before -After $after }
  catch { if ($_.Exception.Message -like '*той же пробы*') { return }; throw }
  throw 'Сравнение разных сценариев должно завершаться ошибкой.'
}
finally {
  [IO.File]::Delete($before)
  [IO.File]::Delete($after)
  $directory.Delete()
}
