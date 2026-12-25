using System.Buffers.Text;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Minecraft;

public sealed record HostFile(string Path, string? Version, bool Enabled);

/// <summary>The Sleek Host mod, which comes along with SleekHub: where it fits, where it is, and putting it there. One file serves every loader.</summary>
/// <param name="open">Opens the mod file SleekHub carries.</param>
/// <param name="folder">Where a copy lies for starting its window without Minecraft.</param>
public sealed partial class SleekHost(Func<Stream> open, string folder)
{
    private const string Inside = "sleekhost/window.bin";
    private readonly Lazy<byte[]> _jar = new(() => { using var s = open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); });
    private readonly Lazy<string?> _version = new(() => { using var s = open(); return VersionOf(s); });
    public string Version => _version.Value ?? throw new InvalidDataException("The mod inside SleekHub is damaged.");
    public string FileName => $"sleek-host-{Version}.jar";

    // The oldest version of each loader that the mod's own code is written for.
    private static readonly Dictionary<string, Version> Oldest = new() { ["fabric"] = new(1, 14), ["quilt"] = new(1, 14), ["forge"] = new(1, 7, 10), ["neoforge"] = new(1, 20, 1) };

    /// <returns>Null when it fits, otherwise the reason it does not.</returns>
    public static string? WhyNot(MinecraftTarget t)
    {
        if (t.LoaderId is not { } l) return "Has no mod loader. Open Sleek Host from here instead when you want to share a world.";
        if (!Oldest.TryGetValue(l, out var from)) return $"The mod does not support {t.Loader}.";
        if (t.MinecraftVersion is not { } v || !Plain().IsMatch(v) || !System.Version.TryParse(v, out var have)) return "Only finished Minecraft versions are supported.";
        return have < from ? $"The mod needs Minecraft {from} or newer with {t.Loader}." : null;
    }
    [GeneratedRegex(@"^\d{1,3}\.\d{1,3}(\.\d{1,3})?$")] private static partial Regex Plain();

    /// <summary>Goes by what is inside, so a renamed file is found as well. Only the list of contents is read, not the mods themselves.</summary>
    public static IReadOnlyList<HostFile> Installed(MinecraftTarget t)
    {
        var l = new List<HostFile>();
        foreach (var f in SafeIo.Files(t.Folder(ContentKind.Mod)))
        {
            var on = f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            if (!on && !f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)) continue;
            if (Read(f, on) is { } h) l.Add(h);
        }
        return l;
    }
    /// <summary>The two mod sites do not carry Sleek Host, so SleekHub has to recognise its own file.</summary>
    public static bool Is(string file) => Read(file, true) is not null;
    private static HostFile? Read(string f, bool on)
    {
        try
        {
            if (new FileInfo(f).Length is < 100_000 or > 20_000_000) return null;
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var z = new ZipArchive(s, ZipArchiveMode.Read, true);
            return z.GetEntry(Inside) is null ? null : new HostFile(f, VersionOf(z), on);
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { return null; }
    }
    private static string? VersionOf(Stream s) { using var z = new ZipArchive(s, ZipArchiveMode.Read); return z.GetEntry(Inside) is null ? null : VersionOf(z); }
    private static string? VersionOf(ZipArchive z)
    {
        if (z.GetEntry("fabric.mod.json") is not { Length: < 65536 } e) return null;
        try
        {
            using var s = e.Open();
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Str("version") is { } v && Plain().IsMatch(v) ? v : null;
        }
        catch (JsonException) { return null; }
    }
    public bool IsOlder(HostFile f) => f.Version is not { } v || System.Version.Parse(v) < System.Version.Parse(Version);

    /// <summary>Writes the new file beside the old ones first, so a full disk or a locked folder changes nothing.</summary>
    /// <param name="bin">Moves a file to the Recycle Bin.</param>
    public string Put(MinecraftTarget t, Action<string> bin)
    {
        if (WhyNot(t) is { } no) throw new IOException(no);
        var dir = t.Folder(ContentKind.Mod);
        Directory.CreateDirectory(dir);
        var tmp = System.IO.Path.Combine(dir, $".sleekhub-{Guid.NewGuid():N}.part");
        var dest = System.IO.Path.Combine(dir, FileName);
        try
        {
            File.WriteAllBytes(tmp, _jar.Value);
            foreach (var old in Installed(t)) Take(t, old, bin);
            File.Move(tmp, dest);
        }
        finally { try { File.Delete(tmp); } catch (Exception e) when (SafeIo.IsExpected(e)) { } }
        return dest;
    }
    public static void Take(MinecraftTarget t, HostFile f, Action<string> bin)
    {
        if (!SafeIo.IsInside(f.Path, t.Folder(ContentKind.Mod))) throw new IOException("The file is outside this installation.");
        bin(f.Path);
        var name = System.IO.Path.GetFileName(f.Path);
        if (t.PrismIndex) PrismIndex.Remove(t.Folder(ContentKind.Mod), name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? name[..^9] : name);
    }

    /// <summary>
    /// Puts the mod into packs that have not had it and brings older copies up to date. A pack is seen to once per version, so where the user
    /// took the mod out or turned it off, it stays that way.
    /// </summary>
    /// <param name="seen">Folders seen to before, with the version then. Changed along the way.</param>
    /// <returns>The packs that got it for the first time.</returns>
    public IReadOnlyList<string> Fill(IEnumerable<MinecraftTarget> packs, Dictionary<string, string> seen, Action<string> bin, Action<MinecraftTarget, Exception> failed)
    {
        // A pack that was deleted and made again under its old name is a new one. A drive that is not connected keeps its entries.
        foreach (var gone in seen.Keys.Where(d => !Directory.Exists(d) && System.IO.Path.GetDirectoryName(d) is { } up && (Directory.Exists(up) || System.IO.Path.GetDirectoryName(up) is { } top && Directory.Exists(top))).ToList()) seen.Remove(gone);
        var added = new List<string>();
        foreach (var t in packs)
        {
            var had = seen.TryGetValue(t.GameDir, out var then);
            if (then == Version || WhyNot(t) is not null) continue;
            try
            {
                var there = Installed(t);
                if (there.Count == 0 && !had) { Put(t, bin); added.Add(t.Name); }
                else if (there is [{ Enabled: true } one] && IsOlder(one)) Put(t, bin);
                seen[t.GameDir] = Version;
            }
            catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException or InvalidDataException) { failed(t, e); } // tried again after the next look at the library
        }
        return added;
    }

    /// <summary>The copy that runs on its own. It is written again whenever it is not exactly the one SleekHub carries.</summary>
    public string Copy()
    {
        var f = System.IO.Path.Combine(folder, FileName);
        if (File.Exists(f) && new FileInfo(f).Length == _jar.Value.Length && SHA256.HashData(File.ReadAllBytes(f)).AsSpan().SequenceEqual(SHA256.HashData(_jar.Value))) return f;
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(f, _jar.Value);
        return f;
    }

    /// <summary>The window needs Java 17. The lowest that is new enough is the one most likely to be complete.</summary>
    public static JavaHome? Java(IReadOnlyList<JavaHome> all) => all.Where(j => j.Major >= 17).OrderBy(j => j.Major).FirstOrDefault();

    /// <summary>Finds an invite in whatever was pasted, such as a whole chat message. Null when there is none or a letter got lost.</summary>
    public static string? Invite(string? text)
    {
        if (text is null || text.Length > 20_000) return null;
        foreach (Match m in Shape().Matches(text)) if (IsWhole(m.Groups[1].Value)) return m.Value;
        return null;
    }
    [GeneratedRegex("sleek-join-([A-Za-z0-9_-]{20,600})")] private static partial Regex Shape();

    /// <summary>One, a secret of 16, a fingerprint of 20, up to eight addresses, and two bytes that check the rest.</summary>
    private static bool IsWhole(string s)
    {
        if (!Base64Url.IsValid(s)) return false;
        var b = Base64Url.DecodeFromChars(s);
        const int start = 1 + 16 + 20;
        if (b.Length < start + 3 || b[0] != 1 || b[start] > 8) return false;
        var at = start + 1;
        for (var i = 0; i < b[start]; i++)
        {
            if (at >= b.Length || b[at] is not (4 or 16)) return false;
            at += 1 + b[at] + 2;
        }
        return at + 2 == b.Length && (Crc32(b.AsSpan(0, at)) & 0xFFFF) == (uint)(b[at] << 8 | b[at + 1]);
    }
    private static uint Crc32(ReadOnlySpan<byte> b)
    {
        var c = uint.MaxValue;
        foreach (var x in b)
        {
            c ^= x;
            for (var i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1;
        }
        return ~c;
    }
}
