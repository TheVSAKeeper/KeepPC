[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$Before,
  [Parameter(Mandatory)][string]$After,
  [string]$Metric = '*'
)

$ErrorActionPreference = 'Stop'
function Read-ProbeResult([string]$Path) {
  $result = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json -AsHashtable
  if (!$result.Scenario -or !$result.Context -or !$result.Results -or $result.Status -cnotin 'passed','partial') {
    throw "Нужен result.json завершённой пробы. Проверьте файл $Path."
  }
  if ($result.Status -eq 'partial') { Write-Warning "$Path. $($result.Unavailable -join ' ')" }
  $result.Context.Timeline ??= $false
  $result.Context.RunningWindow ??= $false
  $result.Context.Narrow ??= $false
  return $result
}

function Compare-ProbeValues($Left, $Right, [string]$Prefix) {
  foreach ($name in $Left.Keys) {
    if (!$Right.Contains($name)) { continue }
    $key = "$Prefix$name"
    $a = $Left[$name]
    $b = $Right[$name]
    if ($a -is [Collections.IDictionary] -and $b -is [Collections.IDictionary]) {
      Compare-ProbeValues $a $b "$key."
    }
    elseif ($key -like $Metric -and ($a -is [long] -or $a -is [double]) -and ($b -is [long] -or $b -is [double])) {
      [pscustomobject]@{
        Metric = $key
        Before = $a
        After = $b
        ChangePercent = if ($a -ne 0) { [math]::Round(100.0 * ($b - $a) / $a, 2) }
      }
    }
  }
}

$left = Read-ProbeResult $Before
$right = Read-ProbeResult $After
if ($left.Scenario -cne $right.Scenario) { throw 'Выберите два результата одной и той же пробы.' }
foreach ($key in 'Seconds','Trace','Timeline','RunningWindow','Monitor','Narrow','Runtime','Architecture') {
  if ($left.Context[$key] -cne $right.Context[$key]) { Write-Warning "Условия запусков различаются ($key)." }
}
if ($left.Results.actions -and $right.Results.actions) {
  foreach ($key in 'Width','Height','FontSize','Dpi','RenderingTier','WarmupRounds','MeasuredRounds','Orders') {
    if ($left.Results.actions[$key] -ne $right.Results.actions[$key]) { Write-Warning "Условия показа различаются ($key)." }
  }
}
Write-Verbose "$($left.Scenario) $($left.Context.Build) / $($right.Context.Build)"
Compare-ProbeValues $left.Results $right.Results ''
