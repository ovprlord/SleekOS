using System.Text.Json;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Minecraft;

public sealed record LoaderChoice(string Name, string? Uid, string? Version);

/// <summary>
/// Makes a new, empty Prism instance: the same two small files Prism writes for one. Prism downloads the game and loader itself the first
/// time it starts. Which versions exist comes from the list Prism uses.
/// </summary>
public sealed class PrismCreate(HttpClient http)
{
    private const string Meta = "https://meta.prismlauncher.org/v1/";
    public static readonly IReadOnlyList<(string Name, string Uid)> Loaders = [("Fabric", "net.fabricmc.fabric-loader"), ("NeoForge", "net.neoforged"), ("Forge", "net.minecraftforge"), ("Quilt", "org.quiltmc.quilt-loader")];
    private sealed record Entry(string Version, bool Recommended, string Type, DateTime When, string? ForGame);
    private readonly Dictionary<string, IReadOnlyList<Entry>> _lists = [];

    private async Task<IReadOnlyList<Entry>> ListAsync(string uid, CancellationToken ct)
    {
        lock (_lists) if (_lists.TryGetValue(uid, out var l)) return l;
        Task<JsonDocument> Ask() => Http.JsonAsync(http, "Prism's version list", () => new HttpRequestMessage(HttpMethod.Get, $"{Meta}{uid}/index.json"), ct);
        // Several lists are asked for at once, and one dropped connection should not spoil the dialog.
        JsonDocument doc;
        try { doc = await Ask(); } catch (ModException) { await Task.Delay(700, ct); doc = await Ask(); }
        using var _ = doc;
        if (!doc.RootElement.TryGetProperty("versions", out var v) || v.ValueKind != JsonValueKind.Array) throw new ModException("Prism's version list sent an unexpected reply.");
        var list = v.EnumerateArray().Where(x => x.Str("version") is not null).Select(x => new Entry(x.Str("version")!, x.TryGetProperty("recommended", out var r) && r.ValueKind == JsonValueKind.True, x.Str("type") ?? "release", x.Date("releaseTime") ?? default,
            x.TryGetProperty("requires", out var q) && q.ValueKind == JsonValueKind.Array ? q.EnumerateArray().Where(n => n.Str("uid") == "net.minecraft").Select(n => n.Str("equals")).FirstOrDefault() : null)).ToList();
        lock (_lists) _lists[uid] = list;
        return list;
    }

    /// <summary>Finished Minecraft versions, newest first.</summary>
    public async Task<IReadOnlyList<string>> VersionsAsync(CancellationToken ct) =>
        [.. (await ListAsync("net.minecraft", ct)).Where(e => e.Type == "release").OrderByDescending(e => e.When).Select(e => e.Version)];

    /// <summary>The loaders that exist for a Minecraft version, each with the version to use. Give a name to ask about that one alone.</summary>
    public async Task<IReadOnlyList<LoaderChoice>> LoadersAsync(string minecraft, CancellationToken ct, string? only = null)
    {
        var found = await Task.WhenAll(Loaders.Where(l => only is null || l.Name.Equals(only, StringComparison.OrdinalIgnoreCase)).Select(async l =>
        {
            var list = await ListAsync(l.Uid, ct);
            IEnumerable<Entry> fit;
            if (list.Any(e => e.ForGame is not null)) fit = list.Where(e => e.ForGame == minecraft); // Forge and NeoForge are built for one version
            else fit = (await ListAsync("net.fabricmc.intermediary", ct)).Any(e => e.Version == minecraft) ? list : []; // Fabric and Quilt work wherever these mappings exist
            var best = fit.OrderByDescending(e => e.Recommended).ThenByDescending(e => e.Type == "release" && !e.Version.Contains('-')).ThenByDescending(e => e.When).FirstOrDefault();
            return best is null ? null : new LoaderChoice(l.Name, l.Uid, best.Version);
        }));
        return [.. found.OfType<LoaderChoice>()];
    }

    /// <returns>The new instance's id, which is its folder name.</returns>
    public static string Create(PrismInstall prism, string name, string minecraft, LoaderChoice? loader)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80 || name.Any(char.IsControl)) throw new ArgumentException("Give the modpack a name of up to 80 letters.");
        var id = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : '-')]).Trim(' ', '.', '_');
        // Windows keeps a few names, such as CON, for itself.
        if (id.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(id, @"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) id = "Modpack " + id;
        var dest = Path.Combine(prism.InstancesDir, id);
        for (var n = 2; Directory.Exists(dest) || File.Exists(dest); n++) dest = Path.Combine(prism.InstancesDir, $"{id} {n}");

        Directory.CreateDirectory(prism.InstancesDir);
        // Prism ignores a folder that starts with a dot, so it never sees a half-made instance.
        var tmp = Path.Combine(prism.InstancesDir, ".sleekhub-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "minecraft", "mods"));
            var parts = new List<object> { new { important = true, uid = "net.minecraft", version = minecraft } };
            if (loader is { Uid: { } uid, Version: { } v }) parts.Add(new { uid, version = v });
            File.WriteAllText(Path.Combine(tmp, "mmc-pack.json"), JsonSerializer.Serialize(new { components = parts, formatVersion = 1 }, Indented));
            File.WriteAllText(Path.Combine(tmp, "instance.cfg"), $"[General]\nConfigVersion=1.2\nInstanceType=OneSix\niconKey=default\nname={name.Replace("\\", "\\\\")}\n");
            Directory.Move(tmp, dest);
        }
        catch { try { Directory.Delete(tmp, true); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
        return Path.GetFileName(dest);
    }
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
