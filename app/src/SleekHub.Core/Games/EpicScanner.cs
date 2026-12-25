using System.Text;
using System.Text.Json;

namespace SleekHub.Core.Games;

public sealed class EpicScanner(IRegistryReader reg, KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Epic;

    private string DataDir =>
        reg.GetString(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher", "AppDataPath") is { Length: > 0 } p && Directory.Exists(p)
            ? p : Path.Combine(paths.ProgramData, "Epic", "EpicGamesLauncher", "Data");

    private string ManifestDir => Path.Combine(DataDir, "Manifests");

    public IReadOnlyList<string> WatchFolders => Directory.Exists(ManifestDir) ? [ManifestDir] : [];

    public ScanResult Scan(CancellationToken ct)
    {
        if (!Directory.Exists(ManifestDir)) return ScanResult.NotInstalled;
        var art = ReadCatalogArt(Path.Combine(DataDir, "Catalog", "catcache.bin"));
        var games = new List<DetectedGame>();
        var damaged = 0;
        foreach (var item in SafeIo.Files(ManifestDir, "*.item"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var doc = JsonDocument.Parse(SafeIo.ReadText(item) ?? "");
                var m = doc.RootElement;
                var app = m.Str("AppName");
                var title = m.Str("DisplayName");
                var dir = m.Str("InstallLocation");
                if (app is null || title is null || dir is null) continue;
                if (m.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) continue;
                // DLC manifests point at their parent game.
                if (m.Str("MainGameAppName") is { Length: > 0 } main && main != app) continue;
                if (m.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array &&
                    cats.GetArrayLength() > 0 && !cats.EnumerateArray().Any(c => c.GetString() == "games")) continue;
                if (!Directory.Exists(dir)) continue;
                var ns = m.Str("CatalogNamespace");
                var cat = m.Str("CatalogItemId");
                var key = ns is { Length: > 0 } && cat is { Length: > 0 }
                    ? string.Join("%3A", new[] { ns, cat, app }.Select(Uri.EscapeDataString)) : Uri.EscapeDataString(app);
                var exe = m.Str("LaunchExecutable") is { Length: > 0 } le ? Path.Combine(dir, le.Replace('/', Path.DirectorySeparatorChar)) : null;
                games.Add(new DetectedGame
                {
                    Platform = Platform,
                    PlatformId = app,
                    Title = title.Trim(),
                    Launch = new LaunchSpec(LaunchKind.Uri, $"com.epicgames.launcher://apps/{key}?action=launch&silent=true"),
                    InstallDir = dir,
                    ExePath = exe,
                    IconPath = exe,
                    SizeBytes = m.TryGetProperty("InstallSize", out var s) && s.TryGetInt64(out var size) ? size : null,
                    CoverUrl = cat is not null ? art.GetValueOrDefault(cat) : null,
                });
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { damaged++; }
        }
        return new ScanResult(games, new InstalledLauncher(Platform, "Epic Games Launcher", new LaunchSpec(LaunchKind.Uri, "com.epicgames.launcher://apps")),
            damaged > 0 ? $"{Format.Count(damaged, "Epic manifest")} could not be read." : null);
    }

    /// <summary>catcache.bin is base64-encoded JSON holding the launcher's catalogue, including artwork URLs.</summary>
    private static Dictionary<string, string> ReadCatalogArt(string path)
    {
        var d = new Dictionary<string, string>();
        if (SafeIo.ReadText(path) is not { } b64) return d;
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64.Trim())));
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.Str("id") is not { } id || !e.TryGetProperty("keyImages", out var imgs) || imgs.ValueKind != JsonValueKind.Array) continue;
                string? tall = null;
                foreach (var i in imgs.EnumerateArray())
                    if (i.Str("type") == "DieselGameBoxTall") tall = i.Str("url");
                if (tall is not null && tall.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) d[id] = tall;
            }
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) { }
        return d;
    }
}

public static class JsonExtensions
{
    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
