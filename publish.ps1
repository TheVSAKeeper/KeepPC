param([switch]$Shortcut, [switch]$Package, [switch]$NoRestart)

$ErrorActionPreference = 'Stop'
if ($Package -and ($Shortcut -or $NoRestart)) { throw 'Параметры локальной установки несовместимы с -Package.' }
$output = if ($Package) { 'bin/package' } else { 'bin/local-publish' }
$executable = Join-Path $PSScriptRoot 'publish/desktop/KeepPC.Desktop.exe'
$null = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'bin'))
$guard = [IO.File]::Open((Join-Path $PSScriptRoot 'bin/publish.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
  Push-Location -LiteralPath $PSScriptRoot
  try {
    $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
    & $dotnet publish 'src/KeepPC.Cli/KeepPC.Cli.csproj' -p:RestoreLockedMode=true -c Release -r win-x64 -p:KeepPCNative=true -p:DebugType=none --artifacts-path bin/native -o (Join-Path $PSScriptRoot $output)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $dotnet publish 'src/KeepPC.Wpf/KeepPC.Wpf.csproj' -p:RestoreLockedMode=true -c Release -r win-x64 -p:KeepPCRelease=true -p:DebugType=none --artifacts-path bin/desktop -o (Join-Path $PSScriptRoot "$output/desktop")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  }
  finally {
    Pop-Location
  }
  if ($Package) {
    $cli = Get-Item -LiteralPath (Join-Path $PSScriptRoot "$output/keeppc.exe")
    $desktop = Get-Item -LiteralPath (Join-Path $PSScriptRoot "$output/desktop/KeepPC.Desktop.exe")
    if ($cli.VersionInfo.FileVersion -ne $desktop.VersionInfo.FileVersion) { throw 'Версии компонентов различаются.' }
    $version = ([version]$cli.VersionInfo.FileVersion).ToString(3)
    $target = Join-Path $PSScriptRoot "bin/releases/v$version"
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    $asset = "KeepPC-v$version-win-x64-portable.exe"
    $app = Copy-Item -LiteralPath $desktop.FullName -Destination (Join-Path $target $asset) -PassThru -Force
    $tool = Copy-Item -LiteralPath $cli.FullName -Destination (Join-Path $target 'keeppc.exe') -PassThru -Force
    $status = & $tool.FullName update status --json | ConvertFrom-Json
    if ($LASTEXITCODE -or $status.desktop -ne $version -or $status.cli -ne $version) { throw 'Комплект не прошёл проверку.' }
    $hash = (Get-FileHash -LiteralPath $app.FullName).Hash.ToLowerInvariant()
    $cliHash = (Get-FileHash -LiteralPath $tool.FullName).Hash.ToLowerInvariant()
    @("$hash  $asset", "$cliHash  keeppc.exe") | Set-Content -LiteralPath (Join-Path $target 'SHA256SUMS.txt') -Encoding ascii
    @{
      version = $version
      variants = @(@{ kind = 'singleFile'; arch = 'x64'; selfContained = $true; asset = $asset; sha256 = $hash; size = $app.Length })
      components = @(@{ id = 'cli'; asset = 'keeppc.exe'; version = $version; sha256 = $cliHash; size = $tool.Length })
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $target 'update-manifest.json') -Encoding utf8NoBOM
    Write-Host "Комплект сохранён в $target"
    return
  }
  . (Join-Path $PSScriptRoot 'tools/install-local.ps1')
  Install-KeepPcLocal -Stage (Join-Path $PSScriptRoot $output) -Destination (Join-Path $PSScriptRoot 'publish') -NoRestart:$NoRestart
  Write-Host "Published: $(Join-Path $PSScriptRoot 'publish/keeppc.exe')"
  Write-Host "Published: $(Join-Path $PSScriptRoot 'publish/desktop/KeepPC.Desktop.exe')"

  if ($Shortcut) {
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut((Join-Path $desktop 'KeepPC.lnk'))
    if ($link.TargetPath -and $link.TargetPath -ne $executable) {
      throw 'Ярлык KeepPC уже указывает на другую программу.'
    }
    $refreshLink = $link.TargetPath -ne $executable -or $link.WorkingDirectory -ne (Split-Path -Parent $executable) -or ($link.IconLocation -replace ', ', ',') -ne "$executable,0" -or $link.Description -ne 'Монитор ресурсов ПК'
    if ($refreshLink -and (Test-Path -LiteralPath $link.FullName)) {
      Copy-Item -LiteralPath $link.FullName -Destination "$($link.FullName).$(Get-Date -Format yyyyMMdd-HHmmssfff).bak"
    }
    $link.TargetPath = $executable
    $link.WorkingDirectory = Split-Path -Parent $executable
    $link.IconLocation = "$executable,0"
    $link.Description = 'Монитор ресурсов ПК'
    if ($refreshLink) { $link.Save() }

    $update = Join-Path $desktop 'Обновить KeepPC.cmd'
    $command = @(
      '@echo off'
      'chcp 65001 >nul'
      ('"{0}" -NoProfile -File "{1}" -Shortcut' -f (Join-Path $PSHOME 'pwsh.exe'), $PSCommandPath)
      'if errorlevel 1 (pause & exit /b 1)'
      'pause'
    )
    if (Test-Path -LiteralPath $update) {
      if (Compare-Object (Get-Content -LiteralPath $update) $command -SyncWindow 0) {
        throw 'Файл «Обновить KeepPC.cmd» уже существует и отличается от команды обновления.'
      }
    } else {
      Set-Content -LiteralPath $update -Value $command -Encoding utf8NoBOM
    }
  }
}
finally { $guard.Dispose() }
