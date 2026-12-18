using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace KeepPC.Wpf;

internal static class AdministratorStart
{
    internal static bool IsElevated { get; } = CheckToken();

    private static bool CheckToken()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static bool ShouldRequest(bool enabled, bool elevated, string[] arguments) =>
        enabled && !elevated && arguments.Length == 0;

    internal static ProcessStartInfo CreateRequest(string executable)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        if (string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "KeepPC.Desktop.dll"));
        start.ArgumentList.Add("--administrator");
        return start;
    }

    internal static bool TryStart(Action<Exception> onError)
    {
        try
        {
            using var child = Process.Start(CreateRequest(Environment.ProcessPath!));
            if (child != null) return true;
            onError(new InvalidOperationException("Windows не запустила KeepPC."));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            onError(ex);
        }
        return false;
    }
}
