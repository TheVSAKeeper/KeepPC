[CmdletBinding()]
param(
  [string[]]$Probe = @('history'),
  [ValidateRange(1, [int]::MaxValue)][int]$Seconds = 30,
  [switch]$List
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
$project = Join-Path $root 'benchmarks/KeepPC.Benchmarks'
$runner = Join-Path $project 'bin/Release/net11.0-windows/KeepPC.Benchmarks.exe'

Push-Location -LiteralPath $root
try {
  & $dotnet build $project -c Release -p:RestoreLockedMode=true -warnaserror --verbosity quiet
  if ($LASTEXITCODE) { throw 'Не удалось собрать проверки KeepPC.' }
  $catalog = & $runner --probe list
  if ($LASTEXITCODE) { throw 'Не удалось получить список проверок.' }
  $cases = @($catalog | ConvertFrom-Json)
  if ($List) { $cases; return }

  $requested = @($Probe -split ',' | ForEach-Object { $_.Trim() })
  if ($requested -contains 'all') { $requested = @($cases.Name) }
  foreach ($name in $requested) {
    if ($cases.Name -notcontains $name) { throw "Нет проверки «$name». Список доступен по ключу -List." }
  }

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
    & $runner --probe $case.Name $folder $Seconds *> $log
    $code = $LASTEXITCODE
    $file = Join-Path $folder 'result.json'
    $report = if (Test-Path -LiteralPath $file) { Get-Content -Raw -LiteralPath $file | ConvertFrom-Json }
    $passed = $code -eq 0 -and $report.Success -and $report.Scenario -ceq $case.Name
    if (!$passed) { Write-Warning "Проверка $($case.Name) не пройдена. Подробности в $log" }
    [pscustomobject]@{ Name = $case.Name; Success = $passed; DurationSeconds = $start.Elapsed.TotalSeconds }
  }
  ConvertTo-Json -InputObject @($results) | Set-Content -LiteralPath (Join-Path $destination 'summary.json') -Encoding utf8
  $results
  if ($results.Success -contains $false) { throw 'Часть проверок не пройдена.' }
}
finally { Pop-Location }
