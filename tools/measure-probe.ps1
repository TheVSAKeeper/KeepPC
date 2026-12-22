[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$ResultFile,
  [ValidateRange(0, [int]::MaxValue)][int]$SkipSeconds = 0,
  [ValidateRange(1, [int]::MaxValue)][int]$WindowSeconds
)

$ErrorActionPreference = 'Stop'
$recording = & (Join-Path $PSScriptRoot 'read-probe-timeline.ps1') -ResultFile $ResultFile
if ($recording.Report.Status -eq 'partial') { Write-Warning ($recording.Report.Unavailable -join ' ') }
$rows = @($recording.Rows | Where-Object ElapsedSeconds -ge $SkipSeconds)
if ($rows.Count -lt 2) { throw 'После пропуска начала записи осталось меньше двух точек.' }

function Measure-ProbeField($Points, $Field) {
  $values = @(foreach ($point in $Points) { if ($null -ne $point[$Field]) { $point[$Field] } })
  if (!$values.Count) { return $null }
  $first = $values[0]
  $last = $values[-1]
  [array]::Sort($values)
  $middle = $values.Count -shr 1
  $median = if ($values.Count % 2) { $values[$middle] } else { ($values[$middle - 1] + $values[$middle]) / 2 }
  [pscustomobject]@{
    Count = $values.Count
    First = $first
    Last = $last
    Change = if ($values.Count -gt 1) { $last - $first }
    Minimum = $values[0]
    Median = $median
    Maximum = $values[-1]
  }
}

if ($WindowSeconds) {
  # One pass over both boundaries. Only use readings actually taken at those boundaries.
  $end = 1
  for ($start = 0; $start -lt $rows.Count - 1; $start++) {
    $a = $rows[$start]
    $goal = $a.ElapsedSeconds + $WindowSeconds
    if ($goal -gt $rows[-1].ElapsedSeconds) { break }
    $end = [math]::Max($start + 1, $end)
    while ($end -lt $rows.Count - 1 -and $rows[$end].ElapsedSeconds -lt $goal) { $end++ }
    if ($end -gt $start + 1 -and $goal - $rows[$end - 1].ElapsedSeconds -lt $rows[$end].ElapsedSeconds - $goal) { $end-- }
    $b = $rows[$end]
    [pscustomobject]@{
      FromSeconds = $a.ElapsedSeconds
      ToSeconds = $b.ElapsedSeconds
      Seconds = $b.ElapsedSeconds - $a.ElapsedSeconds
      Points = $end - $start + 1
      PrivateChangeBytes = $b.PrivateBytes - $a.PrivateBytes
      WorkingSetChangeBytes = $b.WorkingSetBytes - $a.WorkingSetBytes
      CommittedChangeBytes = if ($null -ne $a.CommittedBytes -and $null -ne $b.CommittedBytes) {
        $b.CommittedBytes - $a.CommittedBytes
      }
    }
  }
  if (!$start) { throw 'Запись короче выбранного интервала.' }
  return
}

$duration = $rows[-1].ElapsedSeconds - $rows[0].ElapsedSeconds
$result = [ordered]@{
  FromSeconds = $rows[0].ElapsedSeconds
  ToSeconds = $rows[-1].ElapsedSeconds
  Seconds = $duration
  Points = $rows.Count
  CpuMsPerSecond = ($rows[-1].CpuMs - $rows[0].CpuMs) / $duration
  AllocatedBytesPerSecond = ($rows[-1].AllocatedBytes - $rows[0].AllocatedBytes) / $duration
}
$metrics = 'PrivateBytes','WorkingSetBytes','ManagedBytes','CommittedBytes','PrivateMinusCommittedBytes',
           'FullObjectBytes','FullFragmentedBytes','Handles','GdiObjects','UserObjects'
foreach ($field in $metrics) { $result[$field] = Measure-ProbeField $rows $field }
[pscustomobject]$result
