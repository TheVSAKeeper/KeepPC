using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using KeepPC.Core;

namespace KeepPC.Windows;

internal static class NativeCpuTopology
{
    private const int HeaderSize = 8;
    private const int ProcessorCore = 0;
    private const int Cache = 2;
    private const int ProcessorPackage = 3;
    private const int AllRelationships = 0xffff;
    private const int ProcessorMasks = HeaderSize + 24;
    private const int CacheMasks = HeaderSize + 32;
    private const int Mebibyte = 1024 * 1024;
    private const int InsufficientBuffer = 122;

    private readonly record struct Affinity(ushort Group, ulong Mask);
    private sealed record Core(byte EfficiencyClass, Affinity[] Affinities);
    private sealed record SharedCache(uint Bytes, Affinity[] Affinities);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? buffer, ref int length);

    internal static CpuTopology? Read()
    {
        int length = 0;
        if (GetLogicalProcessorInformationEx(AllRelationships, null, ref length) ||
            Marshal.GetLastPInvokeError() != InsufficientBuffer) return null;
        while (length > 0)
        {
            var data = new byte[length];
            if (GetLogicalProcessorInformationEx(AllRelationships, data, ref length))
                return length > 0 && length <= data.Length
                    ? Parse(data.AsSpan(0, length), IntPtr.Size, ReadVCacheLayout(),
                        !Environment.Is64BitOperatingSystem || Environment.Is64BitProcess)
                    : null;
            if (Marshal.GetLastPInvokeError() != InsufficientBuffer || length <= data.Length) return null;
        }
        return null;
    }

    private static bool? ReadVCacheLayout()
    {
        if (!X86Base.IsSupported) return null;
        var vendor = X86Base.CpuId(0, 0);
        if (vendor.Ebx != 0x68747541 || vendor.Edx != 0x69746e65 || vendor.Ecx != 0x444d4163 ||
            (uint)X86Base.CpuId(unchecked((int)0x80000000), 0).Eax < 0x80000004u) return null;
        Span<byte> name = stackalloc byte[48];
        for (int i = 0; i < 3; i++)
        {
            var brand = X86Base.CpuId(unchecked((int)0x80000002) + i, 0);
            MemoryMarshal.Write(name[(i * 16)..], in brand);
        }
        return VCacheLayout(System.Text.Encoding.ASCII.GetString(name).TrimEnd('\0'));
    }

    internal static bool? VCacheLayout(string brand)
    {
        foreach (var token in brand.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (token)
            {
                case "7900X3D" or "7950X3D" or "9900X3D" or "9950X3D":
                    return true;
                case "5500X3D" or "5600X3D" or "5700X3D" or "5800X3D" or "7600X3D" or "7700X3D" or
                    "7800X3D" or "9800X3D" or "9850X3D" or "9950X3D2":
                    return false;
            }
        }
        return null;
    }

    internal static CpuTopology? Parse(ReadOnlySpan<byte> remaining, int pointerSize, bool? mixedVCache,
        bool useAffinities = true)
    {
        if (pointerSize is not (4 or 8)) return null;
        var cores = new List<Core>();
        var l3 = new List<SharedCache>();
        var occupied = new Dictionary<ushort, ulong>();
        int sockets = 0;
        Span<long> caches = stackalloc long[4];
        caches.Clear();
        while (remaining.Length >= HeaderSize)
        {
            int size = BitConverter.ToInt32(remaining[4..]);
            if (size < HeaderSize || size > remaining.Length) return null;
            var record = remaining[..size];
            switch (BitConverter.ToInt32(record))
            {
                case ProcessorCore:
                    var masks = ReadMasks(record, ProcessorMasks, pointerSize);
                    if (masks == null) return null;
                    if (useAffinities)
                    {
                        foreach (var affinity in masks)
                        {
                            ulong previous = occupied.GetValueOrDefault(affinity.Group);
                            if ((previous & affinity.Mask) != 0) return null;
                            occupied[affinity.Group] = previous | affinity.Mask;
                        }
                    }
                    cores.Add(new(record[HeaderSize + 1], masks));
                    break;
                case ProcessorPackage:
                    if (ReadMasks(record, ProcessorMasks, pointerSize) == null) return null;
                    sockets++;
                    break;
                case Cache:
                    var cacheMasks = ReadMasks(record, CacheMasks, pointerSize);
                    if (cacheMasks == null) return null;
                    byte level = record[HeaderSize];
                    uint bytes = BitConverter.ToUInt32(record[(HeaderSize + 4)..]);
                    if (level is >= 1 and <= 3) caches[level] += bytes;
                    if (level == 3 && BitConverter.ToInt32(record[(HeaderSize + 8)..]) == 0)
                        l3.Add(new(bytes, cacheMasks));
                    break;
            }
            remaining = remaining[size..];
        }
        if (cores.Count == 0 || !remaining.IsEmpty) return null;
        var topology = new CpuTopology(cores.Count, sockets, caches[1], caches[2], caches[3]);
        if (!useAffinities) return topology;

        bool heterogeneous = cores.Any(core => core.EfficiencyClass != cores[0].EfficiencyClass);
        bool knownMixedCache = mixedVCache == true && l3.Any(cache => cache.Bytes == 96 * Mebibyte);
        var groups = new List<CoreAffinity>(cores.Count);
        for (int index = 0; index < cores.Count; index++)
        {
            var core = cores[index];
            int? l3Group = FindSharedCache(l3, core.Affinities);
            long? bytes = l3Group is int group && l3[group].Bytes > 0 ? l3[group].Bytes : null;
            bool? vCache = bytes switch
            {
                96 * Mebibyte when mixedVCache.HasValue => true,
                32 * Mebibyte when knownMixedCache => false,
                _ => null
            };
            foreach (var affinity in core.Affinities)
                groups.Add(new(affinity.Group, affinity.Mask, index, bytes, vCache == true)
                {
                    EfficiencyClass = heterogeneous ? core.EfficiencyClass : null,
                    L3Group = l3Group,
                    HasVCache = vCache
                });
        }
        return topology with { Groups = groups.ToArray() };
    }

    private static int? FindSharedCache(List<SharedCache> caches, Affinity[] core)
    {
        int? match = null;
        for (int i = 0; i < caches.Count; i++)
        {
            bool overlaps = false, covers = true;
            foreach (var affinity in core)
            {
                ulong overlap = 0;
                foreach (var cache in caches[i].Affinities)
                    if (cache.Group == affinity.Group) overlap |= cache.Mask & affinity.Mask;
                overlaps |= overlap != 0;
                covers &= overlap == affinity.Mask;
            }
            if (!overlaps) continue;
            if (!covers || match.HasValue) return null;
            match = i;
        }
        return match;
    }

    private static Affinity[]? ReadMasks(ReadOnlySpan<byte> record, int start, int pointerSize)
    {
        int stride = pointerSize + 8;
        if (record.Length < start + stride) return null;
        int count = BitConverter.ToUInt16(record[(start - sizeof(ushort))..]);
        if (count == 0 && start == CacheMasks) count = 1;
        if (count == 0 || record.Length != start + count * stride) return null;
        var affinities = new Affinity[count];
        for (int i = 0; i < count; i++)
        {
            var item = record[(start + i * stride)..];
            ulong mask = pointerSize == 8 ? BitConverter.ToUInt64(item) : BitConverter.ToUInt32(item);
            var group = BitConverter.ToUInt16(item[pointerSize..]);
            if (mask == 0) return null;
            affinities[i] = new(group, mask);
        }
        return affinities;
    }
}
