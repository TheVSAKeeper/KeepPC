using System.Globalization;
using System.Text.Json;

namespace KeepPC.Cli.Collectors;

internal static class BootCheck
{
    internal static int Run(string? save, string? after)
    {
        var threshold = after is null ? DateTimeOffset.MinValue :
            DateTimeOffset.Parse(after, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        if (save is not null && File.Exists(save)) return 0;
        const string script = """
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            $ErrorActionPreference = 'Stop'
            $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
            $typeEvent = Get-WinEvent -FilterHashtable @{LogName='System';ProviderName='Microsoft-Windows-Kernel-Boot';Id=27;StartTime=$boot.AddSeconds(-1)} -MaxEvents 1 -ErrorAction Ignore
            $type = if ($typeEvent) { [int]$typeEvent.Properties[0].Value }
            $session = (Get-Process -Id $PID).SessionId
            $shell = Get-Process explorer -ErrorAction Ignore | Where-Object SessionId -eq $session | Sort-Object StartTime | Select-Object -First 1
            $events = foreach ($log in 'Application','System') {
                try {
                    $entries = Get-WinEvent -FilterHashtable @{LogName=$log;Level=1,2;StartTime=$boot} -ErrorAction Stop
                } catch { if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') { continue }; throw }
                foreach ($entry in $entries) {
                    if ($entry.Id -in 1003,87,1,10010,2042) {
                        [ordered]@{Provider=$entry.ProviderName;Id=$entry.Id;Time=$entry.TimeCreated.ToString('o');AfterShellStart=if($shell){$entry.TimeCreated -ge $shell.StartTime}}
                    }
                }
            }
            $tpm = try { Get-Tpm -ErrorAction Stop | Select-Object TpmReady,RestartPending,LockedOut } catch { $null }
            [ordered]@{Boot=$boot.ToString('o');BootType=$type;Captured=(Get-Date).ToString('o');ShellStarted=if($shell){$shell.StartTime.ToString('o')};AmdService=[string](Get-Service amd3dvcacheSvc -ErrorAction Ignore).Status;AmdUserHelper=@(Get-Process amd3dvcacheUser -ErrorAction Ignore | Where-Object SessionId -eq $session).Count;CodexService=[string](Get-Service CodexSandboxService.OpenAI.Codex -ErrorAction Ignore).Status;Tpm=$tpm;Events=@($events | Where-Object {$_})} | ConvertTo-Json -Depth 4
            """;
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var result = ProcessRunner.Run(shell, ["-NoProfile", "-NonInteractive", "-Command", script], 60000);
        if (result.ExitCode != 0) throw new InvalidOperationException(result.StdErr);
        using var json = JsonDocument.Parse(result.StdOut);
        var data = json.RootElement;
        if (after is not null && (data.GetProperty("Boot").GetDateTimeOffset() <= threshold ||
            !data.GetProperty("BootType").ValueEqualsNumberZero() || data.GetProperty("ShellStarted").ValueKind != JsonValueKind.String)) return 0;
        if (save is null) Console.WriteLine(result.StdOut);
        else
        {
            var temporary = save + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, result.StdOut);
                try { File.Move(temporary, save); }
                catch (IOException) when (File.Exists(save)) { }
            }
            finally { File.Delete(temporary); }
        }
        return 0;
    }

    private static bool ValueEqualsNumberZero(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.GetInt32() == 0;
}
