using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Windows;

internal static class CoreTemperature
{
    // CoreTempSharedDataEx, 4-byte alignment. https://www.alcpu.com/CoreTemp/developers.html
    private const int CoreCount = (256 + 128) * 4;
    private const int Temperatures = CoreCount + 8;
    private const int Flags = Temperatures + (256 + 4) * 4 + 100;

    public static (double? Value, double? Limit) Read()
    {
        const uint ReadAccess = 4;
        using var file = OpenFileMappingW(ReadAccess, false, "CoreTempMappingObjectEx");
        if (file.IsInvalid) return default;
        var address = MapViewOfFile(file, ReadAccess, 0, 0, Flags + 2);
        if (address == 0) return default;
        try
        {
            var bytes = new byte[Flags + 2];
            Marshal.Copy(address, bytes, 0, bytes.Length);
            return (Maximum(bytes), Limit(bytes));
        }
        finally { UnmapViewOfFile(address); }
    }

    internal static double? Limit(ReadOnlySpan<byte> data)
    {
        if (data.Length < Flags + 2 || data[Flags] != 0 || data[Flags + 1] != 0) return null;
        int cpus = BitConverter.ToInt32(data[(CoreCount + 4)..]);
        if (cpus is <= 0 or > 128) return null;
        int limit = 0;
        for (int i = 0; i < cpus; i++)
        {
            int tjMax = BitConverter.ToInt32(data[((256 + i) * 4)..]);
            if (tjMax <= 0) return null;
            limit = Math.Max(limit, tjMax);
        }
        return limit;
    }

    internal static double? Maximum(ReadOnlySpan<byte> data)
    {
        // A distance to TjMax is not an absolute temperature.
        if (data.Length < Flags + 2 || data[Flags + 1] != 0 || data[Flags] > 1) return null;
        long count = (long)BitConverter.ToInt32(data[CoreCount..]) * BitConverter.ToInt32(data[(CoreCount + 4)..]);
        if (count is <= 0 or > 256 || BitConverter.ToInt32(data[CoreCount..]) <= 0) return null;
        double? maximum = null;
        for (int i = 0; i < count; i++)
        {
            double value = BitConverter.ToSingle(data[(Temperatures + 4 * i)..]);
            if (!double.IsFinite(value)) continue;
            if (data[Flags] == 1) value = (value - 32) * 5 / 9;
            if (maximum == null || value > maximum) maximum = value;
        }
        return maximum;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle OpenFileMappingW(uint access, bool inherit, string name);

    [DllImport("kernel32.dll")]
    private static extern nint MapViewOfFile(SafeFileHandle file, uint access, uint high, uint low, nuint bytes);

    [DllImport("kernel32.dll")]
    private static extern bool UnmapViewOfFile(nint address);
}
