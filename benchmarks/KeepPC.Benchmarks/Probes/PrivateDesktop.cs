using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace KeepPC.Benchmarks.Probes;

// WPF needs a real window and dispatcher. Create a desktop for our child only and never switch the input desktop.
internal static class PrivateDesktop
{
    private const string Prefix = "KeepPC-Probe-";

    internal static bool IsCurrent
    {
        get
        {
            nint desktop = GetThreadDesktop(GetCurrentThreadId());
            const int Name = 2;
            GetUserObjectInformationW(desktop, Name, null, 0, out int bytes);
            if (bytes <= 0) throw new Win32Exception();
            var value = new StringBuilder(bytes / sizeof(char));
            if (!GetUserObjectInformationW(desktop, Name, value, bytes, out _)) throw new Win32Exception();
            return value.ToString().StartsWith(Prefix, StringComparison.Ordinal);
        }
    }

    internal static int Run(string file, string directory, params string[] arguments)
    {
        string binary = Path.Combine(AppContext.BaseDirectory, file);
        var command = new StringBuilder(Quote(binary));
        foreach (string value in arguments) command.Append(' ').Append(Quote(value));
        string name = Prefix + Guid.NewGuid().ToString("N");
        nint desktop = CreateDesktopW(name, 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) throw new Win32Exception();
        try
        {
            var startup = new Startup { Size = Marshal.SizeOf<Startup>(), Desktop = name };
            const uint CreateNoWindow = 0x08000000;
            if (!CreateProcessW(binary, command, 0, 0, false, CreateNoWindow, 0, directory, ref startup, out var child))
                throw new Win32Exception();
            try
            {
                if (WaitForSingleObject(child.Process, uint.MaxValue) != 0 ||
                    !GetExitCodeProcess(child.Process, out int code)) throw new Win32Exception();
                return code;
            }
            finally
            {
                CloseHandle(child.Thread);
                CloseHandle(child.Process);
            }
        }
        finally { CloseDesktop(desktop); }
    }

    private static string Quote(string value)
    {
        // Inputs are file names or fixed switches. Backslashes before the closing quote must be doubled.
        ArgumentException.ThrowIfNullOrEmpty(value);
        if (value.Contains('"')) throw new ArgumentException("Кавычки в имени файла.", nameof(value));
        return "\"" + value + new string('\\', value.Length - value.TrimEnd('\\').Length) + "\"";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        internal int Size;
        internal nint Reserved;
        internal string Desktop;
        internal nint Title;
        internal int X, Y, Width, Height, Columns, Rows, Attributes, Flags;
        internal short Show, ReservedSize;
        internal nint Bytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Child
    {
        internal nint Process, Thread;
        internal int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    private static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool GetUserObjectInformationW(nint desktop, int index, StringBuilder? value, int bytes, out int needed);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string app, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inherit, uint flags, nint environment, string directory, ref Startup startup, out Child child);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(nint process, out int code);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
