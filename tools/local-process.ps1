function Get-KeepPcProcessIdentity([int]$ProcessId) {
  if (!('KeepPC.LocalInstall.ProcessIdentity' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.LocalInstall;

public sealed class ProcessIdentity
{
    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);

    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int field, out int value, int size, out int read);

    public string Path { get; private set; }
    public bool? Elevated { get; private set; }

    public static ProcessIdentity Read(int id)
    {
        const uint QueryLimitedInformation = 0x1000, TokenQuery = 8;
        const int TokenElevation = 20, InsufficientBuffer = 122;
        using var process = OpenProcess(QueryLimitedInformation, false, id);
        if (process.IsInvalid) return null;
        var path = new StringBuilder(260);
        while (true)
        {
            int length = path.Capacity;
            if (QueryFullProcessImageName(process, 0, path, ref length)) break;
            if (Marshal.GetLastWin32Error() != InsufficientBuffer) return null;
            path.Capacity = checked(path.Capacity * 2);
        }
        var result = new ProcessIdentity { Path = path.ToString() };
        if (OpenProcessToken(process, TokenQuery, out var token))
        {
            using (token)
                if (GetTokenInformation(token, TokenElevation, out int value, sizeof(int), out _))
                    result.Elevated = value != 0;
        }
        return result;
    }
}
'@
  }
  [KeepPC.LocalInstall.ProcessIdentity]::Read($ProcessId)
}

function Get-KeepPcLocalProcess([string]$Path, [switch]$ElevatedOnly) {
  $name = [IO.Path]::GetFileNameWithoutExtension($Path)
  foreach ($candidate in Get-Process -Name $name -ErrorAction SilentlyContinue) {
    $image = $candidate.Path
    if ($image -and $image -ne $Path) { continue }
    if (!$image -or $ElevatedOnly) {
      $identity = Get-KeepPcProcessIdentity $candidate.Id
      if (!$identity -or $identity.Path -ne $Path) { continue }
      if ($ElevatedOnly -and !$identity.Elevated) { continue }
    }
    $candidate
  }
}

function Test-KeepPcAdministrator {
  $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
  try {
    [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
  }
  finally { $identity.Dispose() }
}

function Get-KeepPcUserSid {
  $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
  try { $identity.User.Value }
  finally { $identity.Dispose() }
}

function Assert-KeepPcElevationUser([string]$Expected) {
  if ((Get-KeepPcUserSid) -ne $Expected -or !(Test-KeepPcAdministrator)) {
    throw 'Для обновления подтвердите права администратора той же учётной записи Windows.'
  }
}

function Test-KeepPcPublishElevation([string]$App) {
  if (Test-KeepPcAdministrator) { return $false }
  $session = (Get-Process -Id $PID).SessionId
  $windows = @(Get-KeepPcLocalProcess $App -ElevatedOnly | Where-Object SessionId -EQ $session)
  $windows.Count -gt 0
}

function New-KeepPcPublishRequest([string]$Script, [switch]$Shortcut, [switch]$NoRestart) {
  $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
  $start.UseShellExecute = $true
  $start.Verb = 'runas'
  $start.WorkingDirectory = [IO.Path]::GetDirectoryName($Script)
  foreach ($value in '-NoProfile', '-File', $Script, '-ElevationUser', (Get-KeepPcUserSid)) {
    $start.ArgumentList.Add($value)
  }
  if ($Shortcut) { $start.ArgumentList.Add('-Shortcut') }
  if ($NoRestart) { $start.ArgumentList.Add('-NoRestart') }
  $start
}

function Invoke-KeepPcPublishRequest([Diagnostics.ProcessStartInfo]$Request,
    [scriptblock]$Start = { param($Info) [Diagnostics.Process]::Start($Info) }) {
  Write-Host 'KeepPC запущен от имени администратора. Подтвердите запрос Windows для сохранения истории и обновления.'
  try { $child = & $Start $Request }
  catch {
    if ($_.Exception.GetBaseException().NativeErrorCode -eq 1223) {
      throw 'Запрос прав отменён. Обновление не начиналось. Окно KeepPC осталось открытым.'
    }
    throw
  }
  if (!$child) { throw 'Windows не запустила обновление KeepPC.' }
  try {
    $child.WaitForExit()
    if ($child.ExitCode -ne 0) { throw 'Не удалось обновить KeepPC. Запустите обновление от имени администратора, чтобы увидеть причину.' }
    Write-Host 'Обновление KeepPC завершено.'
  }
  finally { $child.Dispose() }
}
