$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../.github/release-plan.ps1"
$null = Get-ReleaseMetadata "$PSScriptRoot/.."
foreach ($case in @(
  @('v1.0.0', '', $false, $true),
  @('v1.1.0', 'old', $false, $false),
  @('v1.1.0', 'head', $true, $true),
  @('v1.0.0', 'head', $false, $true),
  @('v1.1.0', 'old', $true, 'reject'),
  @('v1.1.0', '', $true, 'reject'),
  @('v1.2.0', '', $false, 'reject')
)) {
  $release, $tag, $force, $expected = $case
  try { $actual = Test-ReleaseNeeded '1.1.0' @($release) $tag 'head' $force }
  catch {
    if ('reject' -ne $expected -or $_.Exception.Message -notmatch '^(Tag v|A newer release)') { throw }
    continue
  }
  if ('reject' -eq $expected -or $actual -ne $expected) { throw "Unexpected release decision for $case" }
}

$fixture = [IO.Directory]::CreateTempSubdirectory('keeppc-release-')
try {
  $root = $fixture.FullName
  '<Project><PropertyGroup><VersionPrefix>1.2.0</VersionPrefix></PropertyGroup></Project>' | Set-Content -LiteralPath "$root/Directory.Build.props"
  "## 1.2.0`nИзменения" | Set-Content -LiteralPath "$root/CHANGELOG.md"
  $english = "$root/CHANGELOG.en.md"
  "## 1.2.0`nChanges" | Set-Content -LiteralPath $english
  $metadata = Get-ReleaseMetadata $root
  if ($metadata.Version -ne '1.2.0' -or $metadata.English -ne 'Changes' -or $metadata.Russian -ne 'Изменения') {
    throw 'Incorrect release metadata.'
  }
  foreach ($invalid in "## 1.1.0`nOld", "## 1.2.0`n", "## 1.2.0`nFirst`n## 1.2.0`nSecond") {
    $invalid | Set-Content -LiteralPath $english
    try { $null = Get-ReleaseMetadata $root }
    catch {
      if ($_.Exception.Message -notmatch '^(Expected one section|Empty section)') { throw }
      continue
    }
    throw "Accepted invalid changelog: $invalid"
  }
}
finally {
  $fixture.Delete($true)
}
