using System.Runtime.InteropServices;

namespace SleekHub.Platform;

/// <summary>How long Windows has been running, without the time it slept or hibernated.</summary>
public static partial class Awake
{
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryUnbiasedInterruptTime(out ulong time);
    public static TimeSpan Now => QueryUnbiasedInterruptTime(out var t) ? TimeSpan.FromTicks((long)t) : TimeSpan.FromMilliseconds(Environment.TickCount64);
}
