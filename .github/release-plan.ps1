$lock = Get-Content "$PSScriptRoot/../src/KeepPC.Wpf/packages.lock.json" -Raw | ConvertFrom-Json -AsHashtable
$tool = @($lock.dependencies.Values | ForEach-Object { $_['KeepShell.ReleaseNotes'] })[0]
if ($tool.resolved -notmatch '^\d+\.\d+\.\d+$') { throw 'Missing release tool version.' }
$archive = "$PSScriptRoot/../packages/KeepShell.ReleaseNotes.$($tool.resolved).nupkg"
$stream = [IO.File]::OpenRead($archive)
try {
  $hash = [Convert]::ToBase64String([Security.Cryptography.SHA512]::HashData($stream))
  if ($hash -cne $tool.contentHash) { throw 'Release tool hash mismatch.' }
  $stream.Position = 0
  $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
  try {
    $module = $zip.GetEntry('tools/KeepShell.ReleaseNotes.psm1')
    $temp = [IO.Directory]::CreateTempSubdirectory('keeppc-notes-')
    try {
      $path = Join-Path $temp.FullName 'KeepShell.ReleaseNotes.psm1'
      [IO.Compression.ZipFileExtensions]::ExtractToFile($module, $path)
      Import-Module $path -Force -Scope Local
    } finally { $temp.Delete($true) }
  } finally { $zip.Dispose() }
} finally { $stream.Dispose() }

function Get-ReleaseMetadata([string]$Root) {
  $version = ([xml](Get-Content -Raw -LiteralPath "$Root/Directory.Build.props")).Project.PropertyGroup.VersionPrefix
  if ($version -isnot [string] -or $version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Invalid VersionPrefix.' }
  $journal = "$Root/CHANGELOG.md"
  $null = Get-ReleaseSection -Path $journal -Version $version
  [pscustomobject]@{ Version = $version; Journals = [ordered]@{ ru = $journal } }
}

function Test-ReleaseNeeded([string]$Version, [string[]]$Releases, [string]$TagCommit, [string]$Commit, [bool]$Force) {
  if ("v$Version" -cin $Releases) {
    if (!$Force) { return $false }
    if (!$TagCommit) { throw "Tag v$Version is missing." }
  }
  if ($TagCommit -and $TagCommit -cne $Commit) { throw "Tag v$Version belongs to another commit." }
  if (($Releases | Where-Object { $_ -cmatch '^v[0-9]+\.[0-9]+\.[0-9]+$' -and [version]$_.Substring(1) -gt [version]$Version })) {
    throw "A newer release than v$Version already exists."
  }
  return $true
}
