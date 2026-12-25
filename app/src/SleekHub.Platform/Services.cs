using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SleekHub.Core.Changes;

namespace SleekHub.Platform;

public sealed record ServiceState(int Start, bool Delayed);
public sealed record OptionalService(string Id, string Name, string Why, ServiceState State, bool Running);

public static partial class Services
{
    private const uint NoChange = 0xFFFFFFFF;
    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint OpenSCManager(string? m, string? d, uint access);
    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint OpenService(nint scm, string name, uint access);
    [LibraryImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeServiceConfig(nint s, uint type, uint start, uint error, string? path, string? group, nint tag, string? deps, string? user, string? pw, string? display);
    [LibraryImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ChangeServiceConfig2(nint s, uint level, in int info);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryServiceStatus(nint s, out ServiceStatus st);
    [LibraryImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseServiceHandle(nint h);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus { public uint Type, State, Controls, Exit, SpecificExit, CheckPoint, WaitHint; }

    public static ServiceState? Read(string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        if (k?.GetValue("Start") is not int start) return null;
        // Types 1, 2, 4 and 8 are kernel, file-system, adapter and recogniser drivers.
        if (k.GetValue("Type") is int t && (t & 0x0F) != 0) throw new SafetyException("That is a device driver. SleekHub does not change drivers.");
        return new ServiceState(start, k.GetValue("DelayedAutostart") is int and not 0);
    }

    public static IReadOnlyList<OptionalService> Optional()
    {
        var list = new List<OptionalService>();
        foreach (var (id, (name, why)) in SafetyPolicy.OptionalServices)
            if (Read(id) is { } s) list.Add(new OptionalService(id, name, why, s, IsRunning(id)));
        return list;
    }

    private static bool IsRunning(string name)
    {
        var scm = OpenSCManager(null, null, 1);
        if (scm == 0) return false;
        try
        {
            var s = OpenService(scm, name, 4 /* QUERY_STATUS */);
            if (s == 0) return false;
            try { return QueryServiceStatus(s, out var st) && st.State == 4; } finally { CloseServiceHandle(s); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static void SetStart(string name, int start, bool delayed)
    {
        Read(name); // refuses drivers
        var scm = OpenSCManager(null, null, 1);
        if (scm == 0) throw new Win32Exception();
        try
        {
            var s = OpenService(scm, name, 2 /* CHANGE_CONFIG */);
            if (s == 0) throw new Win32Exception();
            try
            {
                if (!ChangeServiceConfig(s, NoChange, (uint)start, NoChange, null, null, 0, null, null, null, null)) throw new Win32Exception();
                if (start == 2 && !ChangeServiceConfig2(s, 3 /* DELAYED_AUTO_START_INFO */, delayed ? 1 : 0)) throw new Win32Exception();
            }
            finally { CloseServiceHandle(s); }
        }
        finally { CloseServiceHandle(scm); }
    }
}
