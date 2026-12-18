$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'install-local.ps1')
$root = [IO.Directory]::CreateTempSubdirectory('keeppc-publish-').FullName
$stage = Join-Path $root 'stage'
$install = Join-Path $root 'install'
$files = 'keeppc.exe', 'desktop/KeepPC.Desktop.exe'

function Assert-LocalInstallBlocked([scriptblock]$Action, [string]$Message) {
  try { & $Action }
  catch {
    if ($_.Exception.Message -notlike $Message) { throw }
    return
  }
  throw "Missing rejection: $Message"
}

function Test-LocalInstallLayout([string]$Root) {
  $source = Join-Path (Split-Path $PSScriptRoot) 'src/KeepPC.Updates'
  if (!('KeepPC.Updates.InstallationPaths' -as [type])) {
    $paths = Get-Content -Raw -LiteralPath (Join-Path $source 'InstallationPaths.cs')
    $product = Get-Content -Raw -LiteralPath (Join-Path $source 'ProductInstallation.cs')
    $constants = [regex]::Matches($product, 'const string (CliAsset|DesktopFile) = "[^"]+";').Value -join "`n"
    Add-Type -TypeDefinition @"
#nullable enable
using System;
using System.IO;
using System.Linq;
$paths
internal static class ProductInstallation
{
    $($constants -replace 'const string', 'internal const string')
    internal static bool IsProduct(string path, string name) => throw new NotSupportedException();
}
"@
  }
  $profile = Join-Path $Root 'profile'
  $target = Join-Path $Root 'Install With Spaces Ж'
  $other = Get-KeepPcLocalLayout (Join-Path $Root 'Other') $profile
  foreach ($portable in $false, $true) {
    $app = Join-Path $target 'desktop/KeepPC.Desktop.exe'
    $desktop = [IO.Directory]::CreateDirectory((Split-Path $app)).FullName
    if ($portable) { [IO.File]::WriteAllText((Join-Path $desktop 'portable'), '') }
    $expected = [KeepPC.Updates.InstallationPaths]::new($app, $profile)
    $layout = Get-KeepPcLocalLayout $target $profile
    if ($layout.Portable -ne $expected.Portable -or $layout.ManagedCli -cne $expected.Cli -or
        $layout.Guards[0] -cne [IO.Path]::Combine($expected.Update, 'components') -or
        $layout.Guards[0] -eq $other.Guards[0]) {
      throw "InstallationPaths mismatch (portable = $portable)."
    }
    if (!$portable -and (Get-KeepPcLocalCliTarget $layout) -ne (Join-Path $target 'keeppc.exe')) {
      throw 'First local install changed the legacy CLI path.'
    }
    $null = [IO.Directory]::CreateDirectory($other.Guards[0])
    [IO.File]::WriteAllText((Join-Path $other.Guards[0] 'ready.json'), '{}')
    foreach ($folder in $layout.Guards) {
      $null = [IO.Directory]::CreateDirectory($folder)
      foreach ($name in 'ready.json', 'applying.json', 'complete.json') {
        $receipt = Join-Path $folder $name
        [IO.File]::WriteAllText($receipt, '{}')
        Assert-LocalInstallBlocked { Open-KeepPcLocalGuards $layout.Guards } 'Сначала завершите встроенное обновление KeepPC.'
        if ([IO.File]::ReadAllText($receipt) -ne '{}') { throw "Receipt changed: $receipt" }
        [IO.File]::Delete($receipt)
      }
      foreach ($session in $false, $true) {
        $name = if ($session) { 'session.lock' } else { 'transaction.lock' }
        $lock = [IO.File]::Open((Join-Path $folder $name), 'OpenOrCreate', 'Read', 'Read')
        try {
          try { Open-KeepPcLocalGuards $layout.Guards -Session:$session; throw "Missing lock: $folder/$name" }
          catch { if ($_.Exception.GetBaseException() -isnot [IO.IOException]) { throw } }
        }
        finally { $lock.Dispose() }
        foreach ($held in (Open-KeepPcLocalGuards $layout.Guards -Session:$session)) { $held.Dispose() }
      }
    }
  }
  $ordinary = Get-KeepPcLocalLayout (Join-Path $Root 'Ordinary') $profile
  $cli = $ordinary.ManagedCli
  $dir = [IO.Directory]::CreateDirectory((Split-Path $cli)).FullName
  $owner = Join-Path $dir 'desktop.path'
  [IO.File]::WriteAllText($cli, 'foreign')
  foreach ($path in '', $other.App, $ordinary.App) {
    if ($path) { [IO.File]::WriteAllText($owner, $path) }
    $message = if ($path -eq $ordinary.App) { 'В файле * установлена другая программа.' } else { 'Не удалось подтвердить, что *' }
    Assert-LocalInstallBlocked { Get-KeepPcLocalCliTarget $ordinary } $message
    if ([IO.File]::ReadAllText($cli) -ne 'foreign') { throw 'Foreign CLI changed.' }
  }
  function Assert-KeepPcProduct([string]$Path, [string]$Product) {}
  if ((Get-KeepPcLocalCliTarget $ordinary) -ne $cli) { throw 'Owned CLI did not resolve to the installed path.' }

  $layoutReader = ${function:Get-KeepPcLocalLayout}
  function Get-KeepPcLocalLayout([string]$Destination) { & $layoutReader $Destination $profile }
  function Get-KeepPcStagedVersion([string]$Cli) {
    if ($Cli -ne (Join-Path $stage 'keeppc.exe')) { throw 'Version validation did not use the staged CLI.' }
    '1.2.3'
  }
  $scenario = @{ InstalledCli = $cli; CliRunning = $true; WindowOpen = $false; Launches = 0 }
  $window = [pscustomobject]@{ Id = -1; Path = $ordinary.App; MainModule = @{ FileName = $ordinary.App }; SessionId = 1 }
  $window | Add-Member ScriptMethod CloseMainWindow { $true }
  $window | Add-Member ScriptMethod WaitForExit {}
  function Get-Process {
    [CmdletBinding()]
    param([string]$Name, [int]$Id)
    if ($Name -eq 'keeppc' -and $scenario.CliRunning) { [pscustomobject]@{ Path = $scenario.InstalledCli } }
    if ($Name -eq 'KeepPC.Desktop' -and $scenario.WindowOpen) { $window }
    if ($Id -eq $PID) { @{ SessionId = 1 } }
  }
  function Save-KeepPcHistory([string]$Path) {
    if ($Path -ne $scenario.InstalledCli) { throw 'History did not use the installed CLI.' }
    $scenario.WindowOpen = $false
  }
  function Start-KeepPcWindow([string]$Path) {
    if ($Path -ne $ordinary.App) { throw 'Window path changed.' }
    if (++$scenario.Launches -eq 1) { throw 'isolated startup failure' }
  }
  $destination = Join-Path $Root 'Ordinary'
  [IO.File]::WriteAllText($cli, 'old CLI')
  $guardFolder = [IO.Directory]::CreateDirectory($ordinary.Guards[0]).FullName
  $receipt = Join-Path $guardFolder 'ready.json'
  [IO.File]::WriteAllText($receipt, '{}')
  Assert-LocalInstallBlocked { Install-KeepPcLocal $stage $destination -NoRestart } 'Сначала завершите встроенное обновление KeepPC.'
  [IO.File]::Delete($receipt)
  Assert-LocalInstallBlocked { Install-KeepPcLocal $stage $destination -NoRestart } 'Дождитесь завершения команды keeppc.*'
  $scenario.CliRunning = $false
  $scenario.WindowOpen = $true
  Assert-LocalInstallBlocked { Install-KeepPcLocal $stage $destination } 'isolated startup failure'
  if ($scenario.Launches -ne 2 -or [IO.File]::ReadAllText($cli) -ne 'old CLI' -or [IO.File]::Exists($ordinary.App)) {
    throw 'Local install did not restore files and retry startup after a failed launch.'
  }
  Install-KeepPcLocal $stage $destination -NoRestart
  if ([IO.File]::ReadAllText($cli) -ne 'new' -or [IO.File]::ReadAllText($ordinary.App) -ne 'new' -or
      [IO.File]::ReadAllText($owner) -ne $ordinary.App -or [IO.File]::Exists($ordinary.LegacyCli[-1])) {
    throw 'Local install did not update only the owned CLI and the original desktop path.'
  }
}

try {
  foreach ($dir in $stage, $install) {
    $null = [IO.Directory]::CreateDirectory((Join-Path $dir 'desktop'))
  }
  foreach ($relative in $files) {
    [IO.File]::WriteAllText((Join-Path $stage $relative), 'new')
  }
  foreach ($case in 'first', 'locked', 'launch', 'upgrade') {
    foreach ($relative in $files) {
      $path = Join-Path $install $relative
      if ($case -ne 'first') { [IO.File]::WriteAllText($path, 'old') }
    }
    $lock = $null
    if ($case -eq 'locked') { $lock = [IO.File]::Open($path, 'Open', 'Read', 'None') }
    $failed = $false
    try {
      Set-KeepPcFiles $stage $install { if ($case -eq 'launch') { throw 'test launch failure' } }
    }
    catch {
      if ($case -eq 'launch' -and $_.Exception.Message -ne 'test launch failure') { throw }
      if ($case -eq 'locked' -and $_.Exception.GetBaseException() -isnot [IO.IOException]) { throw }
      $failed = $true
    }
    finally { if ($lock) { $lock.Dispose() } }
    if ($failed -ne ($case -in 'locked', 'launch')) { throw "Unexpected result: $case" }
    $expected = if ($failed) { 'old' } else { 'new' }
    foreach ($relative in $files) {
      if ([IO.File]::ReadAllText((Join-Path $install $relative)) -ne $expected) { throw "$case failed for $relative" }
    }
    if (@(Get-ChildItem -LiteralPath $install -Recurse -File).Count -ne 2) { throw "Unexpected files: $case" }
  }
  foreach ($upgrade in $false, $true) {
    $target = Join-Path $install $files[1]
    if ($upgrade) { [IO.File]::WriteAllText($target, 'previous') }
    else { [IO.File]::Delete($target) }
    try {
      Set-KeepPcFiles $stage $install {
        [IO.File]::WriteAllText($target, 'independent')
        throw 'failed startup'
      }
      throw 'Missing conflict'
    }
    catch { if (!$_.Exception.Data['RollbackIncomplete']) { throw } }
    if ([IO.File]::ReadAllText($target) -ne 'independent') { throw 'Independent change lost' }
    if ($upgrade) {
      $backup = Get-ChildItem -LiteralPath (Split-Path $target) -Filter '*.old'
      if ([IO.File]::ReadAllText($backup.FullName) -ne 'previous') { throw 'Backup lost' }
    }
  }
  $managedCli = Join-Path $root 'external-cli/keeppc.exe'
  $null = [IO.Directory]::CreateDirectory((Split-Path $managedCli))
  [IO.File]::WriteAllText($managedCli, 'old CLI')
  Assert-LocalInstallBlocked {
    Set-KeepPcFiles $stage $install { throw 'managed launch failure' } -CliTarget $managedCli
  } 'managed launch failure'
  if ([IO.File]::ReadAllText($managedCli) -ne 'old CLI') { throw 'Managed CLI rollback failed.' }
  Set-KeepPcFiles $stage $install {} -CliTarget $managedCli
  if ([IO.File]::ReadAllText($managedCli) -ne 'new') { throw 'Staged CLI did not replace managed CLI.' }
  Test-LocalInstallLayout $root
  Write-Host 'Local install: replacement, rollback, profile and portable paths, receipts, locks and ownership passed.'
}
finally {
  if ([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
      [IO.Path]::GetFileName($root).StartsWith('keeppc-publish-')) {
    Remove-Item -LiteralPath $root -Recurse -Force
  }
}
