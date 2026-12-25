using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SleekHub.Platform;

public sealed record PowerPlan(Guid Id, string Name, bool Active);

/// <summary>Power plans through the documented powrprof API. Changing the active plan needs no administrator rights.</summary>
public static partial class Power
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    [LibraryImport("powrprof.dll")] private static partial uint PowerGetActiveScheme(nint root, out nint scheme);
    [LibraryImport("powrprof.dll")] private static partial uint PowerSetActiveScheme(nint root, in Guid scheme);
    [LibraryImport("powrprof.dll")] private static partial uint PowerEnumerate(nint root, nint scheme, nint sub, uint access, uint index, ref Guid buffer, ref uint size);
    [LibraryImport("powrprof.dll")] private static partial uint PowerReadFriendlyName(nint root, in Guid scheme, nint sub, nint setting, [Out] byte[]? buffer, ref uint size);
    [LibraryImport("kernel32.dll")] private static partial nint LocalFree(nint p);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetSystemPowerStatus(out SystemPowerStatus s);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus { public byte AcLine, BatteryFlag, BatteryPercent, SystemFlag; public uint Life, FullLife; }

    public static Guid Active()
    {
        var e = PowerGetActiveScheme(0, out var p);
        if (e != 0) throw new Win32Exception((int)e);
        try { return Marshal.PtrToStructure<Guid>(p); } finally { LocalFree(p); }
    }

    public static void SetActive(Guid g)
    {
        var e = PowerSetActiveScheme(0, g);
        if (e != 0) throw new Win32Exception((int)e);
    }

    public static IReadOnlyList<PowerPlan> Plans()
    {
        try
        {
            var active = Active();
            var list = new List<PowerPlan>();
            for (uint i = 0; i < 64; i++)
            {
                var g = Guid.Empty;
                uint size = 16;
                if (PowerEnumerate(0, 0, 0, 16 /* ACCESS_SCHEME */, i, ref g, ref size) != 0) break;
                list.Add(new PowerPlan(g, Name(g), g == active));
            }
            if (list.All(p => p.Id != active)) list.Insert(0, new PowerPlan(active, Name(active), true));
            return list;
        }
        catch (Exception e) when (e is Win32Exception or EntryPointNotFoundException or DllNotFoundException) { return []; }
    }

    public static string Name(Guid g)
    {
        uint size = 0;
        if (PowerReadFriendlyName(0, g, 0, 0, null, ref size) is 0 or 234 && size is > 2 and < 4096)
        {
            var b = new byte[size];
            if (PowerReadFriendlyName(0, g, 0, 0, b, ref size) == 0) return System.Text.Encoding.Unicode.GetString(b, 0, (int)size).TrimEnd('\0');
        }
        return g == Balanced ? "Balanced" : g == HighPerformance ? "High performance" : g == PowerSaver ? "Power saver" : "Power plan";
    }

    /// <summary>Null when Windows cannot tell.</summary>
    public static bool? OnBattery() => GetSystemPowerStatus(out var s) && s.AcLine <= 1 ? s.AcLine == 0 : null;
    public static bool HasBattery() => GetSystemPowerStatus(out var s) && s.BatteryFlag != 255 && (s.BatteryFlag & 128) == 0;
}
