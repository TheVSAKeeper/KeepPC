$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'install-local.ps1')
$root = [IO.Directory]::CreateTempSubdirectory('keeppc-publish-').FullName
$stage = Join-Path $root 'stage'
$install = Join-Path $root 'install'
$files = 'keeppc.exe', 'desktop/KeepPC.Desktop.exe'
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
  Write-Host 'Local install: first install, locked file, failed startup and replacement passed.'
}
finally {
  if ([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
      [IO.Path]::GetFileName($root).StartsWith('keeppc-publish-')) {
    Remove-Item -LiteralPath $root -Recurse -Force
  }
}
