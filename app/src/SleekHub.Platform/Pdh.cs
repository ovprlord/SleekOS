using System.Runtime.InteropServices;

namespace SleekHub.Platform;

/// <summary>Thin wrapper over Windows performance counters (the source Task Manager uses). English counter names work on any display language.</summary>
internal sealed unsafe partial class PdhQuery : IDisposable
{
    private const uint FmtDouble = 0x200, NoCap = 0x8000, MoreData = 0x800007D2;
    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW")] private static partial uint PdhOpenQuery(nint src, nint user, out nint query);
    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PdhAddEnglishCounter(nint q, string path, nint user, out nint counter);
    [LibraryImport("pdh.dll")] private static partial uint PdhCollectQueryData(nint q);
    [LibraryImport("pdh.dll")] private static partial uint PdhGetFormattedCounterValue(nint c, uint fmt, out uint type, out Value v);
    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")] private static partial uint PdhGetFormattedCounterArray(nint c, uint fmt, ref uint size, out uint count, byte* items);
    [LibraryImport("pdh.dll")] private static partial uint PdhCloseQuery(nint q);

    [StructLayout(LayoutKind.Sequential)] private struct Value { public uint Status; public double Number; }
    [StructLayout(LayoutKind.Sequential)] private struct Item { public char* Name; public Value V; }

    private nint _q;
    private byte[] _buf = new byte[64 * 1024];

    public PdhQuery() { if (PdhOpenQuery(0, 0, out _q) != 0) _q = 0; }

    /// <summary>Zero when this PC does not have the counter.</summary>
    public nint Add(string path) => _q != 0 && PdhAddEnglishCounter(_q, path, 0, out var c) == 0 ? c : 0;
    public bool Collect() => _q != 0 && PdhCollectQueryData(_q) == 0;

    public double? Read(nint c) =>
        c != 0 && PdhGetFormattedCounterValue(c, FmtDouble | NoCap, out _, out var v) == 0 && v.Status <= 1 && double.IsFinite(v.Number) ? v.Number : null;

    public delegate void ItemHandler(ReadOnlySpan<char> instance, double value);

    /// <summary>Visits every instance of a wildcard counter without allocating per item; GPU counters can have thousands.</summary>
    public bool ReadAll(nint c, ItemHandler f)
    {
        if (c == 0) return false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var size = (uint)_buf.Length;
            fixed (byte* p = _buf)
            {
                var r = PdhGetFormattedCounterArray(c, FmtDouble | NoCap, ref size, out var n, p);
                if (r == 0)
                {
                    var items = (Item*)p;
                    for (var i = 0; i < n; i++)
                        if (items[i].V.Status <= 1) f(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(items[i].Name), items[i].V.Number);
                    return true;
                }
                if (r != MoreData) return false;
            }
            _buf = new byte[size + 16384];
        }
        return false;
    }

    public void Dispose() { if (_q != 0) PdhCloseQuery(_q); _q = 0; }
}
