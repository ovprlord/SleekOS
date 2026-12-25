using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Minecraft;

/// <summary>Works out the game folder, version and loader behind a library entry, so mods can be managed for any Java Edition install.</summary>
public sealed partial class MinecraftTargets(PrismService prism, KnownPaths paths)
{
    public (PrismInstall Install, PrismInstance Instance)? FindPrism(Game g)
    {
        if (g.Platform != GamePlatform.Prism || g.PlatformId.Split(':', 2) is not [var flavor, var id]) return null;
        foreach (var i in prism.FindInstalls().Where(i => (i.Flavor == PrismFlavor.Prism) == (flavor == "prism")))
            if (PrismService.ReadInstances(i).FirstOrDefault(x => x.Id == id) is { } inst) return (i, inst);
        return null;
    }

    public MinecraftTarget? Resolve(Game g)
    {
        if (FindPrism(g) is var (install, x)) return new MinecraftTarget(g.Title, x.GameDir, x.MinecraftVersion, x.Loader, install.Flavor == PrismFlavor.Prism);
        if (g.Platform != GamePlatform.Minecraft) return null;
        if (g.PlatformId == "java") return Vanilla(g);
        if (g.PlatformId.StartsWith("curseforge:", StringComparison.Ordinal) && g.InstallDir is { } dir && SafeIo.ReadText(Path.Combine(dir, "minecraftinstance.json")) is { } t)
        {
            try
            {
                using var doc = JsonDocument.Parse(t);
                var loader = doc.RootElement.TryGetProperty("baseModLoader", out var l) ? l.Str("name")?.Split('-')[0] : null;
                return new MinecraftTarget(g.Title, dir, doc.RootElement.Str("gameVersion"), LoaderName(loader), false);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
        }
        if (g.PlatformId.StartsWith("modrinth:", StringComparison.Ordinal) && g.InstallDir is { } mdir)
        {
            MinecraftTarget? r = null;
            ReadOnlyDb.Query(Path.Combine(paths.RoamingAppData, "ModrinthApp", "app.db"), "SELECT path, game_version, mod_loader FROM profiles", row =>
            {
                if ("modrinth:" + row.GetString(0) == g.PlatformId) r = new MinecraftTarget(g.Title, mdir, row.IsDBNull(1) ? null : row.GetString(1), LoaderName(row.IsDBNull(2) ? null : row.GetString(2)), false);
            });
            return r;
        }
        return null;
    }

    // Version ids the loaders' installers create: fabric-loader-0.16.9-1.21.1, quilt-loader-0.2-1.20.1, 1.20.1-forge-47.2.0
    [GeneratedRegex(@"^(?<l>fabric|quilt)-loader-[^-]+-(?<v>.+)$|^(?<v>\d[\d.]*)-(?<l>forge)-")] private static partial Regex LoaderVersion();
    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?$")] private static partial Regex PlainVersion();

    private static MinecraftTarget? Vanilla(Game g)
    {
        if (g.InstallDir is null) return null;
        if (LoaderVersion().Match(g.Subtitle ?? "") is { Success: true } m) return new MinecraftTarget(g.Title, g.InstallDir, m.Groups["v"].Value, LoaderName(m.Groups["l"].Value), false);
        return new MinecraftTarget(g.Title, g.InstallDir, PlainVersion().IsMatch(g.Subtitle ?? "") ? g.Subtitle : null, null, false);
    }

    private static string? LoaderName(string? l) => l?.ToLowerInvariant() switch { "fabric" => "Fabric", "quilt" => "Quilt", "forge" => "Forge", "neoforge" => "NeoForge", _ => null };
}
