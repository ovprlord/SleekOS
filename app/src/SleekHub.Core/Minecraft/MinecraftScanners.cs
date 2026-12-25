using System.Text.Json;
using SleekHub.Core.Games;

namespace SleekHub.Core.Minecraft;

/// <summary>Every Prism / MultiMC instance becomes its own library entry, with Prism's own playtime and groups.</summary>
public sealed class PrismScanner(PrismService prism) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Prism;

    public IReadOnlyList<string> WatchFolders => [.. prism.FindInstalls().Select(i => i.InstancesDir).Where(Directory.Exists)];

    public static string PlatformId(PrismInstall i, string instanceId) => (i.Flavor == PrismFlavor.Prism ? "prism:" : "multimc:") + instanceId;

    public ScanResult Scan(CancellationToken ct)
    {
        var installs = prism.FindInstalls();
        if (installs.Count == 0) return ScanResult.NotInstalled;
        var games = new List<DetectedGame>();
        foreach (var i in installs)
        foreach (var x in PrismService.ReadInstances(i))
        {
            ct.ThrowIfCancellationRequested();
            games.Add(new DetectedGame
            {
                Platform = Platform,
                PlatformId = PlatformId(i, x.Id),
                Title = x.Name,
                Subtitle = x.VersionLabel,
                Group = x.Group,
                Launch = PrismService.Launch(i, x.Id),
                InstallDir = x.Dir,
                IconPath = x.IconPath,
                LauncherPlaytime = x.TotalPlayed > TimeSpan.Zero ? x.TotalPlayed : null,
                LastPlayedUtc = x.LastLaunchUtc,
            });
        }
        return new ScanResult(games, new InstalledLauncher(Platform, installs[0].Name, PrismService.Open(installs[0])));
    }
}

/// <summary>The official launcher, Bedrock Edition, and instances from CurseForge and Modrinth.</summary>
public sealed class MinecraftScanner(KnownPaths paths, Func<string, string?> packagedAppId) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Minecraft;

    public ScanResult Scan(CancellationToken ct)
    {
        var games = new List<DetectedGame>();
        InstalledLauncher? launcher = null;

        // The Store version of the launcher is a packaged app; the older installer is a plain exe.
        var dotMc = Path.Combine(paths.RoamingAppData, ".minecraft");
        var exe = SafeIo.FirstExisting([
            Path.Combine(paths.ProgramFilesX86, "Minecraft Launcher", "MinecraftLauncher.exe"),
            Path.Combine(paths.ProgramFilesX86, "Minecraft", "MinecraftLauncher.exe"),
            .. paths.FixedDriveRoots.Select(d => Path.Combine(d, "XboxGames", "Minecraft Launcher", "Content", "Minecraft.exe"))]);
        var spec = packagedAppId("Microsoft.4297127D64EC6") is { } id ? new LaunchSpec(LaunchKind.PackagedApp, id)
            : exe is not null ? new LaunchSpec(LaunchKind.Executable, exe, null, Path.GetDirectoryName(exe)) : null;
        if (spec is not null)
        {
            launcher = new InstalledLauncher(Platform, "Minecraft Launcher", spec);
            var (last, version) = LastProfile(dotMc);
            games.Add(new DetectedGame
            {
                Platform = Platform, PlatformId = "java", Title = "Minecraft: Java Edition", Subtitle = version, Launch = spec,
                InstallDir = Directory.Exists(dotMc) ? dotMc : null, IconPath = exe, LastPlayedUtc = last,
            });
        }

        // Bedrock moved from a UWP package to a GDK one in 2025; both keep the same package name.
        if (packagedAppId("Microsoft.MinecraftUWP") is { } bedrock)
            games.Add(new DetectedGame
            {
                Platform = Platform, PlatformId = "bedrock", Title = "Minecraft: Bedrock Edition", Launch = new LaunchSpec(LaunchKind.PackagedApp, bedrock),
                InstallDir = paths.FixedDriveRoots.Select(d => Path.Combine(d, "XboxGames", "Minecraft for Windows", "Content")).FirstOrDefault(Directory.Exists),
            });

        ScanCurseForge(games);
        var warning = ScanModrinth(games);
        return new ScanResult(games, launcher, warning);
    }

    private static (DateTime?, string?) LastProfile(string dir)
    {
        foreach (var f in new[] { "launcher_profiles_microsoft_store.json", "launcher_profiles.json" })
        {
            if (SafeIo.ReadText(Path.Combine(dir, f)) is not { } t) continue;
            try
            {
                using var doc = JsonDocument.Parse(t);
                if (!doc.RootElement.TryGetProperty("profiles", out var ps) || ps.ValueKind != JsonValueKind.Object) continue;
                var best = ps.EnumerateObject()
                    .Select(p => (Ver: p.Value.Str("lastVersionId"), At: DateTimeOffset.TryParse(p.Value.Str("lastUsed"), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d.UtcDateTime : DateTime.MinValue))
                    .OrderByDescending(p => p.At).FirstOrDefault();
                if (best.At.Year > 2009) return (best.At, best.Ver switch { "latest-release" => "Latest release", "latest-snapshot" => "Latest snapshot", var v => v });
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        }
        return default;
    }

    private void ScanCurseForge(List<DetectedGame> games)
    {
        foreach (var dir in SafeIo.Dirs(Path.Combine(paths.UserProfile, "curseforge", "minecraft", "Instances")))
        {
            if (SafeIo.ReadText(Path.Combine(dir, "minecraftinstance.json")) is not { } t) continue;
            try
            {
                using var doc = JsonDocument.Parse(t);
                var r = doc.RootElement;
                var ver = r.Str("gameVersion");
                var loader = r.TryGetProperty("baseModLoader", out var l) ? l.Str("name")?.Split('-')[0] : null;
                games.Add(new DetectedGame
                {
                    Platform = Platform, PlatformId = "curseforge:" + Path.GetFileName(dir), Title = r.Str("name") ?? Path.GetFileName(dir),
                    Subtitle = $"CurseForge, {(string.IsNullOrEmpty(loader) ? "" : char.ToUpperInvariant(loader[0]) + loader[1..] + " ")}{ver}", Group = "CurseForge", InstallDir = dir,
                    // CurseForge has no documented command for starting one instance, so this opens the app.
                    Launch = new LaunchSpec(LaunchKind.Uri, "curseforge://"),
                });
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        }
    }

    private string? ScanModrinth(List<DetectedGame> games)
    {
        var root = Path.Combine(paths.RoamingAppData, "ModrinthApp");
        var db = Path.Combine(root, "app.db");
        if (!File.Exists(db)) return null;
        var err = ReadOnlyDb.Query(db, "SELECT path, name, game_version, mod_loader, last_played, submitted_time_played + recent_time_played, icon_path FROM profiles", r =>
        {
            if (r.IsDBNull(0) || r.IsDBNull(1)) return;
            string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            var loader = S(3);
            games.Add(new DetectedGame
            {
                Platform = Platform, PlatformId = "modrinth:" + r.GetString(0), Title = r.GetString(1), Group = "Modrinth",
                Subtitle = $"Modrinth, {(string.IsNullOrEmpty(loader) ? "" : char.ToUpperInvariant(loader[0]) + loader[1..] + " ")}{S(2)}",
                InstallDir = Path.Combine(root, "profiles", r.GetString(0)), IconPath = S(6) is { } icon && File.Exists(icon) ? icon : null,
                LastPlayedUtc = r.IsDBNull(4) ? null : SteamScanner.UnixTime(r.GetInt64(4).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                LauncherPlaytime = r.IsDBNull(5) || r.GetInt64(5) <= 0 ? null : TimeSpan.FromSeconds(r.GetInt64(5)),
                Launch = new LaunchSpec(LaunchKind.Uri, "modrinth://"),
            });
        });
        return err is null ? null : "The Modrinth library could not be read.";
    }
}
