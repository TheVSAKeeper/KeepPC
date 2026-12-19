param([switch]$Shortcut, [switch]$Package, [switch]$NoRestart, [string]$ElevationUser)

$ErrorActionPreference = 'Stop'
if ($Package -and ($Shortcut -or $NoRestart)) { throw 'Параметры локальной установки несовместимы с -Package.' }
$output = if ($Package) { 'bin/package' } else { 'bin/local-publish' }
$executable = Join-Path $PSScriptRoot 'publish/desktop/KeepPC.Desktop.exe'
if (!$Package) {
  . (Join-Path $PSScriptRoot 'tools/install-local.ps1')
  if ($ElevationUser) {
    Assert-KeepPcElevationUser $ElevationUser
  } elseif (Test-KeepPcPublishElevation $executable) {
    $request = New-KeepPcPublishRequest $PSCommandPath -Shortcut:$Shortcut -NoRestart:$NoRestart
    try { Invoke-KeepPcPublishRequest $request }
    catch {
      [Console]::Error.WriteLine($_.Exception.Message)
      exit 1
    }
    return
  }
}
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
    if ($Package) {
      $cli = Join-Path $PSScriptRoot "$output/keeppc.exe"
      $artifacts = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'bin/desktop-framework'))
      $embedded = Join-Path $artifacts.FullName 'keeppc.exe.br'
      $source = [IO.File]::OpenRead($cli)
      try {
        $target = [IO.File]::Create($embedded)
        try {
          $compressor = [IO.Compression.BrotliStream]::new($target, [IO.Compression.CompressionLevel]::SmallestSize)
          try { $source.CopyTo($compressor) } finally { $compressor.Dispose() }
        } finally { $target.Dispose() }
      } finally { $source.Dispose() }
      & $dotnet publish 'src/KeepPC.Wpf/KeepPC.Wpf.csproj' -p:RestoreLockedMode=true -c Release -r win-x64 -p:KeepPCRelease=true "-p:KeepPCEmbeddedCli=$embedded" -p:DebugType=none --artifacts-path bin/desktop-framework -o (Join-Path $PSScriptRoot "$output/framework")
      if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
  }
  finally {
    Pop-Location
  }
  if ($Package) {
    & (Join-Path $PSScriptRoot 'tools/package-release.ps1') -Source (Join-Path $PSScriptRoot $output)
    return
  }
  Install-KeepPcLocal -Stage (Join-Path $PSScriptRoot $output) -Destination (Join-Path $PSScriptRoot 'publish') -NoRestart:$NoRestart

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
