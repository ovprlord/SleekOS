using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace SleekHub.Core.Games;

public sealed class GogScanner(IRegistryReader reg, KnownPaths paths) : IGameScanner
{
    private const string Key = @"SOFTWARE\WOW6432Node\GOG.com\Games";
    public GamePlatform Platform => GamePlatform.Gog;

    public ScanResult Scan(CancellationToken ct)
    {
        var games = new List<DetectedGame>();
        foreach (var id in reg.SubKeys(RegRoot.LocalMachine, Key))
        {
            var k = $@"{Key}\{id}";
            string? V(string n) => reg.GetString(RegRoot.LocalMachine, k, n);
            if (!string.IsNullOrEmpty(V("dependsOn"))) continue; // DLC
            var exe = V("exe");
            var title = V("gameName");
            if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(title) || !File.Exists(exe)) continue;
            games.Add(new DetectedGame
            {
                Platform = Platform,
                PlatformId = id,
                Title = title,
                Launch = new LaunchSpec(LaunchKind.Executable, exe, CommandLine.Split(V("launchParam") ?? ""), V("workingDir")),
                InstallDir = V("path"),
                ExePath = exe,
                IconPath = exe,
            });
        }
        var client = reg.GetString(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\GalaxyClient\paths", "client");
        var galaxy = SafeIo.FirstExisting(client is null ? null : Path.Combine(client, "GalaxyClient.exe"), Path.Combine(paths.ProgramFilesX86, "GOG Galaxy", "GalaxyClient.exe"));
        return new ScanResult(games, galaxy is null ? null : new InstalledLauncher(Platform, "GOG Galaxy", new LaunchSpec(LaunchKind.Executable, galaxy)));
    }
}

public sealed class UbisoftScanner(IRegistryReader reg) : IGameScanner
{
    private const string Installs = @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs";
    public GamePlatform Platform => GamePlatform.Ubisoft;

    public ScanResult Scan(CancellationToken ct)
    {
        var games = new List<DetectedGame>();
        foreach (var id in reg.SubKeys(RegRoot.LocalMachine, Installs).Where(i => i.All(char.IsAsciiDigit)))
        {
            var dir = reg.GetString(RegRoot.LocalMachine, $@"{Installs}\{id}", "InstallDir")?.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            var un = $@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Uplay Install {id}";
            var title = reg.GetString(RegRoot.LocalMachine, un, "DisplayName") ?? Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar));
            games.Add(new DetectedGame
            {
                Platform = Platform,
                PlatformId = id,
                Title = title,
                Launch = new LaunchSpec(LaunchKind.Uri, $"uplay://launch/{id}/0"),
                InstallDir = dir,
                IconPath = reg.GetString(RegRoot.LocalMachine, un, "DisplayIcon"),
            });
        }
        var client = reg.GetString(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher", "InstallDir");
        var exe = client is null ? null : SafeIo.FirstExisting(Path.Combine(client, "UbisoftConnect.exe"), Path.Combine(client, "Uplay.exe"));
        return new ScanResult(games, exe is null ? null : new InstalledLauncher(Platform, "Ubisoft Connect", new LaunchSpec(LaunchKind.Executable, exe)));
    }
}

public sealed partial class EaScanner(IRegistryReader reg, KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Ea;

    [GeneratedRegex("<filePath>(?<p>[^<]+)</filePath>", RegexOptions.IgnoreCase)]
    private static partial Regex FilePath();

    public ScanResult Scan(CancellationToken ct)
    {
        var games = new Dictionary<string, DetectedGame>(StringComparer.OrdinalIgnoreCase);
        foreach (var publisher in new[] { @"SOFTWARE\WOW6432Node\EA Games", @"SOFTWARE\WOW6432Node\Electronic Arts", @"SOFTWARE\EA Games" })
        foreach (var name in reg.SubKeys(RegRoot.LocalMachine, publisher))
        {
            ct.ThrowIfCancellationRequested();
            var dir = reg.GetString(RegRoot.LocalMachine, $@"{publisher}\{name}", "Install Dir") ?? reg.GetString(RegRoot.LocalMachine, $@"{publisher}\{name}", "InstallDir");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            var exe = MainExe(dir);
            if (exe is null) continue;
            // Starting the game's own executable makes the EA app sign in and take over when it needs to.
            games.TryAdd(Path.GetFullPath(dir), new DetectedGame
            {
                Platform = Platform,
                PlatformId = name,
                Title = reg.GetString(RegRoot.LocalMachine, $@"{publisher}\{name}", "DisplayName") ?? name,
                Launch = new LaunchSpec(LaunchKind.Executable, exe, null, Path.GetDirectoryName(exe)),
                InstallDir = dir,
                ExePath = exe,
                IconPath = exe,
            });
        }
        var app = SafeIo.FirstExisting(
            reg.GetString(RegRoot.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "LauncherAppPath"),
            Path.Combine(paths.ProgramFiles, "Electronic Arts", "EA Desktop", "EA Desktop", "EALauncher.exe"));
        return new ScanResult([.. games.Values], app is null ? null : new InstalledLauncher(Platform, "EA app", new LaunchSpec(LaunchKind.Executable, app)));
    }

    /// <summary>installerdata.xml names the launcher executable, as "[HKEY_...]relative\path.exe" or a plain relative path.</summary>
    private static string? MainExe(string dir)
    {
        if (SafeIo.ReadText(Path.Combine(dir, "__Installer", "installerdata.xml")) is not { } xml) return null;
        foreach (Match m in FilePath().Matches(xml))
        {
            var p = System.Net.WebUtility.HtmlDecode(m.Groups["p"].Value);
            var close = p.LastIndexOf(']');
            var rel = (close >= 0 ? p[(close + 1)..] : p).TrimStart('\\', '/').Replace('\\', Path.DirectorySeparatorChar);
            if (!rel.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            var full = Path.Combine(dir, rel);
            if (SafeIo.IsInside(full, dir) && File.Exists(full)) return full;
        }
        return null;
    }
}

public sealed class BattleNetScanner(IRegistryReader reg) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.BattleNet;

    /// <summary>Uninstall display name -> product code understood by Battle.net.exe --exec="launch CODE".</summary>
    private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["World of Warcraft"] = "WoW", ["World of Warcraft Classic"] = "WoWC", ["Diablo III"] = "D3", ["Diablo IV"] = "Fen",
        ["Diablo II Resurrected"] = "OSI", ["Hearthstone"] = "WTCG", ["Overwatch"] = "Pro", ["Overwatch 2"] = "Pro",
        ["StarCraft II"] = "S2", ["StarCraft"] = "S1", ["Heroes of the Storm"] = "Hero", ["Warcraft III"] = "W3",
        ["Warcraft III: Reforged"] = "W3", ["Call of Duty"] = "AUKS",
    };

    public ScanResult Scan(CancellationToken ct)
    {
        const string un = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        var dir = reg.GetString(RegRoot.LocalMachine, $@"{un}\Battle.net", "InstallLocation");
        var client = SafeIo.FirstExisting(dir is null ? null : Path.Combine(dir, "Battle.net.exe"));
        if (client is null) return ScanResult.NotInstalled;
        var games = new List<DetectedGame>();
        foreach (var k in reg.SubKeys(RegRoot.LocalMachine, un))
        {
            var title = reg.GetString(RegRoot.LocalMachine, $@"{un}\{k}", "DisplayName");
            if (title is null || !Codes.TryGetValue(title, out var code)) continue;
            var loc = reg.GetString(RegRoot.LocalMachine, $@"{un}\{k}", "InstallLocation");
            if (string.IsNullOrEmpty(loc) || !Directory.Exists(loc)) continue;
            games.Add(new DetectedGame
            {
                Platform = Platform,
                PlatformId = code,
                Title = title,
                Launch = new LaunchSpec(LaunchKind.Executable, client, [$"--exec=launch {code}"]),
                InstallDir = loc,
                IconPath = reg.GetString(RegRoot.LocalMachine, $@"{un}\{k}", "DisplayIcon"),
            });
        }
        return new ScanResult(games, new InstalledLauncher(Platform, "Battle.net", new LaunchSpec(LaunchKind.Executable, client)));
    }
}

public sealed partial class RiotScanner(KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Riot;

    [GeneratedRegex("""^\s*product_install_full_path:\s*"?(?<p>[^"\r\n]+)"?""", RegexOptions.Multiline)]
    private static partial Regex InstallPath();

    private static readonly Dictionary<string, string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["valorant"] = "VALORANT", ["league_of_legends"] = "League of Legends", ["bacon"] = "Legends of Runeterra", ["lion"] = "2XKO",
    };

    public ScanResult Scan(CancellationToken ct)
    {
        var root = Path.Combine(paths.ProgramData, "Riot Games");
        string? client = null;
        try
        {
            if (SafeIo.ReadText(Path.Combine(root, "RiotClientInstalls.json")) is { } j)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(j);
                client = SafeIo.FirstExisting(doc.RootElement.Str("rc_default"), doc.RootElement.Str("rc_live"));
            }
        }
        catch (System.Text.Json.JsonException) { }
        if (client is null) return ScanResult.NotInstalled;
        var games = new List<DetectedGame>();
        foreach (var meta in SafeIo.Dirs(Path.Combine(root, "Metadata")))
        {
            // Folder names look like "valorant.live"; the Riot Client itself is also listed there.
            var parts = Path.GetFileName(meta).Split('.');
            if (parts.Length != 2 || !Titles.TryGetValue(parts[0], out var title)) continue;
            var yaml = SafeIo.ReadText(Path.Combine(meta, Path.GetFileName(meta) + ".product_settings.yaml"));
            var dir = yaml is null ? null : InstallPath().Match(yaml).Groups["p"].Value.Trim();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            games.Add(new DetectedGame
            {
                Platform = Platform,
                PlatformId = parts[0],
                Title = title,
                Launch = new LaunchSpec(LaunchKind.Executable, client, [$"--launch-product={parts[0]}", $"--launch-patchline={parts[1]}"]),
                InstallDir = dir,
                IconPath = SafeIo.FirstExisting(Path.Combine(meta, Path.GetFileName(meta) + ".ico")),
            });
        }
        return new ScanResult(games, new InstalledLauncher(Platform, "Riot Client", new LaunchSpec(LaunchKind.Executable, client)));
    }
}

public sealed class RockstarScanner(IRegistryReader reg, KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Rockstar;

    private static readonly Dictionary<string, string[]> Exes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Grand Theft Auto V"] = ["PlayGTAV.exe"], ["Grand Theft Auto V Enhanced"] = ["PlayGTAV.exe"], ["Red Dead Redemption 2"] = ["RDR2.exe"],
        ["Red Dead Redemption"] = ["PlayRDR.exe", "RDR.exe"], ["Grand Theft Auto IV"] = ["PlayGTAIV.exe", "GTAIV.exe"],
        ["Max Payne 3"] = ["PlayMaxPayne3.exe", "MaxPayne3.exe"], ["L.A. Noire"] = ["PlayLANoire.exe", "LANoire.exe"],
        ["Bully Scholarship Edition"] = ["Bully.exe"], ["Grand Theft Auto San Andreas"] = ["gta_sa.exe"],
    };

    public ScanResult Scan(CancellationToken ct)
    {
        const string key = @"SOFTWARE\WOW6432Node\Rockstar Games";
        var launcher = SafeIo.FirstExisting(
            reg.GetString(RegRoot.LocalMachine, $@"{key}\Launcher", "InstallFolder") is { Length: > 0 } f ? Path.Combine(f, "Launcher.exe") : null,
            Path.Combine(paths.ProgramFiles, "Rockstar Games", "Launcher", "Launcher.exe"));
        if (launcher is null) return ScanResult.NotInstalled;
        var games = new List<DetectedGame>();
        foreach (var name in reg.SubKeys(RegRoot.LocalMachine, key))
        {
            if (!Exes.TryGetValue(name, out var exes)) continue;
            var dir = reg.GetString(RegRoot.LocalMachine, $@"{key}\{name}", "InstallFolder");
            if (string.IsNullOrEmpty(dir)) continue;
            var exe = SafeIo.FirstExisting([.. exes.Select(e => Path.Combine(dir, e))]);
            if (exe is null) continue;
            games.Add(new DetectedGame
            {
                Platform = Platform, PlatformId = name, Title = name, InstallDir = dir, ExePath = exe, IconPath = exe,
                Launch = new LaunchSpec(LaunchKind.Executable, exe, null, dir),
            });
        }
        return new ScanResult(games, new InstalledLauncher(Platform, "Rockstar Games Launcher", new LaunchSpec(LaunchKind.Executable, launcher)));
    }
}

public sealed class AmazonScanner(KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Amazon;

    public ScanResult Scan(CancellationToken ct)
    {
        var db = Path.Combine(paths.LocalAppData, "Amazon Games", "Data", "Games", "Sql", "GameInstallInfo.sqlite");
        if (!File.Exists(db)) return ScanResult.NotInstalled;
        var games = new List<DetectedGame>();
        var error = ReadOnlyDb.Query(db, "SELECT Id, ProductTitle, InstallDirectory FROM DbSet WHERE Installed = 1", r =>
        {
            if (r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(2) || !Directory.Exists(r.GetString(2))) return;
            games.Add(new DetectedGame
            {
                Platform = Platform, PlatformId = r.GetString(0), Title = r.GetString(1), InstallDir = r.GetString(2),
                Launch = new LaunchSpec(LaunchKind.Uri, "amazon-games://play/" + Uri.EscapeDataString(r.GetString(0))),
            });
        });
        var exe = Path.Combine(paths.LocalAppData, "Amazon Games", "App", "Amazon Games.exe");
        return new ScanResult(games, File.Exists(exe) ? new InstalledLauncher(Platform, "Amazon Games", new LaunchSpec(LaunchKind.Executable, exe)) : null,
            error is null ? null : "The Amazon Games library could not be read.");
    }
}

public sealed class ItchScanner(KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Itch;

    public ScanResult Scan(CancellationToken ct)
    {
        var db = Path.Combine(paths.RoamingAppData, "itch", "db", "butler.db");
        if (!File.Exists(db)) return ScanResult.NotInstalled;
        var games = new List<DetectedGame>();
        var error = ReadOnlyDb.Query(db,
            """
            SELECT c.id, g.title, g.cover_url, l.path, c.install_folder_name, c.installed_size, g.classification
            FROM caves c JOIN games g ON g.id = c.game_id LEFT JOIN install_locations l ON l.id = c.install_location_id
            """, r =>
        {
            if (r.IsDBNull(0) || r.IsDBNull(1)) return;
            if (!r.IsDBNull(6) && r.GetString(6) is not ("game" or "")) return; // tools, books, soundtracks
            var dir = r.IsDBNull(3) || r.IsDBNull(4) ? null : Path.Combine(r.GetString(3), r.GetString(4));
            games.Add(new DetectedGame
            {
                Platform = Platform, PlatformId = r.GetString(0), Title = r.GetString(1), InstallDir = dir,
                CoverUrl = !r.IsDBNull(2) && r.GetString(2).StartsWith("https://", StringComparison.Ordinal) ? r.GetString(2) : null,
                SizeBytes = r.IsDBNull(5) ? null : r.GetInt64(5),
                Launch = new LaunchSpec(LaunchKind.Uri, "itch://caves/" + Uri.EscapeDataString(r.GetString(0)) + "/launch"),
            });
        });
        return new ScanResult(games, new InstalledLauncher(Platform, "itch.io", new LaunchSpec(LaunchKind.Uri, "itch://library")),
            error is null ? null : "The itch.io library could not be read.");
    }
}

public sealed class RobloxScanner(IRegistryReader reg, KnownPaths paths) : IGameScanner
{
    public GamePlatform Platform => GamePlatform.Roblox;

    public ScanResult Scan(CancellationToken ct)
    {
        var versions = Path.Combine(paths.LocalAppData, "Roblox", "Versions");
        // Roblox updates into a new version-* folder each time, so pick the newest rather than remembering one.
        var exe = SafeIo.Dirs(versions).Select(d => Path.Combine(d, "RobloxPlayerBeta.exe")).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (exe is null) return ScanResult.NotInstalled;
        var hasUri = !string.IsNullOrEmpty(reg.GetString(RegRoot.CurrentUser, @"Software\Classes\roblox\shell\open\command", ""));
        return new ScanResult([new DetectedGame
        {
            Platform = Platform, PlatformId = "roblox-player", Title = "Roblox", InstallDir = versions, ExePath = exe, IconPath = exe,
            Launch = hasUri ? new LaunchSpec(LaunchKind.Uri, "roblox://") : new LaunchSpec(LaunchKind.Executable, exe, null, Path.GetDirectoryName(exe)),
        }]);
    }
}

/// <summary>
/// Windows itself remembers which programs it recognised as games (used by Game Bar). Reading that list finds
/// standalone games that belong to no launcher. Read-only; SleekHub never writes there.
/// </summary>
public sealed class WindowsKnownGamesScanner(IRegistryReader reg, KnownPaths paths, Func<string, string?> productName) : IGameScanner
{
    private const string Key = @"System\GameConfigStore\Children";
    public GamePlatform Platform => GamePlatform.Other;

    public ScanResult Scan(CancellationToken ct)
    {
        var games = new Dictionary<string, DetectedGame>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in reg.SubKeys(RegRoot.CurrentUser, Key))
        {
            ct.ThrowIfCancellationRequested();
            var exe = reg.GetString(RegRoot.CurrentUser, $@"{Key}\{id}", "MatchedExeFullPath");
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe) || SafeIo.IsInside(exe, paths.WindowsDir)) continue;
            var file = Path.GetFileNameWithoutExtension(exe);
            if (NotGames.Contains(file)) continue;
            var dir = Path.GetDirectoryName(exe)!;
            var title = productName(exe);
            if (string.IsNullOrWhiteSpace(title)) title = file;
            games.TryAdd(dir, new DetectedGame
            {
                Platform = Platform, PlatformId = exe.ToLowerInvariant(), Title = title.Trim(), InstallDir = dir, ExePath = exe, IconPath = exe,
                Launch = new LaunchSpec(LaunchKind.Executable, exe, null, dir),
            });
        }
        return new ScanResult([.. games.Values]);
    }

    /// <summary>Programs Windows commonly mislabels as games, plus launchers and Java, which other scanners handle.</summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "discord", "steam", "steamwebhelper", "epicgameslauncher", "java", "javaw",
        "obs64", "obs32", "vlc", "spotify", "code", "blender", "unity", "unrealeditor", "robloxstudiobeta", "robloxplayerbeta",
        "prismlauncher", "minecraftlauncher", "minecraft", "galaxyclient", "eadesktop", "playnite.desktopapp", "playnite.fullscreenapp", "SleekHub", "SleekOS",
    };
}

public static class ReadOnlyDb
{
    /// <summary>Opens another app's SQLite file without ever writing to it. Returns an error message on failure.</summary>
    public static string? Query(string file, string sql, Action<SqliteDataReader> row)
    {
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read()) row(r);
            return null;
        }
        catch (Exception e) when (e is SqliteException or InvalidCastException || SafeIo.IsExpected(e)) { return e.Message; }
    }
}

public static partial class CommandLine
{
    /// <summary>Splits a user-typed argument string using the usual quoting rules.</summary>
    public static IReadOnlyList<string> Split(string s)
    {
        var list = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\')
            {
                // Windows' own rule: backslashes only mean something in front of a quote, where two stand for one and a single one keeps the quote.
                var n = 1;
                while (i + n < s.Length && s[i + n] == '\\') n++;
                var quote = i + n < s.Length && s[i + n] == '"';
                sb.Append('\\', quote ? n / 2 : n);
                if (quote && n % 2 == 1) { sb.Append('"'); n++; }
                i += n - 1;
                any = true;
            }
            else if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted) { if (any) { list.Add(sb.ToString()); sb.Clear(); any = false; } }
            else { sb.Append(c); any = true; }
        }
        if (any) list.Add(sb.ToString());
        return list;
    }

    public static string Join(IEnumerable<string> args) =>
        string.Join(' ', args.Select(a => a.Length > 0 && !a.Any(char.IsWhiteSpace) && !a.Contains('"') ? a : "\"" + BeforeQuote().Replace(a, "$1$1$2").Replace("\"", "\\\"") + "\""));
    [System.Text.RegularExpressions.GeneratedRegex(@"(\\+)(""|\z)")] private static partial System.Text.RegularExpressions.Regex BeforeQuote();

    /// <summary>Extracts the executable from a registered command such as <c>"C:\App\app.exe" "%1"</c>.</summary>
    public static string? Executable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        if (command[0] == '"') return command.IndexOf('"', 1) is > 1 and var e ? command[1..e] : null;
        var i = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return i > 0 ? command[..(i + 4)] : command.Split(' ')[0];
    }
}
