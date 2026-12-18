[CmdletBinding()]
param([switch] $Check)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'feature-catalog.json'
$target = Join-Path $root 'FEATURES.md'
$catalog = Get-Content -LiteralPath $source -Raw -Encoding utf8 | ConvertFrom-Json
$releases = @(Get-Content -LiteralPath (Join-Path $root 'CHANGELOG.md') -Encoding utf8 | ForEach-Object {
  if ($_ -cmatch '^## (\d+\.\d+\.\d+)$') { $Matches[1] }
})
if ($catalog.latestRelease -cnotin $releases) {
  throw "В CHANGELOG.md нет выпуска $($catalog.latestRelease) из feature-catalog.json."
}

$ids = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$lines = [System.Collections.Generic.List[string]]::new()
$lines.AddRange([string[]]@('# Реестр возможностей KeepPC', '',
  'Источник реестра и страницы «Возможности» – [feature-catalog.json](feature-catalog.json). После правок запусти `./tools/generate-feature-registry.ps1`.', ''))
foreach ($line in $catalog.preamble) { $lines.Add($line) }
$lines.Add('')
foreach ($group in $catalog.registry) {
  $lines.Add($group.heading)
  $lines.Add('')
  foreach ($line in $group.intro) { $lines.Add($line) }
  if ($group.intro.Count -and $group.entries.Count) { $lines.Add('') }
  if ($group.entries.Count) {
    $lines.Add('| Код | Возможность | Доступность |')
    $lines.Add('| --- | --- | --- |')
  }
  foreach ($entry in $group.entries) {
    if ($entry.id -cnotmatch '^[a-z]+\.[A-Za-z0-9-]+$' -or !$ids.Add($entry.id)) {
      throw "Некорректный или повторяющийся код: $($entry.id)"
    }
    if ($entry.description -notmatch '\S' -or $entry.description -match '[|\r\n]' -or
        ($entry.availability -cne 'В разработке' -and $entry.availability -cnotin $releases)) {
      throw "Проверь описание и доступность: $($entry.id)"
    }
    if ($entry.release -and ($entry.release.version -cnotin $releases -or $entry.release.kind -cnotin @('new', 'updated'))) {
      throw "Проверь данные о выпуске: $($entry.id)"
    }
    $lines.Add(('| `{0}` | {1} | {2} |' -f $entry.id, $entry.description, $entry.availability))
  }
  $lines.Add('')
}
$categoryIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$cardIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($category in $catalog.categories) {
  if (!$categoryIds.Add($category.id) -or !$category.cards.Count) {
    throw "Проверь код и карточки категории $($category.id)."
  }
  foreach ($card in $category.cards) {
    if (!$cardIds.Add($card.id) -or !$card.title -or !$card.summary -or !$card.usage -or !$card.limits -or !$card.refs.Count) {
      throw "Проверь код, инструкцию, ограничения и ссылки карточки $($card.id)."
    }
    foreach ($id in $card.refs) {
      if (!$ids.Contains($id)) { throw "Карточка $($card.id) ссылается на неизвестный код $id." }
    }
    foreach ($example in $card.commands) {
      $command = ($example -split '\s+', 2)[0]
      if ($command -cne '--help' -and !$ids.Contains("cli.$command")) {
        throw "Карточка $($card.id) содержит неизвестную команду $command."
      }
    }
  }
}
if ($catalog.try.Count -lt 2 -or ($catalog.try | Select-Object -Unique).Count -ne $catalog.try.Count) {
  throw 'Укажи разные карточки для блока «Попробуйте».'
}
foreach ($id in $catalog.try) {
  if (!$cardIds.Contains($id)) { throw "В блоке «Попробуйте» нет карточки $id." }
}
$generated = $lines -join "`n"
if ($Check) {
  $actual = (Get-Content -LiteralPath $target -Raw -Encoding utf8) -replace "`r`n", "`n"
  if ($actual -cne $generated) {
    throw 'FEATURES.md расходится с feature-catalog.json. Запусти ./tools/generate-feature-registry.ps1.'
  }
} else {
  Set-Content -LiteralPath $target -Value $generated -Encoding utf8 -NoNewline
}
