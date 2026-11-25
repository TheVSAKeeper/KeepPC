$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
dotnet publish (Join-Path $root 'src/KeepPC.Cli/KeepPC.Cli.csproj') -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o (Join-Path $root 'publish')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Published: $(Join-Path $root 'publish/keeppc.exe')"
