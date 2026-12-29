[CmdletBinding()]
param(
  [ValidateNotNullOrEmpty()][string[]]$Probe = @('history'),
  [ValidateRange(1, [int]::MaxValue)][int]$Seconds = 30,
  [ValidateRange(1, [int]::MaxValue)][int]$ProcessId,
  [ValidateRange(1, [int]::MaxValue)][int]$Monitor,
  [switch]$Narrow,
  [switch]$Trace,
  [switch]$Timeline,
  [switch]$List
)

$ErrorActionPreference = 'Stop'
# Inspect each native exit code so a failed probe cannot interrupt the rest of the batch.
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -LiteralPath $PSScriptRoot
$dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
$project = Join-Path $root 'benchmarks/KeepPC.Benchmarks'
$runner = Join-Path $project 'bin/Release/net11.0-windows/KeepPC.Benchmarks.exe'

Push-Location -LiteralPath $root
try {
  & $dotnet build $project -c Release -m:1 -p:RestoreLockedMode=true -warnaserror --verbosity quiet | Out-Host
  if ($LASTEXITCODE) { throw 'Не удалось собрать проверки KeepPC.' }
  $catalog = & $runner --probe list
  if ($LASTEXITCODE) { throw 'Не удалось получить список проверок.' }
  $cases = @($catalog | ConvertFrom-Json)
  if ($List) { $cases; return }

  $requested = @($Probe -split ',' | ForEach-Object { $_.Trim() })
  if (($Monitor -or $Narrow) -and ($requested.Count -ne 1 -or $requested[0] -ne 'table')) {
    throw 'Укажите -Monitor и -Narrow только для отдельного запуска table.'
  }
  if ($ProcessId -and ($requested.Count -ne 1 -or $requested[0] -ne 'memory' -or $Trace)) {
    throw 'Укажите -ProcessId только при запуске memory без ключа -Trace.'
  }
  foreach ($name in $requested) {
    if ($name -ne 'all' -and $cases.Name -notcontains $name) { throw "Нет проверки «$name». Список доступен по ключу -List." }
  }
  if ($requested -contains 'all') { $requested = @($cases.Name) }
  $extra = @(
    if ($Trace) { '--trace' }
    if ($Timeline) { '--timeline' }
    if ($ProcessId) { '--process-id'; $ProcessId }
    if ($Monitor) { '--monitor'; $Monitor }
    if ($Narrow) { '--narrow' }
  )

  $id = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
  $destination = Join-Path $root "bin/probes/$id"
  [void][IO.Directory]::CreateDirectory($destination)
  Write-Host "Результаты в $destination"
  $results = foreach ($case in $cases) {
    if ($case.Name -notin $requested) { continue }
    $folder = Join-Path $destination $case.Name
    [void][IO.Directory]::CreateDirectory($folder)
    Write-Host $case.Description
    $log = Join-Path $folder 'run.log'
    $start = [Diagnostics.Stopwatch]::StartNew()
    & $runner --probe $case.Name $folder $Seconds @extra *> $log
    $code = $LASTEXITCODE
    $file = Join-Path $folder 'result.json'
    $status = 'failed'
    try {
      $report = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json -AsHashtable
      if ($code -eq 0 -and $report.Scenario -ceq $case.Name -and $report.Status -cin 'passed','partial') {
        $status = $report.Status
        foreach ($reason in $report.Unavailable) { Write-Warning "$($case.Name). $reason" }
      }
    }
    catch { Add-Content -LiteralPath $log -Value $_.Exception.Message }
    if ($status -eq 'failed') { Write-Warning "Проверка $($case.Name) не пройдена. Подробности в $log" }
    [pscustomobject]@{ Name = $case.Name; Status = $status; DurationSeconds = $start.Elapsed.TotalSeconds; ResultFile = $file }
  }
  ConvertTo-Json -InputObject @($results | Select-Object Name,Status,DurationSeconds) |
    Set-Content -LiteralPath (Join-Path $destination 'summary.json') -Encoding utf8
  $results
  if ($results.Status -contains 'failed') { throw 'Часть проверок не пройдена.' }
}
finally { Pop-Location }
