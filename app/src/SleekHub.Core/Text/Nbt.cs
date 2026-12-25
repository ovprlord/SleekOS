using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace SleekHub.Core.Text;

/// <summary>Minimal read-only NBT reader for Minecraft's level.dat (gzipped), servers.dat (uncompressed) and chunks.</summary>
public static class Nbt
{
    public const int MaxBytes = 32 * 1024 * 1024;

    public static Dictionary<string, object?>? ReadFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length is 0 or > MaxBytes) return null;
            var a = fs.ReadByte();
            var b = fs.ReadByte();
            fs.Position = 0;
            using Stream src = a == 0x1f && b == 0x8b ? new GZipStream(fs, CompressionMode.Decompress) : fs;
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = src.Read(buf)) > 0)
            {
                if (ms.Length + n > MaxBytes) return null;
                ms.Write(buf, 0, n);
            }
            return Parse(ms.ToArray());
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { return null; }
    }

    /// <param name="skip">Names of entries to step over. When given, number arrays are kept as well, which chunk data needs.</param>
    public static Dictionary<string, object?> Parse(byte[] data, IReadOnlySet<string>? skip = null)
    {
        var r = new Reader(data, skip);
        if (r.U8() != 10) throw new InvalidDataException("NBT root is not a compound.");
        r.Str();
        return (Dictionary<string, object?>)r.Payload(10, 0)!;
    }

    private sealed class Reader(byte[] d, IReadOnlySet<string>? skip)
    {
        // One byte in the file can stand for an entry that takes a hundred in memory.
        private const int MaxEntries = 1_500_000;
        private int _p, _entries;

        private ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || n > d.Length - _p) throw new InvalidDataException("NBT data is truncated.");
            var s = d.AsSpan(_p, n);
            _p += n;
            return s;
        }

        public byte U8() => Take(1)[0];
        private int I32() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        private ReadOnlySpan<byte> Array(int size)
        {
            var n = (long)I32() * size;
            return n is < 0 or > int.MaxValue ? throw new InvalidDataException("NBT data is truncated.") : Take((int)n);
        }
        public string Str() => Encoding.UTF8.GetString(Take(BinaryPrimitives.ReadUInt16BigEndian(Take(2))));

        public object? Payload(byte tag, int depth)
        {
            if (depth > 512) throw new InvalidDataException("NBT nesting is too deep.");
            if (++_entries > MaxEntries) throw new InvalidDataException("NBT data has too many entries.");
            switch (tag)
            {
                case 1: return (sbyte)U8();
                case 2: return BinaryPrimitives.ReadInt16BigEndian(Take(2));
                case 3: return I32();
                case 4: return BinaryPrimitives.ReadInt64BigEndian(Take(8));
                case 5: return BinaryPrimitives.ReadSingleBigEndian(Take(4));
                case 6: return BinaryPrimitives.ReadDoubleBigEndian(Take(8));
                case 7: return Take(I32()).ToArray();
                case 8: return Str();
                case 9:
                {
                    var t = U8();
                    var n = I32();
                    var list = new List<object?>();
                    if (t == 0) return list;
                    for (var i = 0; i < n; i++) list.Add(Payload(t, depth + 1));
                    return list;
                }
                case 10:
                {
                    var c = new Dictionary<string, object?>();
                    while (true)
                    {
                        var t = U8();
                        if (t == 0) return c;
                        var name = Str();
                        if (skip?.Contains(name) == true) Skip(t, depth + 1); else c[name] = Payload(t, depth + 1);
                    }
                }
                case 11:
                {
                    var s = Array(4);
                    if (skip is null) return null;
                    var a = new int[s.Length / 4];
                    BinaryPrimitives.ReverseEndianness(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(s), a);
                    return a;
                }
                case 12:
                {
                    var s = Array(8);
                    if (skip is null) return null;
                    var a = new long[s.Length / 8];
                    BinaryPrimitives.ReverseEndianness(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, long>(s), a);
                    return a;
                }
                default: throw new InvalidDataException($"Unknown NBT tag {tag}.");
            }
        }

        private void Skip(byte tag, int depth)
        {
            if (depth > 512) throw new InvalidDataException("NBT nesting is too deep.");
            switch (tag)
            {
                case 1: Take(1); break;
                case 2: Take(2); break;
                case 3 or 5: Take(4); break;
                case 4 or 6: Take(8); break;
                case 7: Take(I32()); break;
                case 8: Take(BinaryPrimitives.ReadUInt16BigEndian(Take(2))); break;
                case 9:
                    var t = U8();
                    var n = I32();
                    if (t != 0) for (var i = 0; i < n; i++) Skip(t, depth + 1);
                    break;
                case 10:
                    while (U8() is var x and not 0) { Take(BinaryPrimitives.ReadUInt16BigEndian(Take(2))); Skip(x, depth + 1); }
                    break;
                case 11: Array(4); break;
                case 12: Array(8); break;
                default: throw new InvalidDataException($"Unknown NBT tag {tag}.");
            }
        }
    }
}
