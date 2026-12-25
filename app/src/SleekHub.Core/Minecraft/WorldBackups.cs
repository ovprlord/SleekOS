using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SleekHub.Core.Minecraft;

public sealed record WorldBackup(string Path, string WorldFolder, DateTime CreatedUtc, long SizeBytes, bool Automatic);

/// <summary>
/// Zip copies of Minecraft worlds. Restoring always makes a new world next to the old one, so nothing is ever overwritten.
/// Only automatic backups are thinned out; ones the user made stay until the user removes them.
/// </summary>
public sealed class WorldBackups(string root, IAppLog log)
{
    public const int KeepAutomatic = 5;
    private const string Stamp = "yyyyMMdd-HHmmss";

    private string FolderFor(string gameDir, string world)
    {
        // Two instances can hold a world with the same name, so the folder also carries a short hash of the instance path.
        var full = Path.GetFullPath(gameDir).TrimEnd('\\', '/').ToUpperInvariant();
        return Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..12], CheckName(world));
    }

    private static string CheckName(string world) =>
        world.Length > 0 && world is not ("." or "..") && world.IndexOfAny(['/', '\\', ':']) < 0 ? world : throw new ArgumentException("That is not a world folder name.");

    public IReadOnlyList<WorldBackup> List(string gameDir, string world)
    {
        var l = new List<WorldBackup>();
        foreach (var f in SafeIo.Files(FolderFor(gameDir, world), "*.zip"))
        {
            var n = Path.GetFileNameWithoutExtension(f);
            var auto = n.EndsWith("-auto", StringComparison.Ordinal);
            if (n.Length < Stamp.Length || !DateTime.TryParseExact(n[..Stamp.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) continue;
            try { l.Add(new WorldBackup(f, world, at, new FileInfo(f).Length, auto)); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
        return [.. l.OrderByDescending(b => b.CreatedUtc)];
    }

    public WorldBackup Create(string gameDir, string world, bool automatic, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var source = Path.Combine(gameDir, "saves", CheckName(world));
        if (!File.Exists(Path.Combine(source, "level.dat"))) throw new IOException("This folder has no level.dat, so it is not a complete world.");
        // session.lock is Minecraft's own marker for an open world; it holds no data and may be locked.
        var files = FolderZip.Files(source).Where(f => !f.Name.Equals("session.lock", StringComparison.OrdinalIgnoreCase)).ToList();
        var dir = FolderFor(gameDir, world);

        // Names are times, and the newest backup must also have the newest name, even for two in the same second.
        var now = DateTime.UtcNow;
        if (List(gameDir, world).FirstOrDefault() is { } newest && newest.CreatedUtc.AddSeconds(1) > now) now = newest.CreatedUtc.AddSeconds(1);
        var name = Path.Combine(dir, now.ToString(Stamp, CultureInfo.InvariantCulture) + (automatic ? "-auto" : "") + ".zip");
        var total = FolderZip.Pack(source, files, name, [".mca"], progress, ct); // region files are compressed already
        log.Info($"Backed up world {world} ({Format.Bytes(total)})");
        if (automatic) foreach (var old in List(gameDir, world).Where(b => b.Automatic).Skip(KeepAutomatic)) TryDelete(old.Path);
        return new WorldBackup(name, world, now, new FileInfo(name).Length, automatic);
    }

    /// <returns>The folder name of the new world.</returns>
    public string Restore(WorldBackup b, string gameDir, CancellationToken ct = default)
    {
        var saves = Path.Combine(gameDir, "saves");
        var name = $"{CheckName(b.WorldFolder)} (backup {b.CreatedUtc.ToLocalTime():yyyy-MM-dd HH.mm})";
        var dest = Path.Combine(saves, name);
        for (var n = 2; Directory.Exists(dest); n++) dest = Path.Combine(saves, $"{name} {n}");
        var tmp = Path.Combine(saves, ".sleekhub-restore-" + Guid.NewGuid().ToString("N"));
        FolderZip.Unpack(b.Path, tmp, ct);
        try
        {
            if (!File.Exists(Path.Combine(tmp, "level.dat"))) throw new InvalidDataException("The backup has no level.dat.");
            Directory.Move(tmp, dest);
        }
        catch { try { Directory.Delete(tmp, true); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
        log.Info($"Restored world {b.WorldFolder} as {Path.GetFileName(dest)}");
        return Path.GetFileName(dest);
    }

    /// <summary>Worlds that changed since a play session began.</summary>
    public static IReadOnlyList<string> ChangedSince(string gameDir, DateTime utc) =>
        [.. SafeIo.Dirs(Path.Combine(gameDir, "saves")).Where(d => { var f = new FileInfo(Path.Combine(d, "level.dat")); return f.Exists && f.LastWriteTimeUtc >= utc; }).Select(d => Path.GetFileName(d)!)];

    private static void TryDelete(string f) { try { File.Delete(f); } catch (Exception e) when (SafeIo.IsExpected(e)) { } }
}
