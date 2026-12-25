using System.Runtime.InteropServices;

namespace SleekHub.Platform;

public sealed record GpuAdapter(string Name, uint LuidLow, int LuidHigh, ulong DedicatedMemory);

/// <summary>
/// Asks the Windows graphics kernel for adapter name, memory and temperature: the same read-only query Task Manager makes.
/// Works for every vendor without installing anything. Handles are opened per call and closed immediately so SleekHub never holds on
/// to a graphics driver while it is being updated.
/// </summary>
public static unsafe partial class GpuInfo
{
    [StructLayout(LayoutKind.Sequential)] private struct AdapterInfo { public uint Handle; public uint LuidLow; public int LuidHigh; public uint Sources; public int Precise; }
    [StructLayout(LayoutKind.Sequential)] private struct EnumAdapters2 { public uint Count; public AdapterInfo* Adapters; }
    [StructLayout(LayoutKind.Sequential)] private struct QueryInfo { public uint Handle; public uint Type; public void* Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)] private struct OpenLuid { public uint LuidLow; public int LuidHigh; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)] private struct Segment { public ulong Dedicated, DedicatedSystem, Shared; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PerfData
    {
        public uint PhysicalIndex; public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOc, MemoryBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature; public byte PowerStateOverride;
    }

    [LibraryImport("gdi32.dll")] private static partial int D3DKMTEnumAdapters2(ref EnumAdapters2 e);
    [LibraryImport("gdi32.dll")] private static partial int D3DKMTQueryAdapterInfo(ref QueryInfo q);
    [LibraryImport("gdi32.dll")] private static partial int D3DKMTOpenAdapterFromLuid(ref OpenLuid o);
    [LibraryImport("gdi32.dll")] private static partial int D3DKMTCloseAdapter(in uint handle);

    private static bool Query<T>(uint handle, uint type, ref T data) where T : unmanaged
    {
        fixed (T* p = &data)
        {
            var q = new QueryInfo { Handle = handle, Type = type, Data = p, Size = (uint)sizeof(T) };
            return D3DKMTQueryAdapterInfo(ref q) >= 0;
        }
    }

    /// <summary>The adapter with the most memory of its own, which on a laptop with two GPUs is the one games use.</summary>
    public static GpuAdapter? Primary()
    {
        try
        {
            var infos = stackalloc AdapterInfo[34];
            var e = new EnumAdapters2 { Count = 34, Adapters = infos };
            if (D3DKMTEnumAdapters2(ref e) < 0) return null;
            GpuAdapter? best = null;
            for (var i = 0; i < e.Count; i++)
            {
                var a = infos[i];
                try
                {
                    uint kind = 0;
                    // ADAPTERTYPE: bit 0 = can render, bit 2 = software device (Microsoft Basic Render Driver).
                    if (Query(a.Handle, 15, ref kind) && ((kind & 1) == 0 || (kind & 4) != 0)) continue;
                    var seg = new Segment();
                    Query(a.Handle, 3, ref seg);
                    var name = ReadName(a.Handle);
                    if (name is not null && (best is null || seg.Dedicated > best.DedicatedMemory)) best = new GpuAdapter(name, a.LuidLow, a.LuidHigh, seg.Dedicated);
                }
                finally { D3DKMTCloseAdapter(a.Handle); }
            }
            return best;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }
    }

    private static string? ReadName(uint handle)
    {
        var chars = new char[260 * 4]; // D3DKMT_ADAPTERREGISTRYINFO: adapter, BIOS, DAC and chip strings
        fixed (char* p = chars)
        {
            var q = new QueryInfo { Handle = handle, Type = 8, Data = p, Size = (uint)(chars.Length * 2) };
            if (D3DKMTQueryAdapterInfo(ref q) < 0) return null;
        }
        var s = new string(chars, 0, Math.Max(0, Array.IndexOf(chars, '\0', 0, 260))).Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>Degrees Celsius, or null when the driver does not report one. Drivers use 0 for "not supported".</summary>
    public static double? Temperature(GpuAdapter a)
    {
        try
        {
            var o = new OpenLuid { LuidLow = a.LuidLow, LuidHigh = a.LuidHigh };
            if (D3DKMTOpenAdapterFromLuid(ref o) < 0) return null;
            try
            {
                var d = new PerfData();
                return Query(o.Handle, 62 /* ADAPTERPERFDATA */, ref d) && d.Temperature is > 0 and < 1500 ? d.Temperature / 10.0 : null;
            }
            finally { D3DKMTCloseAdapter(o.Handle); }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }
    }
}
