$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
  $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
  if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
  & $dotnet build KeepPC.slnx -c Release -warnaserror
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
  & $dotnet test --solution KeepPC.slnx -c Release --no-build --minimum-expected-tests 1 --no-progress
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
  & $dotnet format KeepPC.slnx --verify-no-changes --severity warn --no-restore
  if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
finally {
  Pop-Location
}
