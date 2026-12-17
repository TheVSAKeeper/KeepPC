$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
  $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
  if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
  & $dotnet restore KeepPC.slnx --locked-mode
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
  & $dotnet build KeepPC.slnx -c Release -warnaserror --no-restore
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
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
  & $dotnet format KeepPC.slnx --verify-no-changes --severity warn --no-restore
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
finally {
  Pop-Location
}
