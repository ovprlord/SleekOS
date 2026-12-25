using System.Runtime.InteropServices;

namespace SleekHub.Platform;

/// <summary>Makes SleekHub itself step aside. Only ever applies to this process.</summary>
public static partial class Efficiency
{
    [StructLayout(LayoutKind.Sequential)] private struct Throttling { public uint Version, Control, State; }
    [LibraryImport("kernel32.dll")] private static partial nint GetCurrentProcess();
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetProcessInformation(nint h, int cls, in Throttling info, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetProcessWorkingSetSize(nint h, nint min, nint max);

    /// <summary>
    /// Asks Windows to run SleekHub at low clock speeds and on efficiency cores, as Task Manager's "Efficiency mode" does.
    /// The priority class is left alone on purpose: a game started from SleekHub would inherit a lower one.
    /// </summary>
    public static void Set(bool on)
    {
        var t = new Throttling { Version = 1, Control = on ? 1u : 0u, State = on ? 1u : 0u };
        SetProcessInformation(GetCurrentProcess(), 4 /* ProcessPowerThrottling */, t, (uint)Marshal.SizeOf<Throttling>()); // older Windows refuses, which changes nothing
    }

    /// <summary>Returns unused memory to the system. Only worth it before a long quiet stretch, since pages are read back when needed.</summary>
    public static void Trim()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }
}
