using System.Runtime.InteropServices;

namespace SleekHub.Platform;

/// <param name="Device">Which mouse it came from.</param>
/// <param name="Buttons">Which buttons went down or up, as Windows marks them.</param>
public readonly record struct MouseReport(nint Device, bool Moved, ushort Buttons, short Wheel);

/// <summary>Every single report of a mouse, for one window, and only while it is asked for.</summary>
public static unsafe partial class RawMouse
{
    public const int Message = 0x00FF;
    [StructLayout(LayoutKind.Sequential)] private struct Wish { public ushort Page, Usage; public uint Flags; public nint Window; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterRawInputDevices(Wish* w, uint n, uint size);
    [LibraryImport("user32.dll")] private static partial uint GetRawInputData(nint input, uint command, void* data, ref uint size, uint header);

    public static bool Start(nint window) { var w = new Wish { Page = 1, Usage = 2, Window = window }; return RegisterRawInputDevices(&w, 1, (uint)sizeof(Wish)); }
    public static void Stop() { var w = new Wish { Page = 1, Usage = 2, Flags = 1 }; RegisterRawInputDevices(&w, 1, (uint)sizeof(Wish)); }

    public static MouseReport? Read(nint lParam)
    {
        const uint Input = 0x10000003;
        // A header of 24 bytes, then the mouse part.
        var b = stackalloc byte[64];
        uint size = 64;
        var got = GetRawInputData(lParam, Input, b, ref size, 24);
        if (got is uint.MaxValue or < 48 || *(uint*)b != 0) return null;
        return new(*(nint*)(b + 8), *(int*)(b + 36) != 0 || *(int*)(b + 40) != 0, *(ushort*)(b + 28), *(short*)(b + 30));
    }
}
