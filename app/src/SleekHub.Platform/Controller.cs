using System.Runtime.InteropServices;
using SleekHub.Core.Input;

namespace SleekHub.Platform;

/// <summary>Reads Xbox-style controllers through Windows itself. No driver, no service, nothing to install.</summary>
public static partial class Controller
{
    [StructLayout(LayoutKind.Sequential)] private struct Raw { public uint Packet; public ushort Buttons; public byte Lt, Rt; public short Lx, Ly, Rx, Ry; }
    [LibraryImport("xinput1_4.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial uint XInputGetState(uint index, out Raw state);

    public static PadState? Read(int index)
    {
        try { return XInputGetState((uint)index, out var r) == 0 ? new PadState(r.Buttons, r.Lt, r.Rt, r.Lx, r.Ly, r.Ry, r.Rx) : null; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Motors { public ushort Strong, Light; }
    [LibraryImport("xinput1_4.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial uint XInputSetState(uint index, in Motors m);

    /// <summary>Sets both motors, from 0 to 1. They keep running until they are set to 0 again.</summary>
    /// <returns>False when the controller is gone or has none.</returns>
    public static bool Shake(int index, double strong, double light)
    {
        try { return XInputSetState((uint)index, new Motors { Strong = (ushort)(Math.Clamp(strong, 0, 1) * 65535), Light = (ushort)(Math.Clamp(light, 0, 1) * 65535) }) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>The first connected controller. Asking about empty places is slow, so this is not for every frame.</summary>
    public static int? Find() { for (var i = 0; i < 4; i++) if (Read(i) is not null) return i; return null; }
}
