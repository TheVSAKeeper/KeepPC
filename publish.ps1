$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
  $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
  if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
  & $dotnet publish 'src/KeepPC.Cli/KeepPC.Cli.csproj' -p:RestoreLockedMode=true -c Release -r win-x64 --self-contained false -o (Join-Path $PSScriptRoot 'publish')
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  & $dotnet publish 'src/KeepPC.Wpf/KeepPC.Wpf.csproj' -p:RestoreLockedMode=true -c Release -r win-x64 --self-contained false -o (Join-Path $PSScriptRoot 'publish/desktop')
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
  Pop-Location
}
Write-Host "Published: $(Join-Path $PSScriptRoot 'publish/keeppc.exe')"
Write-Host "Published: $(Join-Path $PSScriptRoot 'publish/desktop/KeepPC.Desktop.exe')"
