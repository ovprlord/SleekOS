using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace SleekHub.Platform;

public readonly record struct RawProcess(int Pid, string Name, long CpuTicks, long CreateTime, ulong Memory, int SessionId, long IoBytes = 0);

/// <summary>One system call returns every process with its CPU time and memory, including ones that cannot be opened individually.</summary>
public static unsafe partial class ProcessList
{
    [LibraryImport("ntdll.dll")] private static partial int NtQuerySystemInformation(int cls, byte* buf, uint len, out uint needed);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryFullProcessImageName(nint h, uint flags, char* buf, ref uint size);

    [ThreadStatic] private static byte[]? _buf;

    public static List<RawProcess> Read()
    {
        _buf ??= new byte[512 * 1024];
        for (var tries = 0; tries < 6; tries++)
        {
            fixed (byte* p = _buf)
            {
                var r = NtQuerySystemInformation(5 /* SystemProcessInformation */, p, (uint)_buf.Length, out var needed);
                if (r == 0) return Parse(p);
                if (r != unchecked((int)0xC0000004)) return [];
                _buf = new byte[Math.Max(needed, (uint)_buf.Length) + 64 * 1024];
            }
        }
        return [];
    }

    // Field offsets of SYSTEM_PROCESS_INFORMATION on 64-bit Windows (x64 and ARM64 are the same).
    private static List<RawProcess> Parse(byte* p)
    {
        var list = new List<RawProcess>(256);
        while (true)
        {
            var next = *(uint*)p;
            var pid = (int)*(long*)(p + 80);
            var nameLen = *(ushort*)(p + 56) / 2;
            var name = *(char**)(p + 64);
            if (pid != 0) // the idle process
            {
                var priv = *(long*)(p + 8);
                list.Add(new RawProcess(pid, name == null ? "System" : new string(name, 0, nameLen), *(long*)(p + 40) + *(long*)(p + 48), *(long*)(p + 32),
                    priv > 0 ? (ulong)priv : *(ulong*)(p + 144), *(int*)(p + 100), *(long*)(p + 232) + *(long*)(p + 240)));
            }
            if (next == 0) return list;
            p += next;
        }
    }

    /// <summary>Uses the most limited access right there is, which anti-cheat systems permit.</summary>
    public static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == 0) return null;
        try
        {
            var buf = stackalloc char[1024];
            uint n = 1024;
            return QueryFullProcessImageName(h, 0, buf, ref n) ? new string(buf, 0, (int)n) : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Only used for Java, to tell which Minecraft instance a process belongs to.</summary>
    public static string? CommandLineOf(int pid)
    {
        try
        {
            using var s = new ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            foreach (var o in s.Get()) using (o) return o["CommandLine"] as string;
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Asks a program to close as if its window's X was clicked. Returns false when it has no window to ask.</summary>
    public static bool RequestClose(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.CloseMainWindow(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    public static void Kill(int pid, string expectedName)
    {
        using var p = Process.GetProcessById(pid);
        // Process ids are reused; make sure this is still the program the user picked.
        if (!p.ProcessName.Equals(Path.GetFileNameWithoutExtension(expectedName), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("That program has already closed.");
        p.Kill();
    }
}
