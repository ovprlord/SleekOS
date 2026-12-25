namespace SleekHub.Core.Minecraft;

public enum PrismFlavor { Prism, MultiMc }

/// <summary>A located Prism Launcher (or MultiMC, which it was forked from and shares its on-disk format with).</summary>
public sealed record PrismInstall(PrismFlavor Flavor, string ExePath, string DataDir, string InstancesDir, string IconsDir)
{
    public string Name => Flavor == PrismFlavor.Prism ? "Prism Launcher" : "MultiMC";
}

public sealed record PrismInstance
{
    /// <summary>Folder name. This is the id Prism's command line expects.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Dir { get; init; }
    public string? MinecraftVersion { get; init; }
    public string? Loader { get; init; }
    public string? LoaderVersion { get; init; }
    public string? Group { get; init; }
    public string? Notes { get; init; }
    public string? IconPath { get; init; }
    public string? ModpackName { get; init; }
    public string? ModpackVersion { get; init; }
    /// <summary>Where Prism got the pack from, when it came from one of the two sites.</summary>
    public Mods.ModSource? ModpackSource { get; init; }
    public string? ModpackId { get; init; }
    public string? ModpackVersionId { get; init; }
    public TimeSpan TotalPlayed { get; init; }
    public DateTime? LastLaunchUtc { get; init; }

    /// <summary>The game folder: Prism uses ".minecraft" for older instances and "minecraft" for newer ones.</summary>
    public string GameDir =>
        Directory.Exists(Path.Combine(Dir, ".minecraft")) ? Path.Combine(Dir, ".minecraft") : Path.Combine(Dir, "minecraft");

    public string VersionLabel =>
        string.Join(" ", new[] { Loader ?? "Vanilla", MinecraftVersion }.Where(s => !string.IsNullOrEmpty(s)));
}

public sealed record MinecraftWorld(string FolderName, string Name, string? IconPath, DateTime? LastPlayedUtc, string? GameMode, string? Version, bool Hardcore);
public sealed record MinecraftServer(string Name, string Address, string? Icon = null);
public sealed record MinecraftMod(string FilePath, string Name, string? Version, bool Enabled, long SizeBytes, string? IconEntry = null, bool WideIcon = false)
{
    public string FileName => Path.GetFileName(FilePath);
    /// <summary>The picture inside the mod file, as "file!/entry".</summary>
    public string? Icon => IconEntry is null ? null : FilePath + "!/" + IconEntry;
}

public sealed record PrismInstanceDetails(
    IReadOnlyList<MinecraftWorld> Worlds, IReadOnlyList<MinecraftServer> Servers, IReadOnlyList<MinecraftMod> Mods,
    int ResourcePacks, int ShaderPacks, IReadOnlyList<string> Screenshots, string? LatestLog, IReadOnlyList<string> CrashReports);
