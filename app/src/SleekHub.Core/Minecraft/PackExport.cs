using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Minecraft;

[Flags] public enum PackParts { None = 0, ModSettings = 1, ResourcePacks = 2, Shaders = 4, Servers = 8, GameSettings = 16 }
/// <param name="Linked">Mods that friends download from Modrinth themselves.</param>
/// <param name="Included">Files Modrinth does not know, so they are inside the pack.</param>
public sealed record PackResult(string Path, long SizeBytes, int Linked, IReadOnlyList<string> Included);

/// <summary>
/// Writes a modpack in Modrinth's open .mrpack format, which Prism Launcher, the Modrinth app and others import. Mods from Modrinth are only
/// named with their address and checksum, so the file stays small and nobody's work is copied around.
/// </summary>
public static class PackExport
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string? LoaderKey(string? loader) => loader switch { "Fabric" => "fabric-loader", "Quilt" => "quilt-loader", "Forge" => "forge", "NeoForge" => "neoforge", _ => null };

    public static PackResult Write(string dest, string name, string version, PrismInstance x, IReadOnlyCollection<KnownFile> known, PackParts parts, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var minecraft = x.MinecraftVersion ?? throw new IOException("This instance does not say which Minecraft version it uses.");
        var needs = new Dictionary<string, string> { ["minecraft"] = minecraft };
        if (LoaderKey(x.Loader) is { } key) needs[key] = x.LoaderVersion ?? throw new IOException($"This instance does not say which {x.Loader} version it uses.");

        var game = x.GameDir;
        var links = new List<object>();
        var inside = new List<(string File, string Entry)>();
        var included = new List<string>();
        void Content(IEnumerable<string> files, string folder)
        {
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                var entry = folder + "/" + Path.GetFileName(f);
                var k = known.FirstOrDefault(k => Path.GetFullPath(k.Path).Equals(Path.GetFullPath(f), StringComparison.OrdinalIgnoreCase) && k.Current.Source == ModSource.Modrinth);
                if (k?.Current.Url is { } url && ModManager.IsAllowedUrl(url))
                {
                    progress?.Report("Checking " + Path.GetFileName(f));
                    var (sha1, sha512, size) = Hash(f);
                    links.Add(new { path = entry, hashes = new { sha1, sha512 }, env = new { client = "required", server = "required" }, downloads = new[] { url }, fileSize = size });
                }
                else { inside.Add((f, entry)); included.Add(Path.GetFileName(f)); }
            }
        }
        void Tree(string folder, Func<string, bool>? skip = null)
        {
            var root = Path.Combine(game, folder);
            if (!Directory.Exists(root)) return;
            foreach (var f in FolderZip.Files(root)) if (skip?.Invoke(f.FullName) != true) inside.Add((f.FullName, Path.GetRelativePath(game, f.FullName).Replace('\\', '/')));
        }
        void Packs(string folder)
        {
            var root = Path.Combine(game, folder);
            Content(SafeIo.Files(root, "*.zip"), folder);
            foreach (var d in SafeIo.Dirs(root).Where(d => !Path.GetFileName(d).StartsWith('.'))) Tree(folder + "/" + Path.GetFileName(d));
            foreach (var t in SafeIo.Files(root, "*.txt")) inside.Add((t, folder + "/" + Path.GetFileName(t))); // a shader's saved settings
        }

        Content(SafeIo.Files(Path.Combine(game, "mods"), "*.jar").Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)), "mods"); // mods that are off stay home
        if (parts.HasFlag(PackParts.ModSettings)) Tree("config");
        if (parts.HasFlag(PackParts.ResourcePacks)) Packs("resourcepacks");
        if (parts.HasFlag(PackParts.Shaders)) Packs("shaderpacks");
        foreach (var (part, file) in new[] { (PackParts.Servers, "servers.dat"), (PackParts.GameSettings, "options.txt") })
            if (parts.HasFlag(part) && File.Exists(Path.Combine(game, file))) inside.Add((Path.Combine(game, file), file));

        progress?.Report("Writing the pack…");
        var tmp = dest + ".part";
        try
        {
            using (var zip = new ZipArchive(File.Create(tmp), ZipArchiveMode.Create)) // replaces what a stopped export may have left
            {
                using (var w = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open(), new UTF8Encoding(false)))
                    w.Write(JsonSerializer.Serialize(new { formatVersion = 1, game = "minecraft", versionId = version, name, files = links, dependencies = needs }, Json));
                foreach (var (f, entry) in inside)
                {
                    ct.ThrowIfCancellationRequested();
                    using var i = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var o = zip.CreateEntry("overrides/" + entry, Path.GetExtension(f).ToLowerInvariant() is ".jar" or ".zip" ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
                    i.CopyTo(o);
                }
            }
            File.Move(tmp, dest, true);
        }
        catch { try { File.Delete(tmp); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
        return new PackResult(dest, new FileInfo(dest).Length, links.Count, included);
    }

    private static (string Sha1, string Sha512, long Size) Hash(string file)
    {
        using var a = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var b = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[1 << 17];
        for (int n; (n = s.Read(buf)) > 0;) { a.AppendData(buf, 0, n); b.AppendData(buf, 0, n); }
        return (Convert.ToHexStringLower(a.GetHashAndReset()), Convert.ToHexStringLower(b.GetHashAndReset()), s.Length);
    }
}
