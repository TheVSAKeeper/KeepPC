[CmdletBinding()]
param([string]$Repository = 'TheVSAKeeper/KeepPC')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Invalid repository name.' }
. "$PSScriptRoot/release-plan.ps1"
$metadata = Get-ReleaseMetadata $root
$version = $metadata.Version
$tag = "v$version"
$folder = "$root/bin/releases/$tag"
$stem = "KeepPC-$tag-win-x64"
$manifest = Get-Content -Raw -LiteralPath "$folder/update-manifest.json" | ConvertFrom-Json
$sums = Get-Content -LiteralPath "$folder/SHA256SUMS.txt"
if ($manifest.version -ne $version -or $manifest.variants.Count -ne 2 -or
    $manifest.components.Count -ne 1 -or $manifest.components[0].version -ne $version -or
    $manifest.components[0].asset -cne 'keeppc.exe' -or $manifest.components[0].id -cne 'cli' -or
    $manifest.installer.asset -cne "$stem.exe" -or $sums.Count -ne 6) {
  throw "Incorrect manifest for $tag."
}
foreach ($portable in $true, $false) {
  $variant = @($manifest.variants | Where-Object { $_.selfContained -is [bool] -and $_.selfContained -eq $portable })
  $name = if ($portable) { "$stem-portable-update.zip" } else { "$stem-update.zip" }
  $download = if ($portable) { "$stem-portable.zip" } else { "$stem.zip" }
  $hash = (Get-FileHash -LiteralPath "$folder/$download").Hash
  if ("$hash  $download" -notin $sums) { throw "Invalid checksum: $download" }
  $zip = [IO.Compression.ZipFile]::OpenRead("$folder/$download")
  try {
    $expected = if ($portable) { 'KeepPC.exe', 'portable', 'cli/keeppc.exe' } else { 'KeepPC.exe' }
    if (Compare-Object @($expected) @($zip.Entries.FullName) -CaseSensitive) { throw "Invalid layout: $download" }
  } finally { $zip.Dispose() }
  if ($variant.Count -ne 1 -or $variant[0].asset -cne $name -or $variant[0].arch -cne 'x64' -or
      $variant[0].kind -ne 'directory' -or $variant[0].runtimeMajor -ne 11) { throw "Invalid variant: $name" }
}
foreach ($item in ($manifest.variants + $manifest.components + $manifest.installer)) {
  $file = Get-Item -LiteralPath (Join-Path $folder $item.asset)
  $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
  if ($item.sha256 -ne $hash -or "$hash  $($item.asset)" -notin $sums -or $item.size -ne $file.Length) {
    throw "Invalid release file $($file.Name)."
  }
  if ($file.Extension -eq '.exe' -and ([version]$file.VersionInfo.FileVersion).ToString(3) -ne $version) {
    throw "Invalid version for $($file.Name)."
  }
}
foreach ($variant in $manifest.variants) {
  $temp = [IO.Directory]::CreateTempSubdirectory('keeppc-verify-')
  try {
    $archive = [IO.Compression.ZipFile]::OpenRead("$folder/$($variant.asset)")
    try {
      if ($archive.Entries.Count -ne 2) { throw 'Expected two components.' }
      foreach ($name in 'KeepPC.Desktop.exe', 'keeppc.exe') {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($name), "$($temp.FullName)/$name")
      }
    } finally { $archive.Dispose() }
    $cli = "$($temp.FullName)/keeppc.exe"
    if ((Get-FileHash -LiteralPath $cli).Hash -ne $manifest.components[0].sha256) { throw 'Wrong CLI in ZIP.' }
    $desktop = Get-Item -LiteralPath "$($temp.FullName)/KeepPC.Desktop.exe"
    if (($desktop.VersionInfo.FileDescription -eq 'KeepPC Desktop (.NET 11)') -eq $variant.selfContained) { throw 'Wrong runtime.' }
    if (!$variant.selfContained -and (Get-FileHash -LiteralPath $desktop.FullName).Hash -ne $manifest.installer.sha256) { throw 'Wrong desktop in ZIP.' }
    $status = & $cli update status --json | ConvertFrom-Json
    if ($LASTEXITCODE -or $status.desktop -ne $version -or $status.cli -ne $version) { throw 'Incompatible components.' }
  } finally { $temp.Delete($true) }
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
$commits = @($subjects | Where-Object { $_ -ne "Версия $version" } | ForEach-Object { '- ' + [Net.WebUtility]::HtmlEncode($_) })
$body = @(
  $downloads.Trim()
  '## Изменения'
  $metadata.Russian
  '## Changes'
  $metadata.English
  '## Технические изменения'
  "<details><summary>Коммиты ($($commits.Count))</summary>"
  ($commits -join [Environment]::NewLine)
  '</details>'
  if ($previous) { "[Полный список изменений]($url/compare/$previous...$tag)" }
)
$body -join ([Environment]::NewLine * 2) | Set-Content -LiteralPath "$root/bin/release-body.md" -Encoding utf8NoBOM
Write-Output "$root/bin/release-body.md"
