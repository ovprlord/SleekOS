using System.Text.Json;
using SleekHub.Core.Data;

namespace SleekHub.Core.Minecraft;

/// <summary>Which mods were on and off when the set was saved, by file and by name, because updating a mod changes its file name.</summary>
public sealed record ModSetEntry(string File, string Name, bool On);
public sealed record ModSet(long Id, string Name, IReadOnlyList<ModSetEntry> Mods);
public sealed record ModSetPlan(IReadOnlyList<MinecraftMod> TurnOn, IReadOnlyList<MinecraftMod> TurnOff, IReadOnlyList<string> Missing, int NotInSet);

/// <summary>Named combinations of enabled mods for one installation, for example "Performance only" and "Everything".</summary>
public sealed class ModSets(Database db)
{
    private static string Key(string gameDir) => Path.GetFullPath(gameDir).TrimEnd('\\', '/').ToUpperInvariant();

    public IReadOnlyList<ModSet> All(string gameDir)
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT id, name, mods FROM mod_sets WHERE game_dir=$d ORDER BY name COLLATE NOCASE", null, ("$d", Key(gameDir)));
        using var r = cmd.ExecuteReader();
        var l = new List<ModSet>();
        while (r.Read()) l.Add(new ModSet(r.GetInt64(0), r.GetString(1), JsonSerializer.Deserialize<List<ModSetEntry>>(r.GetString(2)) ?? []));
        return l;
    }

    /// <summary>Saving under a name that exists replaces that set.</summary>
    public void Save(string gameDir, string name, IEnumerable<MinecraftMod> mods)
    {
        using var c = db.Open();
        Database.Exec(c, "INSERT INTO mod_sets(game_dir, name, mods) VALUES($d,$n,$m) ON CONFLICT(game_dir, name) DO UPDATE SET mods=$m", null,
            ("$d", Key(gameDir)), ("$n", name), ("$m", JsonSerializer.Serialize(mods.Select(m => new ModSetEntry(Plain(m.FileName), m.Name, m.Enabled)))));
    }

    public void Remove(long id) { using var c = db.Open(); Database.Exec(c, "DELETE FROM mod_sets WHERE id=$i", null, ("$i", id)); }

    /// <summary>What switching to the set would change. Mods added since it was saved are left as they are.</summary>
    public static ModSetPlan Plan(ModSet set, IReadOnlyList<MinecraftMod> now)
    {
        var left = now.ToList();
        var (on, off, missing) = (new List<MinecraftMod>(), new List<MinecraftMod>(), new List<string>());
        // Exact files first, so that two mods sharing a name cannot take each other's place.
        var rest = new List<ModSetEntry>();
        void Use(ModSetEntry e, MinecraftMod m) { left.Remove(m); if (m.Enabled != e.On) (e.On ? on : off).Add(m); }
        foreach (var e in set.Mods)
            if (left.FirstOrDefault(m => Plain(m.FileName).Equals(e.File, StringComparison.OrdinalIgnoreCase)) is { } m) Use(e, m); else rest.Add(e);
        foreach (var e in rest)
            if (left.FirstOrDefault(m => m.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase)) is { } m) Use(e, m); else if (e.On) missing.Add(e.Name);
        return new ModSetPlan(on, off, missing, left.Count);
    }

    private static string Plain(string f) => f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? f[..^".disabled".Length] : f;
}
