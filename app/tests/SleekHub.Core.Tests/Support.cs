using System.Buffers.Binary;
using System.Text;
using SleekHub.Core;

namespace SleekHub.Core.Tests;

public sealed class FakeRegistry : IRegistryReader
{
    private readonly Dictionary<(RegRoot, string), Dictionary<string, string>> _d = [];
    private static string N(string p) => p.ToLowerInvariant();
    public FakeRegistry Set(RegRoot r, string path, string name, string value)
    {
        if (!_d.TryGetValue((r, N(path)), out var k)) _d[(r, N(path))] = k = new(StringComparer.OrdinalIgnoreCase);
        k[name] = value;
        return this;
    }
    public string? GetString(RegRoot r, string path, string name) => _d.GetValueOrDefault((r, N(path)))?.GetValueOrDefault(name);
    public IReadOnlyList<string> SubKeys(RegRoot r, string path) =>
        [.. _d.Keys.Where(k => k.Item1 == r && k.Item2.StartsWith(N(path) + "\\")).Select(k => k.Item2[(path.Length + 1)..].Split('\\')[0]).Distinct()];
    public IReadOnlyList<string> ValueNames(RegRoot r, string path) => [.. _d.GetValueOrDefault((r, N(path)))?.Keys ?? Enumerable.Empty<string>()];
}

/// <summary>A throw-away folder laid out like a Windows user profile.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "sleek-" + Guid.NewGuid().ToString("N"));
    public KnownPaths Paths { get; }
    public Sandbox()
    {
        string D(params string[] p) => Directory.CreateDirectory(Path.Combine([Root, .. p])).FullName;
        Paths = new KnownPaths
        {
            LocalAppData = D("Users", "me", "AppData", "Local"), RoamingAppData = D("Users", "me", "AppData", "Roaming"), ProgramData = D("ProgramData"),
            ProgramFiles = D("Program Files"), ProgramFilesX86 = D("Program Files (x86)"), UserProfile = D("Users", "me"),
            Temp = D("Users", "me", "AppData", "Local", "Temp"), WindowsDir = D("Windows"), FixedDriveRoots = [Root],
        };
    }
    public string File(string content, params string[] parts)
    {
        var p = Path.Combine([Root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        return p;
    }
    public string Bytes(byte[] content, params string[] parts) { var p = File("", parts); System.IO.File.WriteAllBytes(p, content); return p; }
    public string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([Root, .. parts])).FullName;
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(Root, true); } catch (IOException) { } }
}

/// <summary>Just enough NBT writing to build fixtures.</summary>
public sealed class NbtWriter
{
    private readonly MemoryStream _m = new();
    public NbtWriter() { _m.WriteByte(10); Str(""); }
    private void Str(string s) { var b = Encoding.UTF8.GetBytes(s); Span<byte> l = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(l, (ushort)b.Length); _m.Write(l); _m.Write(b); }
    private void I32(int v) { Span<byte> l = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(l, v); _m.Write(l); }
    public NbtWriter Compound(string n) { _m.WriteByte(10); Str(n); return this; }
    public NbtWriter End() { _m.WriteByte(0); return this; }
    public NbtWriter String(string n, string v) { _m.WriteByte(8); Str(n); Str(v); return this; }
    public NbtWriter Int(string n, int v) { _m.WriteByte(3); Str(n); I32(v); return this; }
    public NbtWriter Byte(string n, byte v) { _m.WriteByte(1); Str(n); _m.WriteByte(v); return this; }
    public NbtWriter Long(string n, long v) { _m.WriteByte(4); Str(n); Span<byte> l = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(l, v); _m.Write(l); return this; }
    public NbtWriter CompoundList(string n, int count) { _m.WriteByte(9); Str(n); _m.WriteByte(10); I32(count); return this; }
    public byte[] Done() { _m.WriteByte(0); return _m.ToArray(); }
    public byte[] DoneGzip()
    {
        var raw = Done();
        using var o = new MemoryStream();
        using (var z = new System.IO.Compression.GZipStream(o, System.IO.Compression.CompressionMode.Compress)) z.Write(raw);
        return o.ToArray();
    }
}

public sealed class NullLog : IAppLog { public void Info(string m) { } public void Error(string m, Exception? e = null) { } }
