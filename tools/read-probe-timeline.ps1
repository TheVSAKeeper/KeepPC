[CmdletBinding()]
param([Parameter(Mandatory)][string]$ResultFile)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $ResultFile
$report = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -AsHashtable
if (!$report.Context.Timeline -or $report.Status -cnotin 'passed','partial') {
  throw 'Выберите result.json завершённой пробы с ключом -Timeline.'
}
$inputPath = Join-Path $file.DirectoryName 'timeline.jsonl'
$rows = @(Get-Content -LiteralPath $inputPath | ConvertFrom-Json -AsHashtable)
if ($rows.Count -lt 2 -or $rows.Count -ne $report.Results.timeline.Points) { throw 'Запись точек неполная.' }
$fields = 'ElapsedSeconds','CpuMs','AllocatedBytes','WorkingSetBytes','PrivateBytes','ManagedBytes','Handles'
$previous = $null
$lastFull = $null
$observed = 0
foreach ($row in $rows) {
  # Derived values always come from validated counters, including when reading older recordings.
  $row.FullObjectBytes = $null
  $row.FullFragmentedBytes = $null
  $row.PrivateMinusCommittedBytes = $null
  foreach ($field in $fields) {
    $value = $row[$field]
    if (($value -isnot [long] -and $value -isnot [double]) -or ![double]::IsFinite($value) -or $value -lt 0) {
      throw "Нет показания $field."
    }
  }
  if ($previous -and ($row.ElapsedSeconds -le $previous.ElapsedSeconds -or
      $row.CpuMs -lt $previous.CpuMs -or $row.AllocatedBytes -lt $previous.AllocatedBytes)) {
    throw 'Нарушена последовательность точек.'
  }
  foreach ($field in 'CommittedBytes','GdiObjects','UserObjects') {
    $value = $row[$field]
    if ($null -ne $value -and ($value -isnot [long] -or $value -lt 0)) { throw "Неверное показание $field." }
  }
  $full = $row.FullCollection
  if ($null -ne $full) {
    foreach ($field in 'Index','HeapBytes','FragmentedBytes','ObjectBytes') {
      if ($full[$field] -isnot [long] -or $full[$field] -lt 0) { throw "Неверное показание FullCollection.$field." }
    }
    if ($full.HeapBytes -ne ($full.FragmentedBytes + $full.ObjectBytes) -or
        ($lastFull -and ($full.Index -lt $lastFull.Index -or ($full.Index -eq $lastFull.Index -and
          ($full.HeapBytes -ne $lastFull.HeapBytes -or $full.ObjectBytes -ne $lastFull.ObjectBytes))))) {
      throw 'Противоречивые данные о полной сборке мусора.'
    }
    if (!$lastFull -or $full.Index -ne $lastFull.Index) {
      $row.FullObjectBytes = $full.ObjectBytes
      $row.FullFragmentedBytes = $full.FragmentedBytes
      $observed++
    }
    $lastFull = $full
  }
  if ($null -ne $row.CommittedBytes) { $row.PrivateMinusCommittedBytes = $row.PrivateBytes - $row.CommittedBytes }
  $previous = $row
}
if ($null -ne $report.Results.timeline.ObservedFullCollections -and
    $report.Results.timeline.ObservedFullCollections -ne $observed) {
  throw 'Число полных сборок не совпадает с отчётом.'
}
[pscustomobject]@{ Report = $report; Directory = $file.DirectoryName; Rows = $rows }
