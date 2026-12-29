[CmdletBinding()]
param([ValidatePattern('\A[A-Za-z_][A-Za-z0-9_]*\z')][string]$TestClass)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
  $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
  if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
  $buildOptions = '-c', 'Release', '-warnaserror', '-p:RestoreLockedMode=true', '-m:1'
  if ($TestClass) {
    & $dotnet build tests/KeepPC.Tests @buildOptions
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    & $dotnet 'tests/KeepPC.Tests/bin/Release/net11.0-windows/KeepPC.Tests.dll' --treenode-filter "/*/*/$TestClass/*" --minimum-expected-tests 1 --progress off --results-directory TestResults/focused
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    return
  }
  & (Join-Path $PSScriptRoot 'tools/generate-feature-registry.ps1') -Check
  & (Join-Path $PSScriptRoot 'tools/test-local-install.ps1')
  & (Join-Path $PSScriptRoot 'tools/test-release-plan.ps1')
  & {
    $PSNativeCommandUseErrorActionPreference = $false
    $fixture = Join-Path $PSScriptRoot 'tools/forbidden-reference.targets'
    $diagnostic = & $dotnet msbuild src/KeepPC.Core/KeepPC.Core.csproj -nologo -t:CheckKeepPCDependencies "-p:CustomAfterMicrosoftCommonTargets=$fixture" 2>&1
    if (!$LASTEXITCODE -or !($diagnostic -match 'KeepPC\.Core cannot reference .*KeepPC\.Wpf\.csproj')) {
      throw "Ожидался запрет зависимости KeepPC.Core от KeepPC.Wpf. Получено $diagnostic"
    }
  }
  & $dotnet build KeepPC.slnx @buildOptions
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
  & (Join-Path $PSScriptRoot 'tools/test-probe-reports.ps1')
  & (Join-Path $PSScriptRoot 'tools/test-probe-series.ps1')
  & $dotnet test --solution KeepPC.slnx -c Release --no-build --minimum-expected-tests 1 --no-progress
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
  $help = & $dotnet 'src/KeepPC.Cli/bin/Release/net11.0-windows/keeppc.dll' --help
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
  $commands = @($help | ForEach-Object { if ($_ -match '^  ([a-z-]+)\s') { $Matches[1] } })
  $handlers = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src/KeepPC.Cli/Program.cs') | ForEach-Object {
    if ($_ -match '^\s*case\s+"([^"]+)"\s*:') { $Matches[1] }
  })
  if (!$commands.Count -or !$handlers.Count) { throw 'Не удалось прочитать список команд KeepPC.' }
  $difference = Compare-Object $commands $handlers -CaseSensitive
  if ($difference) { throw "Проверьте обработчики команд и --help. $($difference.InputObject -join ', ')" }
  $features = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'FEATURES.md') | ForEach-Object {
    if ($_ -match '^\| `([a-z]+\.[A-Za-z0-9-]+)` \| [^|]+ \| [^|]+ \|$') { $Matches[1] }
  })
  $duplicates = $features | Group-Object -CaseSensitive | Where-Object Count -GT 1
  if ($duplicates) { throw "Повторяются коды FEATURES.md: $($duplicates.Name -join ', ')" }
  $columns = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src/KeepPC.Wpf/ViewModels/ProcessColumn.cs') | ForEach-Object {
    if ($_ -match '^\s*new\("([^"]+)",') { "column.$($Matches[1])" }
  })
  if (!$columns.Count) { throw 'Не удалось прочитать список столбцов процессов.' }
  $expected = $columns + @($commands | ForEach-Object { "cli.$_" })
  $registered = @($features | Where-Object { $_ -cmatch '^(cli|column)\.' })
  $drift = Compare-Object $expected $registered -CaseSensitive
  if ($drift) { throw "Сверьте FEATURES.md с командами и столбцами: $($drift.InputObject -join ', ')" }
  & $dotnet format KeepPC.slnx --verify-no-changes --severity warn --no-restore
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
finally {
  Pop-Location
}
