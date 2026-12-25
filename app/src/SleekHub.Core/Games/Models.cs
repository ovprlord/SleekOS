namespace SleekHub.Core.Games;

public enum GamePlatform
{
    Steam, Epic, Gog, Xbox, Minecraft, Prism, Ea, Ubisoft, BattleNet, Riot, Rockstar, Amazon, Itch, Roblox, Other, Manual,
}

public enum LaunchKind { Executable, Uri, PackagedApp }

/// <summary>How a game is started. Only executables, registered launcher URIs and packaged-app ids are possible; never a shell command.</summary>
public sealed record LaunchSpec(LaunchKind Kind, string Target, IReadOnlyList<string>? Arguments = null, string? WorkingDirectory = null)
{
    public IReadOnlyList<string> Args => Arguments ?? [];
}

/// <summary>A game found by a scanner, before it is merged with what the user has customised.</summary>
public sealed record DetectedGame
{
    public required GamePlatform Platform { get; init; }
    /// <summary>Stable id within the platform. Together with Platform this is the merge key.</summary>
    public required string PlatformId { get; init; }
    public required string Title { get; init; }
    public required LaunchSpec Launch { get; init; }
    public string? InstallDir { get; init; }
    public string? ExePath { get; init; }
    public string? CoverPath { get; init; }
    public string? CoverUrl { get; init; }
    public string? IconPath { get; init; }
    public string? Subtitle { get; init; }
    public string? Group { get; init; }
    public long? SizeBytes { get; init; }
    /// <summary>Playtime reported by the launcher itself, when it keeps one.</summary>
    public TimeSpan? LauncherPlaytime { get; init; }
    public DateTime? LastPlayedUtc { get; init; }
}

public sealed class Game
{
    public long Id { get; set; }
    public GamePlatform Platform { get; set; }
    public string PlatformId { get; set; } = "";
    public string DetectedTitle { get; set; } = "";
    public string? CustomTitle { get; set; }
    public LaunchSpec Launch { get; set; } = new(LaunchKind.Executable, "");
    public string? InstallDir { get; set; }
    public string? ExePath { get; set; }
    public string? CoverPath { get; set; }
    public string? CustomCoverPath { get; set; }
    public string? CoverUrl { get; set; }
    public string? IconPath { get; set; }
    public string? Subtitle { get; set; }
    public string? Group { get; set; }
    public string? Notes { get; set; }
    public long? SizeBytes { get; set; }
    public bool Favorite { get; set; }
    /// <summary>User removed it from SleekHub. Kept so a rescan does not bring it back.</summary>
    public bool Hidden { get; set; }
    /// <summary>False when the launcher no longer reports it as installed.</summary>
    public bool Installed { get; set; } = true;
    public DateTime AddedUtc { get; set; }
    public DateTime? LauncherLastPlayedUtc { get; set; }
    public TimeSpan? LauncherPlaytime { get; set; }
    public DateTime? TrackedLastPlayedUtc { get; set; }
    public TimeSpan TrackedPlaytime { get; set; }
    public List<string> Categories { get; set; } = [];

    public string Title => string.IsNullOrWhiteSpace(CustomTitle) ? DetectedTitle : CustomTitle!;
    public string? EffectiveCover => !string.IsNullOrEmpty(CustomCoverPath) ? CustomCoverPath : CoverPath;
    /// <summary>
    /// The launcher's own total when it has one, because it already includes sessions we also observed; adding both would double count.
    /// </summary>
    public TimeSpan Playtime => LauncherPlaytime is { } l && l > TrackedPlaytime ? l : TrackedPlaytime;
    public DateTime? LastPlayedUtc =>
        LauncherLastPlayedUtc is { } a && TrackedLastPlayedUtc is { } b ? (a > b ? a : b) : LauncherLastPlayedUtc ?? TrackedLastPlayedUtc;
}

public sealed class GameProfile
{
    public long GameId { get; set; }
    /// <summary>Power plan to use while the game runs; the previous plan is put back afterwards.</summary>
    public Guid? PowerScheme { get; set; }
    public bool MinimizeOnLaunch { get; set; } = true;
    /// <summary>Before launching, list background apps using a lot of CPU or memory so the user can decide.</summary>
    public bool CheckBackgroundApps { get; set; }
    public bool IsDefault => PowerScheme is null && MinimizeOnLaunch && !CheckBackgroundApps;
}

public sealed record InstalledLauncher(GamePlatform Platform, string Name, LaunchSpec Launch);

public sealed record ScanResult(IReadOnlyList<DetectedGame> Games, InstalledLauncher? Launcher = null, string? Warning = null)
{
    public static readonly ScanResult NotInstalled = new([]);
}

public interface IGameScanner
{
    GamePlatform Platform { get; }
    ScanResult Scan(CancellationToken ct);
    /// <summary>Folders whose changes mean games were installed or removed. Watched so the library updates itself.</summary>
    IReadOnlyList<string> WatchFolders => [];
}

public static class PlatformInfo
{
    public static string Name(GamePlatform p) => p switch
    {
        GamePlatform.Epic => "Epic Games",
        GamePlatform.Gog => "GOG",
        GamePlatform.Prism => "Prism Launcher",
        GamePlatform.Ea => "EA app",
        GamePlatform.Ubisoft => "Ubisoft Connect",
        GamePlatform.BattleNet => "Battle.net",
        GamePlatform.Riot => "Riot Games",
        GamePlatform.Amazon => "Amazon Games",
        GamePlatform.Itch => "itch.io",
        GamePlatform.Other => "Other",
        GamePlatform.Manual => "Added by you",
        _ => p.ToString(),
    };
}
