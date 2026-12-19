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

function Test-LocalInstallElevation([string]$Root) {
  $actual = Get-KeepPcProcessIdentity $PID
  if (!$actual -or $actual.Path -ne [Environment]::ProcessPath -or $null -eq $actual.Elevated) {
    throw 'Failed to read the current image and token with limited process rights.'
  }
  $script = Join-Path $Root 'Install With Spaces Ж/publish.ps1'
  $app = Join-Path $Root 'Install With Spaces Ж/publish/desktop/KeepPC.Desktop.exe'
  $other = Join-Path $Root 'Other/desktop/KeepPC.Desktop.exe'
  $desktop = [pscustomobject]@{ Id = -1; Path = $null; SessionId = 1 }
  $probe = @{ Path = $app; Elevated = $true }
  $isAdmin = $false
  function Test-KeepPcAdministrator { $isAdmin }
  function Get-Process {
    [CmdletBinding()]
    param([string]$Name, [int]$Id)
    if ($Name -eq 'KeepPC.Desktop') { $desktop }
    if ($Id -eq $PID) { @{ SessionId = 1 } }
  }
  function Get-KeepPcProcessIdentity([int]$ProcessId) {
    if ($ProcessId -ne $desktop.Id) { throw 'Unexpected process.' }
    $probe
  }
  if (!(Test-KeepPcPublishElevation $app) -or (Test-KeepPcPublishElevation $other)) {
    throw 'Elevation must be scoped to the matching executable even when Get-Process returns no path.'
  }
  $desktop.SessionId = 2
  if (Test-KeepPcPublishElevation $app) { throw 'Unexpected elevation for another session.' }
  $desktop.SessionId = 1
  $probe.Elevated = $false
  if (Test-KeepPcPublishElevation $app) { throw 'Unexpected elevation for an ordinary window.' }
  $probe.Elevated = $true
  $sid = Get-KeepPcUserSid
  Assert-LocalInstallBlocked { Assert-KeepPcElevationUser $sid } 'Для обновления подтвердите права*'
  $isAdmin = $true
  if (Test-KeepPcPublishElevation $app) { throw 'Repeated elevation.' }
  Assert-KeepPcElevationUser $sid
  Assert-LocalInstallBlocked { Assert-KeepPcElevationUser 'S-1-0-0' } 'Для обновления подтвердите права*'
  $probe = $null
  if (Get-KeepPcLocalProcess $app) { throw 'A missing image was matched by name alone.' }
  foreach ($switches in @{}, @{ Shortcut = $true }, @{ NoRestart = $true }, @{ Shortcut = $true; NoRestart = $true }) {
    $request = New-KeepPcPublishRequest $script @switches
    $expected = @('-NoProfile', '-File', $script, '-ElevationUser', $sid)
    if ($switches.Shortcut) { $expected += '-Shortcut' }
    if ($switches.NoRestart) { $expected += '-NoRestart' }
    if ($request.Verb -ne 'runas' -or !$request.UseShellExecute -or $request.FileName -ne (Join-Path $PSHOME 'pwsh.exe') -or
        $request.WorkingDirectory -ne (Split-Path $script) -or (Compare-Object @($request.ArgumentList) $expected -SyncWindow 0)) {
      throw 'Incorrect elevated publish invocation.'
    }
  }
  Assert-LocalInstallBlocked {
    Invoke-KeepPcPublishRequest $request { throw [ComponentModel.Win32Exception]::new(1223) }
  } 'Запрос прав отменён.*'
  Assert-LocalInstallBlocked {
    Invoke-KeepPcPublishRequest $request { throw [ComponentModel.Win32Exception]::new(5) }
  } ([ComponentModel.Win32Exception]::new(5).Message)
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
          catch {
            $message = if ($session) { 'Сеанс KeepPC ещё активен.*' } else { 'Уже идёт обновление KeepPC.*' }
            if ($_.Exception.Message -notlike $message -or $_.Exception.GetBaseException() -isnot [IO.IOException]) { throw }
          }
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
  $window = [pscustomobject]@{ Id = -1; Path = $null; MainModule = @{ FileName = $ordinary.App }; SessionId = 1 }
  $window | Add-Member ScriptMethod CloseMainWindow { $true }
  $window | Add-Member ScriptMethod WaitForExit {}
  function Get-Process {
    [CmdletBinding()]
    param([string]$Name, [int]$Id)
    if ($Name -eq 'keeppc' -and $scenario.CliRunning) { [pscustomobject]@{ Id = -2; Path = $null } }
    if ($Name -eq 'KeepPC.Desktop' -and $scenario.WindowOpen) { $window }
    if ($Id -eq $PID) { @{ SessionId = 1 } }
  }
  function Get-KeepPcProcessIdentity([int]$ProcessId) {
    if ($ProcessId -eq -1) { @{ Path = $ordinary.App } }
    if ($ProcessId -eq -2) { @{ Path = $scenario.InstalledCli } }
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
  $window.MainModule.FileName = $null
  Assert-LocalInstallBlocked { Install-KeepPcLocal $stage $destination } 'Не удалось проверить открытое окно KeepPC.*'
  if (!$scenario.WindowOpen -or [IO.File]::ReadAllText($cli) -ne 'old CLI') { throw 'Unverified window was closed or updated.' }
  $window.MainModule.FileName = $ordinary.App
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
  Test-LocalInstallElevation $root
  Test-LocalInstallLayout $root
  Write-Host 'Local install: replacement, rollback, profile and portable paths, receipts, locks and ownership passed.'
}
finally {
  if ([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
      [IO.Path]::GetFileName($root).StartsWith('keeppc-publish-')) {
    Remove-Item -LiteralPath $root -Recurse -Force
  }
}
