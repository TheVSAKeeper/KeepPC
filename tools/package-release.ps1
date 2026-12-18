param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference = 'Stop'
$cli = Get-Item -LiteralPath "$Source/keeppc.exe"
$version = ([version]$cli.VersionInfo.FileVersion).ToString(3)
$target = Join-Path $PSScriptRoot "../bin/releases/v$version"
$null = [IO.Directory]::CreateDirectory($target)
$stem = "KeepPC-v$version-win-x64"
function Get-Asset([string]$Name) {
  $file = Get-Item -LiteralPath "$target/$Name"
  @{ asset = $Name; sha256 = (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant(); size = $file.Length }
}
Copy-Item -LiteralPath $cli.FullName -Destination "$target/keeppc.exe" -Force
$component = (Get-Asset 'keeppc.exe') + @{ id = 'cli'; version = $version }
$variants = foreach ($portable in $true, $false) {
  $dir = if ($portable) { 'desktop' } else { 'framework' }
  $name = if ($portable) { "$stem-portable-update.zip" } else { "$stem-update.zip" }
  $desktop = Get-Item -LiteralPath "$Source/$dir/KeepPC.Desktop.exe"
  if ($desktop.VersionInfo.FileVersion -ne $cli.VersionInfo.FileVersion -or
      ($desktop.VersionInfo.FileDescription -eq 'KeepPC Desktop (.NET 11)') -eq $portable) { throw "Incorrect desktop build: $dir" }
  if (!$portable) { Copy-Item -LiteralPath $desktop.FullName -Destination "$target/$stem.exe" -Force }
  $temporary = Join-Path $target ([IO.Path]::GetRandomFileName())
  $archive = [IO.Compression.ZipFile]::Open($temporary, 'Create')
  try {
    foreach ($item in $desktop, $cli) {
      $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $item.FullName, $item.Name, 'Fastest')
    }
  } finally { $archive.Dispose() }
  [IO.File]::Move($temporary, "$target/$name", $true)
  $download = if ($portable) { "$stem-portable.zip" } else { "$stem.zip" }
  $archive = [IO.Compression.ZipFile]::Open($temporary, 'Create')
  try {
    $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $desktop.FullName, 'KeepPC.exe', 'Fastest')
    if ($portable) {
      $null = $archive.CreateEntry('portable')
      $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $cli.FullName, 'cli/keeppc.exe', 'Fastest')
    }
  } finally { $archive.Dispose() }
  [IO.File]::Move($temporary, "$target/$download", $true)
  (Get-Asset $name) + @{ kind = 'directory'; arch = 'x64'; selfContained = $portable; runtimeMajor = 11 }
}
$single = Get-Asset "$stem.exe"
$variants + $single + $component + (Get-Asset "$stem-portable.zip") + (Get-Asset "$stem.zip") | ForEach-Object { "$($_.sha256)  $($_.asset)" } |
  Set-Content -LiteralPath "$target/SHA256SUMS.txt" -Encoding ascii
@{ version = $version; variants = $variants; components = @($component); installer = $single } |
  ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$target/update-manifest.json" -Encoding utf8NoBOM
Write-Host "Комплект сохранён в $target"
