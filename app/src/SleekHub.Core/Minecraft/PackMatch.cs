using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Minecraft;

/// <param name="Source">Null when neither site knew the file.</param>
public sealed record ListedMod(string Name, string? Version, string File, string Sha512, ModSource? Source, string? ProjectId, string? VersionId);
/// <summary>The mods of one installation in a form that can be sent to a friend: names, versions, numbers of the two sites and checksums. No paths, no account, no name of a person.</summary>
public sealed record PackList(string Name, string Minecraft, string Loader, IReadOnlyList<ListedMod> Mods);

/// <summary>An installation with the files behind its list.</summary>
/// <param name="Files">In the order of the list.</param>
/// <param name="Off">Mods that are there but turned off. They are not on the list, since the game does not load them.</param>
public sealed record PackSide(MinecraftTarget Target, PackList List, IReadOnlyList<MinecraftMod> Files, IReadOnlyList<(ListedMod Mod, MinecraftMod File)> Off, IReadOnlyList<KnownFile> Known, IReadOnlyList<string> Problems);

public enum MatchKind { Same, Different, OffHere, OnlyThem, OnlyYou }
/// <param name="File">The user's file, or null when the friend alone has the mod.</param>
public sealed record MatchRow(MatchKind Kind, ListedMod Mod, ListedMod? Theirs, MinecraftMod? File)
{
    public bool Fixable => Kind is MatchKind.Different or MatchKind.OffHere or MatchKind.OnlyThem;
}

public sealed record MatchStep(MatchRow Row, ModProject? Project, ModFile? File);
/// <param name="Extra">Mods that the new ones need and that neither side has.</param>
/// <param name="Lost">What could not be found, with the reason and a page to look at.</param>
public sealed record MatchPlan(IReadOnlyList<MatchStep> Steps, IReadOnlyList<InstallStep> Extra, IReadOnlyList<(string Name, string Why, string Url)> Lost)
{
    public long Bytes => Steps.Sum(s => s.File?.Size ?? 0) + Extra.Sum(e => e.File.Size);
}

/// <summary>Compares the mods of two installations and works out how to make one like the other.</summary>
public static partial class PackMatch
{
    public const string Extension = ".sleekpack";
    private const int MaxMods = 1000, MaxText = 200;
    private const long MaxFile = 2 << 20;

    // ---------- the list ----------

    public static async Task<PackSide> ReadAsync(ModManager mods, MinecraftTarget t, CancellationToken ct)
    {
        var (all, sums) = await Task.Run(() =>
        {
            // Sleek Host only connects players. It does not have to match, and is not on the sites.
            var host = SleekHost.Installed(t).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var l = PrismService.ReadGameDir(t.GameDir, ct).Mods.Where(m => !host.Contains(m.FilePath)).Take(MaxMods).ToList();
            var s = new Dictionary<string, string>();
            foreach (var m in l)
            {
                ct.ThrowIfCancellationRequested();
                try { using var f = new FileStream(m.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); s[m.FilePath] = Convert.ToHexStringLower(SHA512.HashData(f)); }
                catch (Exception e) when (SafeIo.IsExpected(e)) { }
            }
            return (l.Where(m => s.ContainsKey(m.FilePath)).ToList(), s);
        }, ct);
        var inv = await mods.IdentifyAsync([.. all.Select(m => m.FilePath)], ct);
        var known = inv.Known.GroupBy(k => k.Path).ToDictionary(g => g.Key, g => g.First().Current);
        ListedMod Listed(MinecraftMod m)
        {
            var k = known.GetValueOrDefault(m.FilePath);
            return new(Cut(m.Name), m.Version is { } v ? Cut(v) : k is null ? null : Cut(k.VersionName), Cut(Plain(m.FileName)), sums[m.FilePath], k?.Source, k?.ProjectId, k?.VersionId);
        }
        var on = all.Where(m => m.Enabled).ToList();
        return new(t, new(Cut(t.Name), t.MinecraftVersion ?? "", t.LoaderId ?? "", [.. on.Select(Listed)]), on, [.. all.Where(m => !m.Enabled).Select(m => (Listed(m), m))], inv.Known, inv.Problems);
    }
    private static string Plain(string f) => f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? f[..^9] : f;
    /// <summary>Names inside mods and files can hold anything, also characters that turn the text around.</summary>
    private static string Cut(string s)
    {
        var c = new string([.. s.Where(x => !char.IsControl(x) && char.GetUnicodeCategory(x) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Surrogate))]).Trim();
        return c.Length > MaxText ? c[..MaxText] : c;
    }

    private sealed record Doc(int SleekPack, string? Name, string? Minecraft, string? Loader, List<DocMod?>? Mods);
    private sealed record DocMod(string? Name, string? Version, string? File, string? Sha512, string? Site, string? Project, string? Release);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, MaxDepth = 8 };

    public static string Write(PackList p) => JsonSerializer.Serialize(new Doc(1, p.Name, p.Minecraft, p.Loader, [.. p.Mods.Select(m => new DocMod(m.Name, m.Version, m.File, m.Sha512, m.Source?.ToString().ToLowerInvariant(), m.ProjectId, m.VersionId))]), Json);

    public static PackList Open(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (s.Length > MaxFile) throw new InvalidDataException("This file is far too big for a mod list.");
        return Parse(new StreamReader(s).ReadToEnd());
    }

    /// <summary>The file comes from somebody else, so every part is checked and nothing in it is used as an address or a path.</summary>
    public static PackList Parse(string text)
    {
        if (text.Length > MaxFile) throw new InvalidDataException("This file is far too big for a mod list.");
        Doc? d;
        try { d = JsonSerializer.Deserialize<Doc>(text, Json); }
        catch (JsonException e) { throw new InvalidDataException("This is not a mod list from SleekHub.", e); }
        if (d is null || d.SleekPack < 1 || d.Mods is null) throw new InvalidDataException("This is not a mod list from SleekHub.");
        if (d.SleekPack > 1) throw new InvalidDataException("This list was made by a newer SleekHub. Update SleekHub to read it.");
        if (d.Mods.Count > MaxMods) throw new InvalidDataException($"This list names more than {MaxMods:N0} mods.");
        if (d.Minecraft is null || !Game().IsMatch(d.Minecraft) || d.Loader is not ("fabric" or "quilt" or "forge" or "neoforge")) throw new InvalidDataException("This list does not say which Minecraft it is for.");
        var l = new List<ListedMod>();
        foreach (var m in d.Mods)
        {
            if (m?.Name is not { } n || Cut(n) is not { Length: > 0 } name || m.Sha512 is not { } sha || !Sum().IsMatch(sha)) throw new InvalidDataException("Part of this list is damaged. Ask your friend to save it again.");
            ModSource? site = m.Site switch { "modrinth" => ModSource.Modrinth, "curseforge" => ModSource.CurseForge, _ => null };
            var ids = site is not null && m.Project is { } a && m.Release is { } b && (site == ModSource.Modrinth ? Letters() : Digits()) is var r && r.IsMatch(a) && r.IsMatch(b);
            l.Add(new(name, m.Version is { } v && Cut(v) is { Length: > 0 } c ? c : null, Cut(m.File ?? ""), sha, ids ? site : null, ids ? m.Project : null, ids ? m.Release : null));
        }
        return new(d.Name is { } t && Cut(t) is { Length: > 0 } title ? title : "Friend's pack", d.Minecraft, d.Loader, [.. l.DistinctBy(m => m.Sha512)]);
    }
    [GeneratedRegex(@"\A[0-9A-Za-z.\- ]{1,40}\z")] private static partial Regex Game();
    [GeneratedRegex(@"\A[0-9a-f]{128}\z")] private static partial Regex Sum();
    [GeneratedRegex(@"\A[0-9A-Za-z]{8}\z")] private static partial Regex Letters();
    [GeneratedRegex(@"\A[1-9][0-9]{0,9}\z")] private static partial Regex Digits();

    // ---------- comparing ----------

    /// <summary>First by content, then by the project on the sites, and by name only when that leaves no doubt.</summary>
    public static IReadOnlyList<MatchRow> Compare(PackSide mine, PackList theirs)
    {
        var here = mine.List.Mods.Select((m, i) => (Mod: m, File: mine.Files[i], On: true)).Concat(mine.Off.Select(o => (Mod: o.Mod, File: o.File, On: false))).ToList();
        var left = theirs.Mods.ToList();
        var rows = new List<MatchRow>();
        void Pair(Func<ListedMod, ListedMod, bool> same)
        {
            foreach (var t in left.ToList())
            {
                var i = here.FindIndex(h => h.On && same(h.Mod, t));
                if (i < 0) i = here.FindIndex(h => same(h.Mod, t));
                if (i < 0) continue;
                var h = here[i];
                var equal = h.Mod.Sha512 == t.Sha512 || (h.Mod.VersionId is { } v && v == t.VersionId && h.Mod.Source == t.Source);
                rows.Add(new(!h.On ? MatchKind.OffHere : equal ? MatchKind.Same : MatchKind.Different, h.Mod, t, h.File));
                here.RemoveAt(i);
                left.Remove(t);
            }
        }
        Pair((a, b) => a.Sha512 == b.Sha512);
        Pair((a, b) => a.ProjectId is not null && a.ProjectId == b.ProjectId && a.Source == b.Source);
        Pair((a, b) => a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase));
        rows.AddRange(left.Select(t => new MatchRow(MatchKind.OnlyThem, t, t, null)));
        // Something turned off that the friend does not have either makes no difference.
        rows.AddRange(here.Where(h => h.On).Select(h => new MatchRow(MatchKind.OnlyYou, h.Mod, null, h.File)));
        return [.. rows.OrderBy(r => r.Mod.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <returns>Null when mods of the list can run here, otherwise the reason they cannot.</returns>
    public static string? WhyNot(MinecraftTarget t, PackList p)
    {
        if (t.MinecraftVersion != p.Minecraft) return $"Your friend plays Minecraft {p.Minecraft} and this installation is {t.MinecraftVersion ?? "of an unknown version"}. You need the same version to play together, so nothing can be matched here. Make an installation for {p.Minecraft} first.";
        // Quilt runs Fabric's mods. The other way round does not work.
        if (t.LoaderId != p.Loader && !(t.LoaderId == "quilt" && p.Loader == "fabric")) return $"Your friend uses {LoaderName(p.Loader)} and this installation uses {t.Loader ?? "no mod loader"}. Mods for one do not run on the other.";
        return null;
    }
    public static string LoaderName(string id) => id switch { "neoforge" => "NeoForge", "quilt" => "Quilt", "forge" => "Forge", _ => "Fabric" };

    public static string PageOf(ListedMod m) => m switch
    {
        { Source: ModSource.Modrinth, ProjectId: { } p } => $"https://modrinth.com/mod/{p}",
        { Source: ModSource.CurseForge, ProjectId: { } p } => $"https://www.curseforge.com/projects/{p}",
        _ => "https://modrinth.com/mods?q=" + Uri.EscapeDataString(m.Name),
    };

    // ---------- making it the same ----------

    /// <summary>Looks up exactly the versions the friend has. A site's file is only taken when its checksum is the one on the list.</summary>
    public static async Task<MatchPlan> PlanAsync(ModManager mods, PackSide mine, PackList theirs, IReadOnlyList<MatchRow> rows, IProgress<string>? progress, CancellationToken ct)
    {
        var steps = new List<MatchStep>();
        var lost = new List<(string, string, string)>();
        void Lose(ListedMod m, string why) => lost.Add((m.Name, why, PageOf(m)));
        var get = new List<MatchRow>();
        foreach (var r in rows.Where(r => r.Fixable && r.Theirs is not null))
        {
            var m = r.Theirs!;
            if (r.Kind == MatchKind.OffHere && r.Mod.Sha512 == m.Sha512) steps.Add(new(r, null, null));
            else if (m.Source is not { } s || m.ProjectId is null) Lose(m, m.Name == "Sleek Host" ? "It comes with SleekHub. Add it under Play together." : "Neither site knows this file. Ask your friend where it is from.");
            else if (!mods.Get(s).Available) Lose(m, "It is only on CurseForge, which needs a key in Settings.");
            else get.Add(r);
        }
        var projects = new Dictionary<(ModSource, string), ModProject>();
        foreach (var g in get.GroupBy(r => r.Theirs!.Source!.Value))
            foreach (var p in await mods.Get(g.Key).ProjectsAsync([.. g.Select(r => r.Theirs!.ProjectId!).Distinct()], ct)) projects[(g.Key, p.Id)] = p;

        var done = 0;
        using var gate = new SemaphoreSlim(4);
        var found = await Task.WhenAll(get.Select(async Task<(MatchRow Row, ModProject? Project, ModFile? File, string? Why)> (r) =>
        {
            var (m, src) = (r.Theirs!, mods.Get(r.Theirs!.Source!.Value));
            if (!projects.TryGetValue((src.Source, m.ProjectId!), out var p)) return (r, null, null, "The site no longer lists it.");
            await gate.WaitAsync(ct);
            try
            {
                ModFile? Pick(IReadOnlyList<ModFile> l) => l.FirstOrDefault(f => f.VersionId == m.VersionId);
                // Friends also run mods that were never marked for their version of the game.
                var f = Pick(await src.FilesAsync(p.Id, ContentKind.Mod, mine.Target, ct)) ?? Pick(await src.FilesAsync(p.Id, ContentKind.Mod, null, ct));
                progress?.Report($"Looking up {Interlocked.Increment(ref done)} of {get.Count}…");
                if (f is null) return (r, p, null, "This version is no longer offered.");
                if (f.Sha512 is { } sum && !sum.Equals(m.Sha512, StringComparison.OrdinalIgnoreCase)) return (r, p, null, "The file on the site is not the one your friend has.");
                return (r, p, f.Url is null ? null : f, f.Url is null ? "Its author only allows downloads from the website." : null);
            }
            catch (ModException e) { return (r, p, null, e.Message); }
            finally { gate.Release(); }
        }));
        foreach (var (r, p, f, why) in found) if (f is null) Lose(r.Theirs!, why!); else steps.Add(new(r, p, f));

        // What the friend has as well is on the list already. Only something neither side has would be missing.
        var extra = new List<InstallStep>();
        var names = theirs.Mods.Select(m => m.Name).Concat(mine.List.Mods.Select(m => m.Name)).ToList();
        // Only the new mods' needs count here, not what the user's own mods may have been missing before.
        var have = mine.Known.Select(k => k with { Current = k.Current with { Requires = [] } }).Concat(theirs.Mods.Where(m => m.Source is not null).Select(Stand)).ToList();
        var fresh = steps.Where(s => s.File is { Requires.Count: > 0 }).Select(s => new KnownFile("", s.File!)).ToList();
        if (fresh.SelectMany(f => f.Current.Requires.Select(d => (f.Current.Source, d.ProjectId))).Any(d => !have.Any(h => h.Current.Source == d.Source && h.Current.ProjectId == d.ProjectId)))
        {
            var plan = await mods.PlanMissingAsync(mine.Target, [.. have, .. fresh], names, false, ct);
            extra.AddRange(plan.Steps.Where(s => s.File.Url is not null));
            lost.AddRange(plan.Steps.Where(s => s.File.Url is null).Select(s => (s.Project.Title, "Needed by one of these mods. Its author only allows downloads from the website.", s.Project.PageUrl)));
        }
        return new(steps, extra, [.. lost.OrderBy(l => l.Item1, StringComparer.CurrentCultureIgnoreCase)]);
    }
    private static KnownFile Stand(ListedMod m) => new("", new ModFile { Source = m.Source!.Value, ProjectId = m.ProjectId!, VersionId = m.VersionId!, VersionName = m.Version ?? "", FileName = m.File });

    /// <returns>How many mods are now like the friend's, and what went wrong with the others. Replaced files are kept, as with any update.</returns>
    public static async Task<(int Done, IReadOnlyList<string> Failures)> ApplyAsync(ModManager mods, PackSide mine, MatchPlan plan, IProgress<string>? progress, CancellationToken ct)
    {
        var (done, bad) = (0, new List<string>());
        var swap = plan.Steps.Where(s => s is { File: not null, Row.File: not null }).ToList();
        if (swap.Count > 0)
        {
            var ups = swap.Select(s => new ModUpdate(s.Row.File!.FilePath, s.Project!.Title, mine.Known.FirstOrDefault(k => k.Path == s.Row.File.FilePath)?.Current ?? s.File! with { VersionName = s.Row.Mod.Version ?? "unknown" }, s.File!)).ToList();
            var r = await mods.UpdateAsync(ups, mine.Target, progress, ct);
            done += r.Updated;
            bad.AddRange(r.Failures);
            var moved = r.Batch?.Files.ToDictionary(f => f.OriginalPath, f => f.InstalledPath) ?? [];
            foreach (var s in swap.Where(s => s.Row.Kind == MatchKind.OffHere))
                if (moved.TryGetValue(s.Row.File!.FilePath, out var now) && now is not null) TurnOn(now, s.Row.Mod.Name, false);
        }
        foreach (var s in plan.Steps.Where(s => s.File is null)) TurnOn(s.Row.File!.FilePath, s.Row.Mod.Name, true);
        foreach (var s in plan.Steps.Where(s => s is { File: not null, Row.File: null }).Select(s => new InstallStep(s.Project!, s.File!, ContentKind.Mod, false)).Concat(plan.Extra))
        {
            ct.ThrowIfCancellationRequested();
            try { await mods.InstallAsync(new([s], []), mine.Target, progress, ct); done++; }
            catch (Exception e) when (e is ModException || SafeIo.IsExpected(e)) { bad.Add($"{s.Project.Title}: {e.Message}"); }
        }
        return (done, bad);

        void TurnOn(string file, string name, bool count)
        {
            try
            {
                if (!SafeIo.IsInside(file, mine.Target.GameDir)) throw new IOException("the file is outside this installation");
                if (file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) File.Move(file, file[..^9]);
                if (count) done++;
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { bad.Add($"{name}: {e.Message}"); }
        }
    }
}
