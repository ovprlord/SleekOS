using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Text;

namespace SleekHub.Core.CounterStrike;

public sealed record CsAccount(string Id, string Name, string Dir) { public override string ToString() => Name; }
public sealed record CsProfile(string Dir, string Name, DateTime SavedUtc, int Files, bool Automatic);

/// <summary>
/// The few places SleekHub works with Counter-Strike 2, all of them with the game closed: the user's own settings, their recordings and one practice file with a name of its own.
/// Nothing here looks at the running game, and no file of the game itself is ever changed.
/// </summary>
public sealed partial class CsFiles(SteamScanner steam, string folder)
{
    public const string AppId = "730", Mark = "// Made by SleekHub", PracticeName = "sleekhub_practice.cfg";
    private const long MaxFile = 4 << 20;

    /// <returns>The folder game\csgo, or null when the game is not installed.</returns>
    public string? Game()
    {
        if (steam.FindSteam() is not { } s) return null;
        foreach (var lib in SteamScanner.LibraryFolders(s))
        {
            if (SafeIo.ReadText(Path.Combine(lib, "steamapps", $"appmanifest_{AppId}.acf")) is not { } t) continue;
            var dir = Path.Combine(lib, "steamapps", "common", Vdf.Parse(t)["AppState"]?.Str("installdir") ?? "Counter-Strike Global Offensive", "game", "csgo");
            if (Directory.Exists(dir)) return dir;
        }
        return null;
    }

    public IReadOnlyList<CsAccount> Accounts()
    {
        if (steam.FindSteam() is not { } s) return [];
        return [.. SafeIo.Dirs(Path.Combine(s, "userdata")).Select(u => (u, dir: Path.Combine(u, AppId, "local", "cfg"))).Where(x => SettingFiles(x.dir).Count > 0)
            .OrderByDescending(x => SettingFiles(x.dir).Max(File.GetLastWriteTimeUtc))
            .Select(x => new CsAccount(Path.GetFileName(x.u), Config(x.u)?.Path("UserLocalConfigStore", "friends")?.Str("PersonaName") is { Length: > 0 } n ? n : $"Steam account {Path.GetFileName(x.u)}", x.dir))];
    }
    private static VdfNode? Config(string user) => SafeIo.ReadText(Path.Combine(user, "config", "localconfig.vdf")) is { } t ? Vdf.Parse(t) : null;

    /// <summary>What Steam starts the game with now, for each account that has it. Read only: Steam keeps these in memory and would undo a change.</summary>
    public IReadOnlyList<(string Account, string Options)> LaunchOptions()
    {
        if (steam.FindSteam() is not { } s) return [];
        var l = new List<(string, string)>();
        foreach (var u in SafeIo.Dirs(Path.Combine(s, "userdata")))
        {
            if (Config(u) is not { } c || c.Path("UserLocalConfigStore", "Software", "Valve", "Steam", "apps", AppId) is not { } app) continue;
            l.Add((c.Path("UserLocalConfigStore", "friends")?.Str("PersonaName") ?? $"Steam account {Path.GetFileName(u)}", app.Str("LaunchOptions")?.Trim() ?? ""));
        }
        return l;
    }

    // ---------- settings ----------

    private static List<string> SettingFiles(string dir) => [.. SafeIo.Files(dir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".vcfg" or ".txt" or ".cfg" && new FileInfo(f).Length is > 0 and <= MaxFile)];

    public IReadOnlyList<CsProfile> Profiles() => [.. SafeIo.Dirs(folder).Select(d => (d, n: SettingFiles(d).Count, name: Path.GetFileName(d))).Where(x => x.n > 0)
        .Select(x => new CsProfile(x.d, x.name, Directory.GetCreationTimeUtc(x.d), x.n, x.name.StartsWith(Before, StringComparison.Ordinal))).OrderBy(p => p.Automatic).ThenByDescending(p => p.SavedUtc)];
    private const string Before = "Before ";

    public CsProfile Save(CsAccount a, string name)
    {
        var files = SettingFiles(a.Dir);
        if (files.Count == 0) throw new IOException("Counter-Strike has not saved any settings on this PC yet.");
        var dir = Free(Clean(name) is { Length: > 0 } n ? n : "My settings");
        Directory.CreateDirectory(dir);
        try { foreach (var f in files) File.Copy(f, Path.Combine(dir, Path.GetFileName(f))); }
        catch { Directory.Delete(dir, true); throw; }
        return new(dir, Path.GetFileName(dir), DateTime.UtcNow, files.Count, false);
    }

    /// <summary>Saves what is there now, then puts the copy in its place. If a file cannot be written the old ones come back.</summary>
    /// <returns>The safety copy, or null when there was nothing to keep.</returns>
    public CsProfile? Load(CsProfile p, CsAccount a)
    {
        var files = SettingFiles(p.Dir);
        if (files.Count == 0 || !SafeIo.IsInside(p.Dir, folder)) throw new IOException("This copy is empty or gone.");
        if (!Directory.Exists(a.Dir)) throw new IOException("The game's settings folder is gone. Start the game once, then try again.");
        var kept = SettingFiles(a.Dir).Count > 0 ? Save(a, $"{Before}{(p.Automatic ? "going back" : p.Name)}") : null;
        try { foreach (var f in files) File.Copy(f, Path.Combine(a.Dir, Path.GetFileName(f)), true); }
        catch (Exception e) when (SafeIo.IsExpected(e) && kept is not null)
        {
            foreach (var f in SettingFiles(kept.Dir)) try { File.Copy(f, Path.Combine(a.Dir, Path.GetFileName(f)), true); } catch (Exception x) when (SafeIo.IsExpected(x)) { }
            throw new IOException($"{e.Message} Your settings from before are still saved as \"{kept.Name}\".", e);
        }
        return kept;
    }
    public CsProfile Rename(CsProfile p, string name)
    {
        if (!SafeIo.IsInside(p.Dir, folder)) throw new IOException("This copy is gone.");
        if (Clean(name) is not { Length: > 0 } n || n == p.Name) return p;
        var dir = Free(n);
        Directory.Move(p.Dir, dir);
        return p with { Dir = dir, Name = Path.GetFileName(dir), Automatic = false };
    }
    private string Free(string name)
    {
        var d = Path.Combine(folder, name);
        for (var i = 2; Directory.Exists(d); i++) d = Path.Combine(folder, $"{name} {i}");
        return d;
    }
    private static string Clean(string name)
    {
        var n = new string([.. name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '(' or ')').Take(60)]).Trim();
        return Reserved().IsMatch(n) ? "My " + n : n;
    }
    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)$", RegexOptions.IgnoreCase)] private static partial Regex Reserved();

    // ---------- practice ----------

    public static string PracticePath(string game) => Path.Combine(game, "cfg", PracticeName);
    /// <summary>Only ever a new file with SleekHub's own name, or one it made before.</summary>
    public static void WritePractice(string game, Practice p)
    {
        var f = PracticePath(game);
        if (!Directory.Exists(Path.GetDirectoryName(f))) throw new IOException("The game's cfg folder was not found.");
        if (File.Exists(f) && !(SafeIo.ReadText(f)?.StartsWith(Mark, StringComparison.Ordinal) ?? false)) throw new IOException($"There is already a file called {PracticeName} that SleekHub did not make, so it was left alone.");
        File.WriteAllText(f, p.File());
    }

    // ---------- recordings ----------

    public static IReadOnlyList<Demo> Demos(string game, CancellationToken ct = default)
    {
        var l = new List<Demo>();
        foreach (var (dir, before) in new[] { (game, ""), (Path.Combine(game, "replays"), "replays/") })
            foreach (var f in SafeIo.Files(dir, "*.dem"))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var i = new FileInfo(f);
                    DemoInfo? info;
                    using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) info = DemoFile.Read(s);
                    var name = Path.GetFileNameWithoutExtension(f);
                    l.Add(new(f, name, i.Length, i.LastWriteTimeUtc, info, $"playdemo \"{before}{name}\""));
                }
                catch (Exception e) when (SafeIo.IsExpected(e)) { }
            }
        return [.. l.OrderByDescending(d => d.WhenUtc)];
    }
    public static string RenameDemo(Demo d, string name)
    {
        if (Clean(name) is not { Length: > 0 } n) throw new IOException("Type a name with letters or numbers.");
        var f = Path.Combine(Path.GetDirectoryName(d.Path)!, n + ".dem");
        if (string.Equals(f, d.Path, StringComparison.Ordinal)) return f;
        if (File.Exists(f) && !string.Equals(f, d.Path, StringComparison.OrdinalIgnoreCase)) throw new IOException($"There is already a demo called {n}.");
        File.Move(d.Path, f);
        // Valve keeps details about a downloaded match next to it, under the same name.
        if (File.Exists(d.Path + ".info") && !File.Exists(f + ".info")) File.Move(d.Path + ".info", f + ".info");
        return f;
    }
}
