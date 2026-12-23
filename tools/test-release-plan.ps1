$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../.github/release-plan.ps1"
$null = Get-ReleaseMetadata "$PSScriptRoot/.."
$history = "$PSScriptRoot/../CHANGELOG.md"
foreach ($heading in Select-String -LiteralPath $history -Pattern '^## (\d+\.\d+\.\d+)$') {
  $null = Get-ReleaseSection -Path $history -Version $heading.Matches[0].Groups[1].Value
}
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
  $journal = "$root/CHANGELOG.md"
  "## 1.2.0`n### Сеть`n- Изменения" | Set-Content -LiteralPath $journal
  $metadata = Get-ReleaseMetadata $root
  $body = New-ReleaseBody -Repository example/app -Version $metadata.Version -Journals $metadata.Journals `
    -Downloads '[a](__REPO__/releases/download/v__VERSION__/a.zip)' -Assets a.zip -Commits 'A' -PreviousTag v1.1.0
  if ($body -match '## Changes' -or $body -notmatch '(?s)## Изменения.*### Сеть.*- Изменения.*## Статистика.*<details>.*</details>.*compare/v1.1.0\.\.\.v1.2.0') {
    throw 'Incorrect release body.'
  }
  foreach ($invalid in "## 1.1.0`n- Old", "## 1.2.0`n", "## 1.2.0`n- First`n## 1.2.0`n- Second", "## 1.2.0`n### Empty") {
    $invalid | Set-Content -LiteralPath $journal
    try { $null = Get-ReleaseMetadata $root }
    catch {
      if (!$_.Exception.Message.StartsWith($journal)) { throw }
      continue
    }
    throw "Accepted invalid changelog: $invalid"
  }
}
finally {
  $fixture.Delete($true)
}
