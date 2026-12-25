using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using SleekHub.Core.Monitoring;

namespace SleekHub.Platform;

/// <summary>Asks Windows how each screen is set up and what else it offers. It cannot change any of it.</summary>
public static unsafe partial class Screens
{
    [StructLayout(LayoutKind.Explicit, Size = 840)] private struct Device { [FieldOffset(0)] public uint Size; [FieldOffset(4)] public fixed char Name[32]; [FieldOffset(68)] public fixed char Text[128]; [FieldOffset(324)] public uint Flags; }
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct Mode
    {
        [FieldOffset(68)] public ushort Size; [FieldOffset(84)] public uint Turned; [FieldOffset(168)] public uint Bits;
        [FieldOffset(172)] public uint Width; [FieldOffset(176)] public uint Height; [FieldOffset(180)] public uint Flags; [FieldOffset(184)] public uint Hz;
    }
    [StructLayout(LayoutKind.Explicit, Size = 72)] private struct Way { [FieldOffset(0)] public long SourceAdapter; [FieldOffset(8)] public uint Source; [FieldOffset(20)] public long TargetAdapter; [FieldOffset(28)] public uint Target; }
    [StructLayout(LayoutKind.Sequential, Size = 64)] private struct WayMode;
    [StructLayout(LayoutKind.Explicit, Size = 104)] private struct Monitor { [FieldOffset(0)] public uint Size; [FieldOffset(36)] public uint Flags; [FieldOffset(40)] public fixed char Name[32]; }

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumDisplayDevices(char* device, uint i, Device* d, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumDisplaySettings(char* device, uint i, Mode* m, uint flags);
    [LibraryImport("user32.dll")] private static partial int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [LibraryImport("user32.dll")] private static partial int QueryDisplayConfig(uint flags, ref uint paths, Way* p, ref uint modes, WayMode* m, nint topology);
    [LibraryImport("user32.dll")] private static partial int DisplayConfigGetDeviceInfo(byte* packet);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumDisplayMonitors(nint dc, nint clip, delegate* unmanaged<nint, nint, nint, nint, int> f, nint data);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfo(nint monitor, Monitor* i);
    [LibraryImport("shcore.dll")] private static partial int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    private sealed record Extra(string? Name, int? Width, int? Height, HdrState Hdr);

    public static IReadOnlyList<ScreenInfo> Read()
    {
        var extras = Extras();
        var scales = Scales();
        var l = new List<ScreenInfo>();
        for (uint i = 0; ; i++)
        {
            var d = new Device { Size = 840 };
            if (!EnumDisplayDevices(null, i, &d, 0)) break;
            if ((d.Flags & 1) == 0) continue; // not part of the desktop
            var now = new Mode { Size = 220 };
            if (!EnumDisplaySettings(d.Name, unchecked((uint)-1), &now, 0)) continue;
            uint best = 0;
            for (uint n = 0; ; n++)
            {
                var m = new Mode { Size = 220 };
                if (!EnumDisplaySettings(d.Name, n, &m, 0)) break;
                // Flag 2 is interlaced: half the lines at a time, so its number means something else.
                if (m.Width == now.Width && m.Height == now.Height && m.Bits == now.Bits && (m.Flags & 2) == 0) best = Math.Max(best, m.Hz);
            }
            var id = new string(d.Name);
            var x = extras.GetValueOrDefault(id);
            var side = now.Turned is 1 or 3;
            // 0 and 1 stand for "whatever the hardware does".
            l.Add(new(x?.Name is { Length: > 0 } t ? t : $"Screen {l.Count + 1}", (d.Flags & 4) != 0, (int)now.Width, (int)now.Height, now.Hz > 1 ? (int)now.Hz : null, best > 1 ? (int)Math.Max(best, now.Hz) : null,
                side ? x?.Height : x?.Width, side ? x?.Width : x?.Height, scales.TryGetValue(id, out var s) ? s : null, x?.Hdr ?? HdrState.Unknown));
        }
        return [.. l.OrderByDescending(s => s.Main)];
    }

    private static Dictionary<string, Extra> Extras()
    {
        var d = new Dictionary<string, Extra>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const uint Active = 2;
            if (GetDisplayConfigBufferSizes(Active, out var n, out var m) != 0 || n == 0) return d;
            var ways = new Way[n];
            var modes = new WayMode[Math.Max(m, 1)];
            fixed (Way* p = ways)
            fixed (WayMode* q = modes)
                if (QueryDisplayConfig(Active, ref n, p, ref m, q, 0) != 0) return d;
            foreach (var w in ways.AsSpan(0, (int)n))
            {
                if (Ask(1, 84, w.SourceAdapter, w.Source) is not { } source) continue;
                var target = Ask(2, 420, w.TargetAdapter, w.Target);
                var wants = Ask(3, 80, w.TargetAdapter, w.Target);
                int? Size(int at) => wants is not null && BinaryPrimitives.ReadInt32LittleEndian(wants.AsSpan(at)) is > 0 and < 100000 and var v ? v : null;
                // With two screens showing the same picture, the first one speaks for both.
                d.TryAdd(Text(source.AsSpan(20)), new(target is null ? null : Text(target.AsSpan(36, 128)).Trim(), Size(20), Size(24), Hdr(w)));
            }
        }
        catch (EntryPointNotFoundException) { }
        return d;
    }
    private static HdrState Hdr(Way w)
    {
        // Windows 11 24H2 tells HDR and wide colour apart. Older versions only have the simpler question.
        if (Ask(15, 36, w.TargetAdapter, w.Target) is { } b)
            return BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(32)) == 2 ? HdrState.On : (b[20] & 0x10) != 0 ? HdrState.Off : HdrState.NotSupported;
        if (Ask(9, 32, w.TargetAdapter, w.Target) is not { } a) return HdrState.Unknown;
        return (a[20] & 1) == 0 ? HdrState.NotSupported : (a[20] & 2) != 0 && (a[20] & 4) == 0 ? HdrState.On : HdrState.Off;
    }
    private static byte[]? Ask(int type, int size, long adapter, uint id)
    {
        var b = new byte[size];
        BinaryPrimitives.WriteInt32LittleEndian(b, type);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), size);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), adapter);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), id);
        fixed (byte* p = b) return DisplayConfigGetDeviceInfo(p) == 0 ? b : null;
    }
    private static string Text(ReadOnlySpan<byte> b) => Encoding.Unicode.GetString(b).Split('\0')[0];

    private static Dictionary<string, int> Scales()
    {
        var l = new List<nint>();
        var h = GCHandle.Alloc(l);
        try { EnumDisplayMonitors(0, 0, &Found, GCHandle.ToIntPtr(h)); }
        finally { h.Free(); }
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in l)
        {
            var i = new Monitor { Size = 104 };
            if (GetMonitorInfo(m, &i) && GetDpiForMonitor(m, 0, out var x, out _) == 0) d[new string(i.Name)] = (int)Math.Round(x / 96.0 * 100);
        }
        return d;
    }
    [UnmanagedCallersOnly] private static int Found(nint monitor, nint dc, nint box, nint data) { ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(monitor); return 1; }
}
