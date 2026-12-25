using System.Globalization;
using SleekHub.Core.Data;

namespace SleekHub.Core.Games;

public sealed record SaveFolder(string Path, bool Automatic);
public sealed record SaveBackup(string Path, DateTime CreatedUtc, long SizeBytes, bool Automatic);

/// <summary>
/// Zip copies of a game's save folder. The user confirms which folder that is; SleekHub only suggests ones that match the game's name.
/// </summary>
public sealed class GameSaves(Database db, KnownPaths paths, string root, IAppLog log)
{
    public const int KeepAutomatic = 10;
    private const string Stamp = "yyyyMMdd-HHmmss";
    private const long TooLarge = 20L << 30;

    // ---------- which folder ----------

    public SaveFolder? Folder(long game)
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT folder, auto FROM game_saves WHERE game_id=$g", null, ("$g", game));
        using var r = cmd.ExecuteReader();
        return r.Read() ? new SaveFolder(r.GetString(0), r.GetInt64(1) != 0) : null;
    }

    public void SetFolder(long game, SaveFolder? f)
    {
        using var c = db.Open();
        if (f is null) Database.Exec(c, "DELETE FROM game_saves WHERE game_id=$g", null, ("$g", game));
        else Database.Exec(c, "INSERT INTO game_saves(game_id, folder, auto) VALUES($g,$f,$a) ON CONFLICT(game_id) DO UPDATE SET folder=$f, auto=$a", null, ("$g", game), ("$f", f.Path), ("$a", f.Automatic ? 1 : 0));
    }

    /// <summary>Why a folder cannot be used, or null. A folder shared by everything would be backed up, and worse, restored, as a whole.</summary>
    public string? Problem(string folder)
    {
        string p;
        try { p = Path.GetFullPath(folder).TrimEnd('\\', '/'); } catch (Exception e) when (SafeIo.IsExpected(e)) { return "That is not a folder."; }
        if (!Directory.Exists(p)) return "That folder does not exist.";
        if (Path.GetDirectoryName(p) is null) return "Choose the game's own folder, not a whole drive.";
        if (Same(p, paths.WindowsDir) || SafeIo.IsInside(p, paths.WindowsDir)) return "That folder belongs to Windows.";
        string[] shared = [.. Roots().Select(r => r.Dir), paths.UserProfile, Path.Combine(paths.UserProfile, "Desktop"), Path.Combine(paths.UserProfile, "Downloads"), Path.Combine(paths.UserProfile, "AppData"), paths.ProgramData, paths.ProgramFiles, paths.ProgramFilesX86, root];
        return shared.Any(s => Same(p, s) || SafeIo.IsInside(s, p)) ? "Other apps keep their files in that folder too. Choose the game's own folder inside it." : null;
    }
    private static bool Same(string a, string b) => a.TrimEnd('\\', '/').Equals(b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private IEnumerable<(string Dir, int Depth)> Roots()
    {
        var docs = Path.Combine(paths.UserProfile, "Documents");
        // Company folders come first in AppData, so look one level further there.
        return [(Path.Combine(paths.UserProfile, "Saved Games"), 2), (Path.Combine(docs, "My Games"), 2), (docs, 2), (Path.Combine(paths.UserProfile, "AppData", "LocalLow"), 2), (paths.LocalAppData, 2), (paths.RoamingAppData, 2)];
    }

    /// <summary>Folders named like the game, in the places games usually keep saves. Best guesses first; none is used until the user says so.</summary>
    /// <param name="steam">Steam's own folder, where games using its cloud keep their files.</param>
    public IReadOnlyList<string> Suggest(Game g, string? steam = null, CancellationToken ct = default)
    {
        var names = new[] { g.DetectedTitle, g.Title, g.InstallDir is { } d ? Path.GetFileName(d.TrimEnd('\\', '/')) : null, ExeName(g.ExePath) }.OfType<string>().Select(Key).Where(k => k.Length > 2).ToHashSet();
        var found = new List<string>();
        void Look(string dir, int depth)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var s in SafeIo.Dirs(dir))
            {
                if (names.Contains(Key(Path.GetFileName(s)))) Add(s);
                else if (depth > 1) Look(s, depth - 1);
            }
        }
        void Add(string s)
        {
            // Unreal games keep logs and settings next to their saves.
            foreach (var inner in new[] { Path.Combine(s, "Saved", "SaveGames"), Path.Combine(s, "SaveGames"), Path.Combine(s, "Saves"), Path.Combine(s, "Save"), s })
                if (Directory.Exists(inner)) { if (Problem(inner) is null && !found.Contains(inner, StringComparer.OrdinalIgnoreCase)) found.Add(inner); break; }
        }
        if (g.Platform == GamePlatform.Steam && steam is not null)
            foreach (var u in SafeIo.Dirs(Path.Combine(steam, "userdata")))
                if (Path.Combine(u, g.PlatformId, "remote") is var r && Directory.Exists(r) && SafeIo.Files(r).Length + SafeIo.Dirs(r).Length > 0) found.Add(r);
        foreach (var (dir, depth) in Roots()) Look(dir, depth);
        if (g.InstallDir is { } i) foreach (var n in new[] { "SaveGames", "Saves", "Save", "savegame", "savedata" }) if (Path.Combine(i, n) is var p && Directory.Exists(p) && !found.Contains(p, StringComparer.OrdinalIgnoreCase)) found.Add(p);
        return found;
    }

    private static string? ExeName(string? exe) => exe is null ? null : Path.GetFileNameWithoutExtension(exe).Replace("-Win64-Shipping", "", StringComparison.OrdinalIgnoreCase).Replace("-WinGDK-Shipping", "", StringComparison.OrdinalIgnoreCase);
    private static string Key(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    // ---------- backups ----------

    /// <summary>Backups belong to the folder they came from, not to a number in the database, so they can never be put into another game's saves.</summary>
    private string Dir(string folder)
    {
        var p = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(p.ToUpperInvariant())))[..12];
        return Path.Combine(root, $"{Path.GetFileName(p)} {hash}");
    }

    public IReadOnlyList<SaveBackup> List(long game)
    {
        var l = new List<SaveBackup>();
        if (Folder(game) is not { } from) return l;
        foreach (var f in SafeIo.Files(Dir(from.Path), "*.zip"))
        {
            var n = Path.GetFileNameWithoutExtension(f);
            if (n.Length < Stamp.Length || !DateTime.TryParseExact(n[..Stamp.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) continue;
            try { l.Add(new SaveBackup(f, at, new FileInfo(f).Length, n.EndsWith("-auto", StringComparison.Ordinal))); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
        return [.. l.OrderByDescending(b => b.CreatedUtc)];
    }

    /// <param name="since">Only make a backup if something changed after this time.</param>
    public SaveBackup? Create(long game, bool automatic, DateTime? since = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var folder = Folder(game)?.Path ?? throw new IOException("Choose the save folder first.");
        if (Problem(folder) is { } why) throw new IOException(why);
        var files = FolderZip.Files(folder);
        if (files.Count == 0) { if (automatic) return null; throw new IOException("The save folder is empty."); }
        if (since is { } t && !files.Any(f => f.LastWriteTimeUtc >= t)) return null;
        if (files.Sum(f => f.Length) > TooLarge) throw new IOException("This folder holds more than 20 GB, so it is probably not just saves. Choose a smaller folder.");
        var now = DateTime.UtcNow;
        if (List(game).FirstOrDefault() is { } newest && newest.CreatedUtc.AddSeconds(1) > now) now = newest.CreatedUtc.AddSeconds(1);
        var name = Path.Combine(Dir(folder), now.ToString(Stamp, CultureInfo.InvariantCulture) + (automatic ? "-auto" : "") + ".zip");
        var size = FolderZip.Pack(folder, files, name, null, progress, ct);
        log.Info($"Backed up {files.Count} save files ({Format.Bytes(size)}) from {folder}");
        if (automatic) foreach (var old in List(game).Where(b => b.Automatic).Skip(KeepAutomatic)) try { File.Delete(old.Path); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
        return new SaveBackup(name, now, new FileInfo(name).Length, automatic);
    }

    /// <summary>Puts a backup in place of the current saves. Those are backed up first, and moved aside whole rather than deleted.</summary>
    /// <returns>Where the previous folder went, or null when there was none.</returns>
    public string? Restore(long game, SaveBackup b, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var folder = Folder(game)?.Path.TrimEnd('\\', '/') ?? throw new IOException("Choose the save folder first.");
        var there = Directory.Exists(folder);
        if (there && Problem(folder) is { } why) throw new IOException(why);
        if (there && FolderZip.Files(folder).Count > 0) Create(game, false, null, progress, ct);
        progress?.Report("Restoring…");
        var tmp = folder + ".sleekhub-" + Guid.NewGuid().ToString("N")[..8];
        FolderZip.Unpack(b.Path, tmp, ct);
        string? aside = null;
        try
        {
            if (there)
            {
                aside = $"{folder} before restore {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
                Directory.Move(folder, aside);
            }
            try { Directory.Move(tmp, folder); }
            catch { if (aside is not null) Directory.Move(aside, folder); throw; }
        }
        catch { try { Directory.Delete(tmp, true); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
        log.Info($"Restored saves of {b.CreatedUtc:u} into {folder}");
        return aside;
    }
}
