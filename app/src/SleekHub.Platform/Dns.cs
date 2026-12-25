using System.Runtime.InteropServices;

namespace SleekHub.Platform;

/// <summary>SRV lookups, which .NET has no call for. Minecraft servers use them to publish a name without a port.</summary>
public static partial class Dns
{
    [LibraryImport("dnsapi.dll", EntryPoint = "DnsQuery_W", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DnsQuery(string name, ushort type, uint options, nint extra, out nint records, nint reserved);
    [LibraryImport("dnsapi.dll")] private static partial void DnsFree(nint p, int type);

    [StructLayout(LayoutKind.Sequential)]
    private struct Record { public nint Next, Name; public ushort Type, Length; public uint Flags, Ttl, Reserved; public nint Target; public ushort Priority, Weight, Port, Pad; }

    public static (string Host, int Port)? MinecraftServer(string host)
    {
        const ushort Srv = 33;
        if (DnsQuery("_minecraft._tcp." + host, Srv, 0, 0, out var first, 0) != 0) return null;
        try
        {
            (string, int, int Priority)? best = null;
            for (var p = first; p != 0;)
            {
                var r = Marshal.PtrToStructure<Record>(p);
                if (r.Type == Srv && r.Port != 0 && Marshal.PtrToStringUni(r.Target)?.TrimEnd('.') is { Length: > 0 } t && (best is null || r.Priority < best.Value.Priority)) best = (t, r.Port, r.Priority);
                p = r.Next;
            }
            return best is var (h, port, _) ? (h, port) : null;
        }
        finally { DnsFree(first, 1); }
    }
}
