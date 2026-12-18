function Save-KeepPcHistory([string]$Cli) {
  $folder = Join-Path $env:LOCALAPPDATA 'KeepPC/backups'
  $null = [IO.Directory]::CreateDirectory($folder)
  $path = Join-Path $folder "history-$(Get-Date -Format yyyyMMdd-HHmmssfff).json"
  $temporary = "$path.$([guid]::NewGuid().ToString('N')).tmp"
  try {
    & $Cli history --json > $temporary
    if ($LASTEXITCODE) {
      throw 'Не удалось прочитать историю. Запустите обновление с теми же правами, с которыми открыто окно KeepPC.'
    }
    $report = Get-Content -Raw -LiteralPath $temporary | ConvertFrom-Json
    if (!$report.SessionId -or !$report.Samples.Count -or $report.Samples[-1].Sequence -ne $report.LastSequence) {
      throw 'Нет полного замера. Дождитесь появления данных и повторите обновление.'
    }
    [IO.File]::Move($temporary, $path)
  }
  finally { [IO.File]::Delete($temporary) }
  Write-Host "История сохранена ($($report.Samples.Count) замеров): $path"
}

function Start-KeepPcWindow([string]$Path) {
  $process = Start-Process -FilePath $Path -WorkingDirectory (Split-Path -Parent $Path) -WindowStyle Normal -PassThru
  try {
    while (!$process.WaitForExit(200)) {
      $process.Refresh()
      if ($process.MainWindowHandle -ne 0 -and $process.MainWindowTitle -like 'KeepPC*') {
        Write-Host "Окно KeepPC запущено (PID $($process.Id))."
        return
      }
    }
    throw "KeepPC завершился до открытия окна. Код выхода $($process.ExitCode)."
  }
  finally { $process.Dispose() }
}

function Set-KeepPcFiles([string]$Stage, [string]$Destination, [scriptblock]$AfterInstall, [scriptblock]$BeforeRollback = {}) {
  $changes = [Collections.Generic.Stack[object]]::new()
  $stamp = [guid]::NewGuid().ToString('N')
  try {
    foreach ($relative in 'keeppc.exe', 'desktop/KeepPC.Desktop.exe') {
      $source = Join-Path $Stage $relative
      $target = Join-Path $Destination $relative
      $previous = "$target.$stamp.old"
      $temporary = "$target.$stamp.new"
      try {
        [IO.File]::Copy($source, $temporary)
        $hash = (Get-FileHash -LiteralPath $temporary -ErrorAction Stop).Hash
        if ([IO.File]::Exists($target)) {
          [IO.File]::Replace($temporary, $target, $previous)
        } else {
          [IO.File]::Move($temporary, $target)
          $previous = $null
        }
        $changes.Push(@{ Target = $target; Previous = $previous; Hash = $hash })
      }
      finally { [IO.File]::Delete($temporary) }
    }
    & $AfterInstall
  }
  catch {
    $failure = $_
    $locks = @()
    try {
      $locks = @(& $BeforeRollback)
      $conflicts = @()
      foreach ($change in $changes) {
        # Capture first. A writer racing restoration cannot be overwritten by Move.
        $captured = "$($change.Target).$stamp.rollback"
        [IO.File]::Move($change.Target, $captured)
        try {
          if ((Get-FileHash -LiteralPath $captured -ErrorAction Stop).Hash -ne $change.Hash) {
            [IO.File]::Move($captured, $change.Target)
            $conflicts += $change.Target
            continue
          }
          if ($change.Previous) { [IO.File]::Move($change.Previous, $change.Target) }
        }
        catch {
          [IO.File]::Move($captured, $change.Target)
          throw
        }
        [IO.File]::Delete($captured)
      }
      if ($conflicts) { throw "Файлы изменены другим участником: $conflicts" }
    }
    catch {
      $errorInfo = [InvalidOperationException]::new(
        "Откат не завершён в $Destination. Проверьте файлы *.$stamp.*. $($_.Exception.Message)", $failure.Exception)
      $errorInfo.Data['RollbackIncomplete'] = $true
      throw $errorInfo
    }
    finally { foreach ($held in $locks) { $held.Dispose() } }
    throw
  }
  foreach ($change in $changes) {
    if ($change.Previous) { Remove-Item -LiteralPath $change.Previous -ErrorAction Continue }
  }
}

function Install-KeepPcLocal([string]$Stage, [string]$Destination, [switch]$NoRestart) {
  $cli = Join-Path $Stage 'keeppc.exe'
  $app = Join-Path $Destination 'desktop/KeepPC.Desktop.exe'
  $status = & $cli update status --json | ConvertFrom-Json
  if ($LASTEXITCODE -or !$status.cli -or $status.cli -ne $status.desktop) {
    throw 'Не удалось проверить версии собранных компонентов.'
  }
  Write-Host "Собраны и проверены CLI и Desktop $($status.cli)."
  $folder = Join-Path $Destination 'desktop/update/components'
  $null = [IO.Directory]::CreateDirectory($folder)
  $transaction = [IO.File]::Open((Join-Path $folder 'transaction.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
  $stopped = $false
  try {
    foreach ($name in 'ready.json', 'applying.json') {
      if (Test-Path -LiteralPath (Join-Path $folder $name)) {
        throw 'Сначала завершите встроенное обновление KeepPC.'
      }
    }
    $installedCli = Join-Path $Destination 'keeppc.exe'
    if (Get-Process -Name keeppc -ErrorAction SilentlyContinue | Where-Object Path -EQ $installedCli) {
      throw 'Дождитесь завершения команды keeppc. Отдельный сборщик monitor остановите через Ctrl+C.'
    }
    $running = @(Get-Process -Name KeepPC.Desktop -ErrorAction SilentlyContinue | Where-Object Path -EQ $app)
    if ($running.Count -gt 1) { throw 'Открыто несколько окон этой установки. Оставьте одно окно KeepPC.' }
    if ($running.Count) {
      $window = $running[0]
      $null = $window.SafeHandle
      if ($window.MainModule.FileName -ne $app -or $window.SessionId -ne (Get-Process -Id $PID).SessionId) {
        throw 'Окно принадлежит другой установке или сеансу.'
      }
      Save-KeepPcHistory $cli
      Write-Host "Закрытие KeepPC (PID $($window.Id))..."
      if (!$window.CloseMainWindow()) { throw 'Не удалось закрыть окно KeepPC. Проверьте открытые диалоги.' }
      $window.WaitForExit()
      $stopped = $true
    }
    $session = [IO.File]::Open((Join-Path $folder 'session.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
      Set-KeepPcFiles $Stage $Destination {
        $session.Dispose()
        $transaction.Dispose()
        if ($stopped -and !$NoRestart) { Start-KeepPcWindow $app }
      } {
        if (!$transaction.CanWrite) {
          $guard = [IO.File]::Open((Join-Path $folder 'transaction.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
          try {
            [IO.File]::Open((Join-Path $folder 'session.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
            $guard
          }
          catch { $guard.Dispose(); throw }
        }
      }
    }
    finally { $session.Dispose() }
  }
  catch {
    $transaction.Dispose()
    if ($stopped -and !$_.Exception.Data['RollbackIncomplete'] -and !(Get-Process -Name KeepPC.Desktop -ErrorAction SilentlyContinue | Where-Object Path -EQ $app)) {
      Write-Warning 'Установка не завершена. Повторный запуск KeepPC.'
      Start-KeepPcWindow $app
    }
    throw
  }
  finally { $transaction.Dispose() }
}
