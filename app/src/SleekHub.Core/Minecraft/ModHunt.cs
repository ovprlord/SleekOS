using System.Text.Json;
using SleekHub.Core.Data;

namespace SleekHub.Core.Minecraft;

public enum HuntEnd { None, Found, Several }

/// <summary>Where a search stands. File names are without ".disabled", so they stay the same while mods go on and off.</summary>
public sealed record HuntState
{
    /// <summary>Every mod that was on when the search began. Only these are ever touched.</summary>
    public required IReadOnlyList<string> Original { get; init; }
    public required IReadOnlyList<string> Suspects { get; init; }
    /// <summary>Off for the coming try, or for good once the culprit is known.</summary>
    public IReadOnlyList<string> Off { get; init; } = [];
    public int Round { get; init; } = 1;
    public DateTime RoundUtc { get; init; }
    public HuntEnd End { get; init; }
}

/// <summary>
/// Finds the mod behind a crash. Each try turns off some of the suspects, with whatever needs them, and leaves everything else on. If the game
/// then works, the culprit is among those that are off; if not, it is still on. Keeping the rest on also finds one of two mods that only clash together.
/// </summary>
public static class ModHunt
{
    /// <param name="needs">For each mod file, the files it needs.</param>
    public static HuntState Start(IReadOnlyList<string> on, IReadOnlyDictionary<string, IReadOnlySet<string>> needs, DateTime now) => Next(new HuntState { Original = on, Suspects = on, RoundUtc = now }, needs);

    public static HuntState Answer(HuntState s, bool works, IReadOnlyDictionary<string, IReadOnlySet<string>> needs, DateTime now)
    {
        if (s.End != HuntEnd.None) return s;
        var off = s.Off.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = s.Suspects.Where(m => off.Contains(m) == works).ToList();
        // Still crashing with every last suspect off: it takes more than one mod, or it is not a mod at all.
        if (left.Count == 0) return s with { End = HuntEnd.Several, Off = [] };
        // It works, and there is nothing smaller to try.
        if (works && (left.Count == 1 || Split(left, needs) is null)) return s with { Suspects = left, End = HuntEnd.Found, Off = Off(left, s.Original, needs) };
        return Next(s with { Suspects = left, Round = s.Round + 1, RoundUtc = now }, needs);
    }

    private static HuntState Next(HuntState s, IReadOnlyDictionary<string, IReadOnlySet<string>> needs)
    {
        var off = Split(s.Suspects, needs) ?? s.Suspects;
        return s with { Off = Off(off, s.Original, needs) };
    }

    /// <summary>About half of the suspects, or null when they cannot be told apart because each needs the other.</summary>
    private static IReadOnlyList<string>? Split(IReadOnlyList<string> suspects, IReadOnlyDictionary<string, IReadOnlySet<string>> needs)
    {
        if (suspects.Count < 2) return null;
        var take = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in suspects.Select(m => WithDependents([m], suspects, needs)).OrderBy(g => g.Count))
        {
            var more = g.Where(m => !take.Contains(m)).ToList();
            if (more.Count == 0) continue;
            if (take.Count > 0 && take.Count + more.Count > (suspects.Count + 1) / 2) break;
            take.UnionWith(more);
        }
        return take.Count < suspects.Count ? [.. take] : null;
    }

    private static IReadOnlyList<string> Off(IReadOnlyList<string> mods, IReadOnlyList<string> original, IReadOnlyDictionary<string, IReadOnlySet<string>> needs) { var w = WithDependents(mods, original, needs); return [.. original.Where(w.Contains)]; }

    private static HashSet<string> WithDependents(IEnumerable<string> mods, IReadOnlyList<string> among, IReadOnlyDictionary<string, IReadOnlySet<string>> needs)
    {
        var set = new HashSet<string>(mods, StringComparer.OrdinalIgnoreCase);
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var m in among) if (!set.Contains(m) && needs.TryGetValue(m, out var n) && n.Any(set.Contains)) grew = set.Add(m);
        }
        return set;
    }

    /// <summary>The most tries it can still take.</summary>
    public static int TriesLeft(HuntState s) => (int)Math.Ceiling(Math.Log2(Math.Max(1, s.Suspects.Count))) + 1;

    public static string Plain(string file) => file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? file[..^".disabled".Length] : file;

    /// <summary>Turns mods on and off to match. If one cannot be changed, those already changed are put back.</summary>
    public static void Apply(IReadOnlyList<MinecraftMod> mods, IReadOnlyCollection<string> original, IReadOnlyCollection<string> off)
    {
        var (mine, stay) = (original.ToHashSet(StringComparer.OrdinalIgnoreCase), off.ToHashSet(StringComparer.OrdinalIgnoreCase));
        var changed = new List<MinecraftMod>();
        try
        {
            foreach (var m in mods.Where(m => mine.Contains(Plain(m.FileName))))
            {
                var on = !stay.Contains(Plain(m.FileName));
                if (m.Enabled != on) changed.Add(PrismService.SetModEnabled(m, on));
            }
        }
        catch
        {
            foreach (var m in changed) try { PrismService.SetModEnabled(m, !m.Enabled); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
            throw;
        }
    }

    // ---------- remembered, because the game (or the PC) may be restarted in between ----------

    private static string Key(string gameDir) => "hunt:" + Path.GetFullPath(gameDir).TrimEnd('\\', '/').ToUpperInvariant();
    public static HuntState? Load(Database db, string gameDir)
    {
        using var c = db.Open();
        try { return Database.Scalar(c, "SELECT value FROM settings WHERE key=$k", null, ("$k", Key(gameDir))) is string j ? JsonSerializer.Deserialize<HuntState>(j) : null; }
        catch (JsonException) { return null; }
    }
    public static void Save(Database db, string gameDir, HuntState? s)
    {
        using var c = db.Open();
        if (s is null) Database.Exec(c, "DELETE FROM settings WHERE key=$k", null, ("$k", Key(gameDir)));
        else Database.Exec(c, "INSERT OR REPLACE INTO settings(key, value) VALUES($k,$v)", null, ("$k", Key(gameDir)), ("$v", JsonSerializer.Serialize(s)));
    }

    /// <summary>A crash report written after this try began, if there is one.</summary>
    public static string? CrashSince(string gameDir, DateTime utc) =>
        SafeIo.Files(Path.Combine(gameDir, "crash-reports"), "*.txt").Concat(SafeIo.Files(gameDir, "hs_err_pid*.log")).Where(f => { try { return File.GetLastWriteTimeUtc(f) > utc; } catch (Exception e) when (SafeIo.IsExpected(e)) { return false; } }).OrderDescending().FirstOrDefault();
}
