using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;

namespace SleekHub.Core.Minecraft;

public enum ModProblemKind { Missing, TurnedOff, Duplicate, WrongLoader, Conflict }
/// <param name="Files">Installed files the fix would act on: the copy to turn on, or the copies of a duplicate.</param>
/// <param name="Id">For a missing mod, the id the others ask for.</param>
/// <param name="Search">For a missing mod, what to search for.</param>
public sealed record ModProblem(ModProblemKind Kind, string Title, string Text, IReadOnlyList<string> Files, string? Search = null, string? Id = null);

/// <summary>
/// Reads what each mod file itself declares: its id, what it needs, what it cannot run with, and the mods packed inside it.
/// It checks presence, not version ranges, so a clean result means "nothing obvious", not "this will start".
/// </summary>
public static partial class ModCheck
{
    private const long MaxUnpacked = 256L << 20;
    private sealed class Meta
    {
        public long Unpacked; // of the jars inside, together
        public readonly HashSet<string> Ids = new(StringComparer.OrdinalIgnoreCase); // of the file itself
        public readonly HashSet<string> Provides = new(StringComparer.OrdinalIgnoreCase); // aliases and packed-in mods
        public readonly HashSet<string> Needs = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Breaks = new(StringComparer.OrdinalIgnoreCase);
        public bool Fabric, Quilt, Forge;
        public bool Known => Fabric || Quilt || Forge;
    }

    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
        { "minecraft", "java", "fabricloader", "fabric-loader", "quilt_loader", "quilt-loader", "forge", "neoforge", "fml", "javafml", "lowcodefml", "mixinextras", "mcp", "client", "server" };

    /// <summary>Other ids the same mod is published or bundled under.</summary>
    private static readonly string[] FabricApi = ["fabric", "fabric-api"];

    public static IReadOnlyList<ModProblem> Run(IReadOnlyList<MinecraftMod> mods, string? loader, CancellationToken ct = default)
    {
        var all = new List<(MinecraftMod Mod, Meta Meta)>();
        foreach (var m in mods) { ct.ThrowIfCancellationRequested(); all.Add((m, Read(m.FilePath))); }
        var on = all.Where(a => a.Mod.Enabled).ToList();
        var r = new List<ModProblem>();

        var fabricLike = loader is "Fabric" or "Quilt";
        var forgeLike = loader is "Forge" or "NeoForge";
        var connector = on.Any(a => a.Meta.Ids.Contains("connector")); // Sinytra Connector runs Fabric mods on Forge and NeoForge
        var wrong = on.Where(a => a.Meta.Known && (fabricLike && !a.Meta.Fabric && !(loader == "Quilt" && a.Meta.Quilt) || forgeLike && !a.Meta.Forge && !connector)).ToList();
        foreach (var (m, meta) in wrong)
            r.Add(new(ModProblemKind.WrongLoader, $"{m.Name} is for a different loader", $"It is made for {(meta.Forge ? "Forge or NeoForge" : meta.Fabric ? "Fabric" : "Quilt")}, and this installation uses {loader}.", [m.FilePath]));
        var usable = on.Where(a => !wrong.Contains(a)).ToList();

        foreach (var g in usable.SelectMany(a => a.Meta.Ids.Select(id => (Id: id, a.Mod))).GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).DistinctBy(g => string.Join('|', g.Select(x => x.Mod.FilePath).Order())))
            r.Add(new(ModProblemKind.Duplicate, $"More than one copy of {g.First().Mod.Name}", string.Join(", ", g.Select(x => x.Mod.FileName)) + ". Keep one and turn the others off.", [.. g.Select(x => x.Mod.FilePath)]));

        HashSet<string> Offers(IEnumerable<(MinecraftMod Mod, Meta Meta)> l)
        {
            var h = new HashSet<string>(BuiltIn, StringComparer.OrdinalIgnoreCase);
            foreach (var (_, meta) in l) { h.UnionWith(meta.Ids); h.UnionWith(meta.Provides); }
            if (FabricApi.Any(h.Contains)) h.UnionWith(FabricApi);
            return h;
        }
        var have = Offers(usable);
        foreach (var need in usable.SelectMany(a => a.Meta.Needs.Where(n => !have.Contains(n)).Select(n => (Id: n, a.Mod.Name))).GroupBy(x => NeedKey(x.Id), StringComparer.OrdinalIgnoreCase))
        {
            var by = need.Select(x => x.Name).Distinct().ToList();
            var who = by.Count <= 3 ? string.Join(", ", by) : $"{string.Join(", ", by.Take(3))} and {by.Count - 3} more";
            var off = all.FirstOrDefault(a => !a.Mod.Enabled && need.Any(n => a.Meta.Ids.Contains(n.Id) || a.Meta.Provides.Contains(n.Id)));
            r.Add(off.Mod is { } m ? new(ModProblemKind.TurnedOff, $"{m.Name} is turned off", $"Needed by {who}.", [m.FilePath])
                : new(ModProblemKind.Missing, $"“{need.Key}” is missing", $"Needed by {who}.", [], need.Key.Replace('-', ' ').Replace('_', ' '), need.Key));
        }
        foreach (var (m, meta) in usable)
            foreach (var b in meta.Breaks)
                if (usable.FirstOrDefault(a => a.Mod != m && a.Meta.Ids.Contains(b)) is { Mod: { } other })
                    r.Add(new(ModProblemKind.Conflict, $"{m.Name} does not work with {other.Name}", $"{m.Name} says so itself. Turn one of them off.", [m.FilePath, other.FilePath]));
        return [.. r.DistinctBy(p => p.Title).OrderBy(p => p.Kind)];
    }

    /// <summary>For each mod file (without ".disabled"), the files that provide what it needs.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Needs(IReadOnlyList<MinecraftMod> mods, CancellationToken ct = default)
    {
        var all = new List<(string File, Meta Meta)>();
        foreach (var m in mods) { ct.ThrowIfCancellationRequested(); all.Add((ModHunt.Plain(m.FileName), Read(m.FilePath))); }
        var from = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (f, meta) in all) foreach (var id in meta.Ids.Concat(meta.Provides)) { var k = NeedKey(id); if (!from.TryGetValue(k, out var l)) from[k] = l = new(StringComparer.OrdinalIgnoreCase); l.Add(f); }
        return all.GroupBy(a => a.File, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, IReadOnlySet<string> (g) =>
        {
            var need = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in g.SelectMany(a => a.Meta.Needs))
                // Something that several files bring along, such as a packed-in library, does not tie anyone to one of them.
                if (!BuiltIn.Contains(id) && from.TryGetValue(NeedKey(id), out var l) && l.Count == 1 && !l.Contains(g.Key)) need.UnionWith(l);
            return need;
        }, StringComparer.OrdinalIgnoreCase);
    }

    // Fabric API is one download that people know by one name, but mods name its parts.
    private static string NeedKey(string id) => id.Equals("fabric", StringComparison.OrdinalIgnoreCase) || id.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase) && FabricPart().IsMatch(id) ? "fabric-api" : id;
    [GeneratedRegex(@"^fabric-(api|.*-v\d+)$", RegexOptions.IgnoreCase)] private static partial Regex FabricPart();

    private static Meta Read(string jar)
    {
        var m = new Meta();
        try
        {
            using var fs = new FileStream(jar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            Read(zip, m, 0);
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { }
        return m;
    }

    private static void Read(ZipArchive zip, Meta m, int depth)
    {
        var inner = depth > 0;
        // Packed-in mods satisfy others. What they need themselves is the outer mod's business, and it packs or declares it.
        void Id(string? id) { if (string.IsNullOrWhiteSpace(id)) return; (inner ? m.Provides : m.Ids).Add(id); }
        void Json(string entry, Action<JsonElement> read)
        {
            if (Text(zip, entry) is not { } t) return;
            try { using var doc = JsonDocument.Parse(t, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); read(doc.RootElement); }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        }
        Json("fabric.mod.json", j =>
        {
            if (!inner) m.Fabric = true;
            Id(j.Str("id"));
            if (j.TryGetProperty("provides", out var p) && p.ValueKind == JsonValueKind.Array) foreach (var x in p.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) m.Provides.Add(x.GetString()!);
            if (inner) return;
            if (j.TryGetProperty("depends", out var d) && d.ValueKind == JsonValueKind.Object) foreach (var x in d.EnumerateObject()) m.Needs.Add(x.Name);
            if (j.TryGetProperty("breaks", out var b) && b.ValueKind == JsonValueKind.Object) foreach (var x in b.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.String && x.Value.GetString() == "*") m.Breaks.Add(x.Name);
        });
        Json("quilt.mod.json", j =>
        {
            if (!inner) m.Quilt = true;
            if (!j.TryGetProperty("quilt_loader", out var q)) return;
            Id(q.Str("id"));
            if (q.TryGetProperty("provides", out var p) && p.ValueKind == JsonValueKind.Array) foreach (var x in p.EnumerateArray()) if ((x.ValueKind == JsonValueKind.String ? x.GetString() : x.Str("id")) is { } id) m.Provides.Add(id);
            if (inner || m.Fabric || !q.TryGetProperty("depends", out var d) || d.ValueKind != JsonValueKind.Array) return;
            foreach (var x in d.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String) m.Needs.Add(Last(x.GetString()!));
                else if (x.ValueKind == JsonValueKind.Object && x.Str("id") is { } id && !(x.TryGetProperty("optional", out var o) && o.ValueKind == JsonValueKind.True) && !x.TryGetProperty("unless", out _)) m.Needs.Add(Last(id));
            static string Last(string id) => id[(id.LastIndexOf(':') + 1)..];
        });
        if ((Text(zip, "META-INF/neoforge.mods.toml") ?? Text(zip, "META-INF/mods.toml")) is { } toml)
        {
            if (!inner) m.Forge = true;
            Toml(toml, Id, inner ? null : m.Needs);
        }
        if (depth >= 2) return;
        // A jar inside a jar is packed already, so one that shrank a lot is no jar, and a few megabytes on disk must not turn into gigabytes here.
        foreach (var e in zip.Entries.Where(e => e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && e.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) && e.Length is > 0 and < 32 << 20 && (e.Length < 1 << 20 || e.Length / 20 < e.CompressedLength)).Take(200))
        {
            if ((m.Unpacked += e.Length) > MaxUnpacked) return;
            try
            {
                using var ms = new MemoryStream((int)e.Length);
                using (var s = e.Open()) s.CopyTo(ms);
                ms.Position = 0;
                using var z = new ZipArchive(ms, ZipArchiveMode.Read);
                Read(z, m, depth + 1);
            }
            catch (InvalidDataException) { }
        }
    }

    /// <summary>Just enough TOML for a mod list: section headers and simple key = value lines.</summary>
    private static void Toml(string toml, Action<string?> id, HashSet<string>? needs)
    {
        string section = "", mod = "";
        bool? required = null;
        string side = "";
        void Flush()
        {
            if (section.StartsWith("dependencies", StringComparison.Ordinal) && mod.Length > 0 && required == true && !side.Equals("SERVER", StringComparison.OrdinalIgnoreCase)) needs?.Add(mod);
            (mod, required, side) = ("", null, "");
        }
        foreach (var raw in toml.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                Flush();
                section = line.Trim('[', ']', ' ');
                var c = section.IndexOf(']'); // a comment after the header
                if (c > 0) section = section[..c];
                continue;
            }
            if (Pair().Match(line) is not { Success: true } p) continue;
            var v = p.Groups["s"].Success ? p.Groups["s"].Value : p.Groups["b"].Value;
            switch (p.Groups["k"].Value)
            {
                case "modId" when section == "mods": id(v); break;
                case "modId": mod = v; break;
                case "mandatory": required = v == "true"; break;
                case "type": required = v.Equals("required", StringComparison.OrdinalIgnoreCase); break;
                case "side": side = v; break;
            }
        }
        Flush();
    }
    [GeneratedRegex("""^"?(?<k>[A-Za-z]+)"?\s*=\s*(?:["'](?<s>[^"']*)["']|(?<b>true|false))""")] private static partial Regex Pair();

    private static string? Text(ZipArchive zip, string entry)
    {
        var e = zip.GetEntry(entry);
        if (e is null || e.Length > 1 << 20) return null;
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }
}
