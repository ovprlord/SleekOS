using System.Buffers.Binary;
using System.Text;

namespace SleekHub.Core.CounterStrike;

public sealed record DemoInfo(string? Map, string? Server, TimeSpan? Length);
/// <param name="Command">How the console names this file.</param>
public sealed record Demo(string Path, string Name, long Bytes, DateTime WhenUtc, DemoInfo? Info, string Command);

/// <summary>Reads the first and last note of a recording: map, server and length. Everything between is left alone.</summary>
public static class DemoFile
{
    private const int MaxNote = 1 << 16;

    /// <returns>Null when the file is not a Counter-Strike 2 recording.</returns>
    public static DemoInfo? Read(Stream s)
    {
        var head = new byte[16];
        if (s.ReadAtLeast(head, 16, false) < 16 || !head.AsSpan(0, 8).SequenceEqual("PBDEMS2\0"u8)) return null;
        var end = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(8));
        string? map = null, server = null;
        TimeSpan? length = null;
        if (Note(s, 1) is { } h)
            foreach (var (field, _, data) in Fields(h))
            {
                if (field == 5) map = Text(data);
                else if (field == 3) server = Text(data);
            }
        // A recording that was cut off never got its last note. The header then points nowhere.
        if (end >= 16 && end < s.Length)
        {
            s.Position = end;
            if (Note(s, 2) is { } f)
                foreach (var (field, wire, data) in Fields(f))
                    if (field == 1 && wire == 5 && BinaryPrimitives.ReadSingleLittleEndian(data) is var sec && float.IsFinite(sec) && sec is > 0 and < 86400) length = TimeSpan.FromSeconds(sec);
        }
        return new(map, server, length);
    }
    private static string? Text(byte[] b)
    {
        var s = new string([.. Encoding.UTF8.GetString(b).Where(c => !char.IsControl(c)).Take(80)]).Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>One note: kind, time and size as growing numbers, then the text itself.</summary>
    private static byte[]? Note(Stream s, uint kind)
    {
        // Kind 64 on top means packed. The first and last note never are; if they were, there is nothing to show.
        if (Num(s) != kind || Num(s) is null || Num(s) is not { } size || size > MaxNote) return null;
        var b = new byte[size];
        return s.ReadAtLeast(b, b.Length, false) == b.Length ? b : null;
    }
    private static uint? Num(Stream s)
    {
        ulong v = 0;
        for (var i = 0; i < 5; i++)
        {
            var b = s.ReadByte();
            if (b < 0) return null;
            v |= (ulong)(b & 0x7f) << (7 * i);
            if (b < 0x80) return (uint)v;
        }
        return null;
    }
    private static List<(int Field, int Wire, byte[] Data)> Fields(byte[] b)
    {
        var l = new List<(int, int, byte[])>();
        var m = new MemoryStream(b, false);
        while (Num(m) is { } key)
        {
            var wire = (int)(key & 7);
            int size;
            if (wire == 0) { if (!SkipNum(m)) break; continue; }
            if (wire == 5) size = 4;
            else if (wire == 1) size = 8;
            else if (wire == 2 && Num(m) is { } n && n <= m.Length - m.Position) size = (int)n;
            else break;
            var d = new byte[size];
            if (m.Read(d) != size) break;
            l.Add(((int)(key >> 3), wire, d));
        }
        return l;
    }
    /// <summary>Numbers inside a note can be longer than the ones around it.</summary>
    private static bool SkipNum(Stream s) { for (var i = 0; i < 10; i++) { var b = s.ReadByte(); if (b < 0) return false; if (b < 0x80) return true; } return false; }
}
