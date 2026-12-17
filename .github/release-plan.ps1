function Get-ReleaseMetadata([string]$Root) {
  $version = ([xml](Get-Content -Raw -LiteralPath "$Root/Directory.Build.props")).Project.PropertyGroup.VersionPrefix
  if ($version -isnot [string] -or $version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Invalid VersionPrefix.' }
  $notes = foreach ($name in 'CHANGELOG.md', 'CHANGELOG.en.md') {
    $sections = (Get-Content -Raw -LiteralPath "$Root/$name") -split '(?m)^## '
    $current = @($sections | Where-Object { ($_ -split '\r?\n', 2)[0].Trim() -eq $version })
    if ($current.Count -ne 1) { throw "Expected one section for $version in $name." }
    $body = ($current[0] -split '\r?\n', 2)[1]
    if ([string]::IsNullOrWhiteSpace($body)) { throw "Empty section in $name." }
    $body.Trim()
  }
  [pscustomobject]@{ Version = $version; Russian = $notes[0]; English = $notes[1] }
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
