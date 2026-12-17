param([switch]$Shortcut)

$ErrorActionPreference = 'Stop'
$executable = Join-Path $PSScriptRoot 'publish/desktop/KeepPC.Desktop.exe'
if (Get-Process -Name 'KeepPC.Desktop' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $executable }) {
  throw 'Закройте окно KeepPC и повторите обновление. История собственного сборщика при закрытии сбросится.'
}
Push-Location -LiteralPath $PSScriptRoot
try {
  $dotnet = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
  if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
  & $dotnet publish 'src/KeepPC.Cli/KeepPC.Cli.csproj' -p:RestoreLockedMode=true -c Release -r win-x64 --self-contained false -o (Join-Path $PSScriptRoot 'publish')
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  & $dotnet publish 'src/KeepPC.Wpf/KeepPC.Wpf.csproj' -p:RestoreLockedMode=true -c Release -r win-x64 -p:KeepPCRelease=true -p:DebugType=none --artifacts-path bin/desktop -o (Join-Path $PSScriptRoot 'publish/desktop')
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
  Pop-Location
}
Write-Host "Published: $(Join-Path $PSScriptRoot 'publish/keeppc.exe')"
Write-Host "Published: $(Join-Path $PSScriptRoot 'publish/desktop/KeepPC.Desktop.exe')"

if ($Shortcut) {
  $desktop = [Environment]::GetFolderPath('DesktopDirectory')
  $shell = New-Object -ComObject WScript.Shell
  $link = $shell.CreateShortcut((Join-Path $desktop 'KeepPC.lnk'))
  if ($link.TargetPath -and $link.TargetPath -ne $executable) {
    throw 'Ярлык KeepPC уже указывает на другую программу.'
  }
  $link.TargetPath = $executable
  $link.WorkingDirectory = Split-Path -Parent $executable
  $link.IconLocation = "$executable,0"
  $link.Description = 'Монитор ресурсов ПК'
  $link.Save()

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
