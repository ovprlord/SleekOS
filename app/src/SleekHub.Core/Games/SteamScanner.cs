using System.Globalization;
using SleekHub.Core.Text;

namespace SleekHub.Core.Games;

public sealed class SteamScanner(IRegistryReader reg, KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Steam;

    public string? FindSteam()
    {
        string?[] candidates =
        [
            reg.GetString(RegRoot.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            reg.GetString(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            reg.GetString(RegRoot.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            Path.Combine(paths.ProgramFilesX86, "Steam"),
        ];
        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && Directory.Exists(Path.Combine(c, "steamapps")));
    }

    public static IReadOnlyList<string> LibraryFolders(string steam)
    {
        var set = new List<string> { Path.GetFullPath(steam) };
        var text = SafeIo.ReadText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"))
                   ?? SafeIo.ReadText(Path.Combine(steam, "config", "libraryfolders.vdf"));
        if (text is null) return set;
        var root = Vdf.Parse(text)["libraryfolders"];
        if (root is null) return set;
        foreach (var (key, node) in root.Children)
        {
            if (!int.TryParse(key, out _)) continue;
            var p = node.Str("path") ?? node.Value; // Older clients stored the path directly.
            if (string.IsNullOrEmpty(p) || !Directory.Exists(p)) continue;
            p = Path.GetFullPath(p);
            if (!set.Contains(p, StringComparer.OrdinalIgnoreCase)) set.Add(p);
        }
        return set;
    }

    public IReadOnlyList<string> WatchFolders =>
        FindSteam() is { } s ? LibraryFolders(s).Select(l => Path.Combine(l, "steamapps")).Where(Directory.Exists).ToList() : [];

    public ScanResult Scan(CancellationToken ct)
    {
        var steam = FindSteam();
        if (steam is null) return ScanResult.NotInstalled;
        var stats = ReadPlayStats(steam);
        var games = new Dictionary<string, DetectedGame>();
        foreach (var lib in LibraryFolders(steam))
        {
            foreach (var acf in SafeIo.Files(Path.Combine(lib, "steamapps"), "appmanifest_*.acf"))
            {
                ct.ThrowIfCancellationRequested();
                var app = SafeIo.ReadText(acf) is { } t ? Vdf.Parse(t)["AppState"] : null;
                var id = app?.Str("appid");
                var name = app?.Str("name");
                if (app is null || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name) || !id.All(char.IsAsciiDigit)) continue;
                if (IsTool(id, name)) continue;
                // StateFlags bit 4 = fully installed. Anything else is a pending download with nothing to launch.
                if (!int.TryParse(app.Str("StateFlags"), out var flags) || (flags & 4) == 0) continue;
                stats.TryGetValue(id, out var st);
                games[id] = new DetectedGame
                {
                    Platform = GamePlatform.Steam,
                    PlatformId = id,
                    Title = name.Trim(),
                    Launch = new LaunchSpec(LaunchKind.Uri, $"steam://rungameid/{id}"),
                    InstallDir = Path.Combine(lib, "steamapps", "common", app.Str("installdir") ?? ""),
                    SizeBytes = long.TryParse(app.Str("SizeOnDisk"), out var sz) ? sz : null,
                    CoverPath = FindCover(steam, id),
                    CoverUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900.jpg",
                    LauncherPlaytime = st.Minutes > 0 ? TimeSpan.FromMinutes(st.Minutes) : null,
                    LastPlayedUtc = st.Last ?? UnixTime(app.Str("LastPlayed")),
                };
            }
        }
        return new ScanResult([.. games.Values], new InstalledLauncher(Platform, "Steam", new LaunchSpec(LaunchKind.Uri, "steam://open/games")));
    }

    private static bool IsTool(string id, string name) =>
        id is "228980" or "1070560" or "1391110" or "1628350" ||
        name.StartsWith("Proton ", StringComparison.Ordinal) || name.StartsWith("Steam Linux Runtime", StringComparison.Ordinal) ||
        name.StartsWith("Steamworks Common", StringComparison.Ordinal);

    internal static DateTime? UnixTime(string? s) =>
        long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v is > 0 and < 32503680000 ? DateTimeOffset.FromUnixTimeSeconds(v).UtcDateTime : null;

    private static Dictionary<string, (int Minutes, DateTime? Last)> ReadPlayStats(string steam)
    {
        var d = new Dictionary<string, (int, DateTime?)>();
        foreach (var user in SafeIo.Dirs(Path.Combine(steam, "userdata")))
        {
            if (SafeIo.ReadText(Path.Combine(user, "config", "localconfig.vdf")) is not { } text) continue;
            var apps = Vdf.Parse(text).Path("UserLocalConfigStore", "Software", "Valve", "Steam", "apps");
            if (apps is null) continue;
            foreach (var (id, n) in apps.Children)
            {
                _ = int.TryParse(n.Str("Playtime"), out var min);
                var last = UnixTime(n.Str("LastPlayed"));
                // Several Steam accounts can share a PC; keep the one with the most time on that game.
                if (!d.TryGetValue(id, out var cur) || min > cur.Item1) d[id] = (min, last);
            }
        }
        return d;
    }

    /// <summary>Steam already caches its library art on disk; reuse it instead of downloading.</summary>
    private static string? FindCover(string steam, string id)
    {
        var cache = Path.Combine(steam, "appcache", "librarycache");
        var direct = SafeIo.FirstExisting(Path.Combine(cache, id, "library_600x900.jpg"), Path.Combine(cache, $"{id}_library_600x900.jpg"));
        if (direct is not null) return direct;
        foreach (var sub in SafeIo.Dirs(Path.Combine(cache, id)))
            if (SafeIo.FirstExisting(Path.Combine(sub, "library_600x900.jpg"), Path.Combine(sub, "library_capsule.jpg")) is { } f) return f;
        return null;
    }
}
