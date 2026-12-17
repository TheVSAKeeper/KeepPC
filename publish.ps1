$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
  $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
  if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
  & $dotnet publish 'src/KeepPC.Cli/KeepPC.Cli.csproj' -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o (Join-Path $PSScriptRoot 'publish')
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
  Pop-Location
}
Write-Host "Published: $(Join-Path $PSScriptRoot 'publish/keeppc.exe')"
