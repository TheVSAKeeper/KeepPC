. (Join-Path $PSScriptRoot 'local-process.ps1')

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

function Set-KeepPcFiles([string]$Stage, [string]$Destination, [scriptblock]$AfterInstall, [scriptblock]$BeforeRollback = {},
    [string]$CliTarget = (Join-Path $Destination 'keeppc.exe')) {
  $changes = [Collections.Generic.Stack[object]]::new()
  $stamp = [guid]::NewGuid().ToString('N')
  $app = Join-Path $Destination 'desktop/KeepPC.Desktop.exe'
  try {
    foreach ($target in $CliTarget, $app) {
      $source = if ($target -eq $app) { Join-Path $Stage 'desktop/KeepPC.Desktop.exe' } else { Join-Path $Stage 'keeppc.exe' }
      $previous = "$target.$stamp.old"
      $temporary = "$target.$stamp.new"
      try {
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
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

function Get-KeepPcLocalLayout([string]$Destination, [string]$Profile = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'KeepPC')) {
  $Destination = [IO.Path]::GetFullPath($Destination)
  $app = Join-Path $Destination 'desktop/KeepPC.Desktop.exe'
  $desktop = [IO.Path]::GetDirectoryName($app)
  $marker = Join-Path $desktop 'portable'
  $portable = [IO.File]::Exists($marker) -and (Test-KeepPcOrdinaryPath $marker)
  if ($portable) {
    $managedCli = Join-Path $desktop 'cli/keeppc.exe'
    $update = Join-Path $desktop 'data/update'
  } else {
    $id = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($app.ToUpperInvariant())))
    $managedCli = Join-Path $Profile "cli/$id/keeppc.exe"
    $update = Join-Path $Profile "update/$id"
  }
  $guards = @((Join-Path $update 'components'), (Join-Path $desktop 'update/components'), (Join-Path $Destination 'update/components'))
  if ($portable -or [IO.File]::Exists($managedCli)) {
    $guards += Join-Path ([IO.Path]::GetDirectoryName($managedCli)) 'update/components'
  }
  @{
    App = $app
    ManagedCli = $managedCli
    Portable = $portable
    LegacyCli = @((Join-Path $desktop 'keeppc.exe'), (Join-Path $Destination 'keeppc.exe'))
    Guards = $guards
  }
}

function Test-KeepPcOrdinaryPath([string]$Path) {
  for ($current = $Path; $current; $current = [IO.Path]::GetDirectoryName($current)) {
    try {
      if ([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) { return $false }
    }
    catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {}
  }
  $true
}

function Assert-KeepPcProduct([string]$Path, [string]$Product) {
  if ([IO.Directory]::Exists($Path) -or !(Test-KeepPcOrdinaryPath $Path) -or
      ([IO.File]::Exists($Path) -and [Diagnostics.FileVersionInfo]::GetVersionInfo($Path).ProductName -ne $Product)) {
    throw "В файле $Path установлена другая программа."
  }
}

function Get-KeepPcLocalCliTarget($Layout) {
  $managed = $Layout.ManagedCli
  $installed = [IO.File]::Exists($managed)
  if ($installed -and !$Layout.Portable) {
    $owner = Join-Path ([IO.Path]::GetDirectoryName($managed)) 'desktop.path'
    if (![IO.File]::Exists($owner) -or !(Test-KeepPcOrdinaryPath $owner) -or [IO.File]::ReadAllText($owner) -ne $Layout.App) {
      throw "Не удалось подтвердить, что $managed принадлежит этой установке KeepPC."
    }
  }
  if ($installed -or $Layout.Portable -or [IO.Directory]::Exists($managed)) {
    $target = $managed
  } elseif ([IO.File]::Exists($Layout.LegacyCli[0])) {
    $target = $Layout.LegacyCli[0]
  } else {
    $target = $Layout.LegacyCli[1]
  }
  Assert-KeepPcProduct $target 'keeppc'
  $target
}

function Open-KeepPcLocalGuards([string[]]$Folders, [switch]$Session) {
  $locks = [Collections.Generic.List[IDisposable]]::new()
  $name = if ($Session) { 'session.lock' } else { 'transaction.lock' }
  try {
    foreach ($folder in $Folders) {
      $path = Join-Path $folder $name
      if (!(Test-KeepPcOrdinaryPath $path)) { throw "Файл блокировки $path находится по ссылке." }
      $null = [IO.Directory]::CreateDirectory($folder)
      try { $locks.Add([IO.File]::Open($path, 'OpenOrCreate', 'ReadWrite', 'None')) }
      catch [IO.IOException] {
        $cause = $_.Exception.GetBaseException()
        if (($cause.HResult -band 65535) -notin 32, 33) { throw }
        $message = if ($Session) {
          'Сеанс KeepPC ещё активен. Проверьте другие окна и команды этой установки. Не удаляйте файл блокировки.'
        } else {
          'Уже идёт обновление KeepPC. Дождитесь его завершения.'
        }
        throw [IO.IOException]::new($message, $cause)
      }
      if (!$Session) {
        foreach ($receipt in 'ready.json', 'applying.json', 'complete.json') {
          if (Test-Path -LiteralPath (Join-Path $folder $receipt)) {
            throw 'Сначала завершите встроенное обновление KeepPC.'
          }
        }
      }
    }
    $locks.ToArray()
  }
  catch {
    foreach ($held in $locks) { $held.Dispose() }
    throw
  }
}

function Get-KeepPcStagedVersion([string]$Cli) {
  $status = & $Cli update status --json | ConvertFrom-Json
  if ($LASTEXITCODE -or !$status.cli -or $status.cli -ne $status.desktop) {
    throw 'Не удалось проверить версии собранных компонентов.'
  }
  $status.cli
}

function Install-KeepPcLocal([string]$Stage, [string]$Destination, [switch]$NoRestart) {
  $cli = Join-Path $Stage 'keeppc.exe'
  $version = Get-KeepPcStagedVersion $cli
  Write-Host "Собраны и проверены CLI и Desktop $version."
  $layout = Get-KeepPcLocalLayout $Destination
  $app = $layout.App
  $transactions = @(Open-KeepPcLocalGuards $layout.Guards)
  $stopped = $false
  try {
    Assert-KeepPcProduct $app 'KeepPC.Desktop'
    $target = Get-KeepPcLocalCliTarget $layout
    if (Get-KeepPcLocalProcess $target) {
      throw 'Дождитесь завершения команды keeppc. Отдельный сборщик monitor остановите через Ctrl+C.'
    }
    $running = @(Get-KeepPcLocalProcess $app)
    if ($running.Count -gt 1) { throw 'Открыто несколько окон этой установки. Оставьте одно окно KeepPC.' }
    if ($running.Count) {
      $window = $running[0]
      $null = $window.SafeHandle
      if (!$window.MainModule.FileName) {
        throw 'Не удалось проверить открытое окно KeepPC. Запустите обновление от имени администратора.'
      }
      if ($window.MainModule.FileName -ne $app -or $window.SessionId -ne (Get-Process -Id $PID).SessionId) {
        throw 'Окно принадлежит другой установке или сеансу.'
      }
      $historyCli = if ([IO.File]::Exists($target)) { $target } else { $cli }
      Save-KeepPcHistory $historyCli
      Write-Host "Закрытие KeepPC (PID $($window.Id))..."
      if (!$window.CloseMainWindow()) { throw 'Не удалось закрыть окно KeepPC. Проверьте открытые диалоги.' }
      $window.WaitForExit()
      $stopped = $true
    }
    $sessions = @(Open-KeepPcLocalGuards $layout.Guards -Session)
    try {
      Set-KeepPcFiles $Stage ([IO.Path]::GetFullPath($Destination)) {
        if ($stopped -and !$NoRestart) {
          foreach ($held in ($sessions + $transactions)) { $held.Dispose() }
          Start-KeepPcWindow $app
        }
      } {
        if (!$transactions[0].CanWrite) {
          $guards = @(Open-KeepPcLocalGuards $layout.Guards)
          try {
            @(Open-KeepPcLocalGuards $layout.Guards -Session) + $guards
          }
          catch {
            foreach ($held in $guards) { $held.Dispose() }
            throw
          }
        }
      } -CliTarget $target
    }
    finally { foreach ($held in $sessions) { $held.Dispose() } }
  }
  catch {
    foreach ($held in $transactions) { $held.Dispose() }
    if ($stopped -and !$_.Exception.Data['RollbackIncomplete'] -and !(Get-KeepPcLocalProcess $app)) {
      Write-Warning 'Установка не завершена. Повторный запуск KeepPC.'
      Start-KeepPcWindow $app
    }
    throw
  }
  finally { foreach ($held in $transactions) { $held.Dispose() } }
  Write-Host "Published: $target"
  Write-Host "Published: $app"
}
