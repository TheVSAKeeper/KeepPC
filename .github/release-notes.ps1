[CmdletBinding()]
param([string]$Repository = 'TheVSAKeeper/KeepPC')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Invalid repository name.' }
$version = ([xml](Get-Content -Raw -LiteralPath "$root/Directory.Build.props")).Project.PropertyGroup.VersionPrefix
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid VersionPrefix.' }
$tag = "v$version"
$folder = "$root/bin/releases/$tag"
$asset = "KeepPC-$tag-win-x64-portable.exe"
$manifest = Get-Content -Raw -LiteralPath "$folder/update-manifest.json" | ConvertFrom-Json
$sums = Get-Content -LiteralPath "$folder/SHA256SUMS.txt"
if ($manifest.version -ne $version -or $manifest.variants.Count -ne 1 -or
    $manifest.components.Count -ne 1 -or $manifest.components[0].version -ne $version -or
    $manifest.variants[0].asset -cne $asset -or $manifest.components[0].asset -cne 'keeppc.exe' -or
    $manifest.variants[0].arch -ne 'x64' -or !$manifest.variants[0].selfContained) {
  throw "Incorrect manifest for $tag."
}
foreach ($item in @($manifest.variants[0], $manifest.components[0])) {
  $file = Get-Item -LiteralPath (Join-Path $folder $item.asset)
  $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
  if ($item.sha256 -ne $hash -or "$hash  $($item.asset)" -notin $sums -or
      $item.size -ne $file.Length -or ([version]$file.VersionInfo.FileVersion).ToString(3) -ne $version) {
    throw "Invalid release file $($file.Name)."
  }
}

function Get-ReleaseSection([string]$Path) {
  $sections = (Get-Content -Raw -LiteralPath $Path) -split '(?m)^## '
  $matchesForVersion = @($sections | Where-Object { ($_ -split '\r?\n', 2)[0].Trim() -eq $version })
  if ($matchesForVersion.Count -ne 1) { throw "Expected one section for $version in $Path." }
  $body = ($matchesForVersion[0] -split '\r?\n', 2)[1]
  if ([string]::IsNullOrWhiteSpace($body)) { throw "Empty section in $Path." }
  return $body.Trim()
}

$url = "https://github.com/$Repository"
$template = Get-Content -Raw -LiteralPath "$PSScriptRoot/release-body.md"
$downloads = $template.Replace('__VERSION__', $version).Replace('__SLUG__', $Repository).Replace('__REPO__', $url)
$tags = git -C $root tag --merged HEAD --sort=-version:refname
if ($LASTEXITCODE) { throw 'Cannot list tags.' }
$previous = $tags | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' -and [version]$_.Substring(1) -lt [version]$version } | Select-Object -First 1
$range = if ($previous) { "$previous..HEAD" } else { 'HEAD' }
$subjects = @(git -C $root log --no-merges --format=%s $range)
if ($LASTEXITCODE) { throw 'Cannot read commits.' }
$commits = @($subjects | ForEach-Object { '- ' + [Net.WebUtility]::HtmlEncode($_) })
$body = @(
  $downloads.Trim()
  '## Изменения'
  (Get-ReleaseSection "$root/CHANGELOG.md")
  '## Changes'
  (Get-ReleaseSection "$root/CHANGELOG.en.md")
  '## Технические изменения'
  "<details><summary>Коммиты ($($commits.Count))</summary>"
  ($commits -join [Environment]::NewLine)
  '</details>'
  if ($previous) { "[Полный список изменений]($url/compare/$previous...$tag)" }
)
$body -join ([Environment]::NewLine * 2) | Set-Content -LiteralPath "$root/bin/release-body.md" -Encoding utf8NoBOM
Write-Output "$root/bin/release-body.md"
