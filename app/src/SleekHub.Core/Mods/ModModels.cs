using SleekHub.Core.Text;

namespace SleekHub.Core.Mods;

public enum ModSource { Modrinth, CurseForge }
public enum ContentKind { Mod, ResourcePack, Shader, Modpack }
public enum ReleaseChannel { Release, Beta, Alpha }

/// <summary>Where content goes and what it must be compatible with.</summary>
public sealed record MinecraftTarget(string Name, string GameDir, string? MinecraftVersion, string? Loader, bool PrismIndex)
{
    /// <summary>Lower-case id used by both sites, or null for vanilla.</summary>
    public string? LoaderId => Loader?.ToLowerInvariant() is { Length: > 0 } l and not "vanilla" ? l : null;
    public string Folder(ContentKind k) => Path.Combine(GameDir, k switch { ContentKind.ResourcePack => "resourcepacks", ContentKind.Shader => "shaderpacks", _ => "mods" });
}

public sealed record ModProject(ModSource Source, string Id, string Slug, string Title, string Summary, string? Author, string? IconUrl, long Downloads, DateTime? UpdatedUtc, string PageUrl);

public sealed record ModPicture(string Url, string FullUrl, string? Caption);
public sealed record ModLink(string Name, string Url);
/// <summary>Everything on a project's own page that is worth showing here.</summary>
public sealed record ModDetails(ModProject Project, IReadOnlyList<DocBlock> About, IReadOnlyList<ModPicture> Pictures, IReadOnlyList<string> Categories, IReadOnlyList<ModLink> Links, string? License);

public sealed record ModDependency(string ProjectId, string? VersionId);

public sealed record ModFile
{
    public required ModSource Source { get; init; }
    public required string ProjectId { get; init; }
    public required string VersionId { get; init; }
    public required string VersionName { get; init; }
    public required string FileName { get; init; }
    /// <summary>Null when the author does not allow other apps to download it (a CurseForge setting).</summary>
    public string? Url { get; init; }
    public string? Sha1 { get; init; }
    public string? Sha512 { get; init; }
    public long Size { get; init; }
    public ReleaseChannel Channel { get; init; }
    public DateTime? PublishedUtc { get; init; }
    public IReadOnlyList<string> GameVersions { get; init; } = [];
    public IReadOnlyList<string> Loaders { get; init; } = [];
    public IReadOnlyList<ModDependency> Requires { get; init; } = [];
}

/// <summary>An installed file that one of the sites recognised.</summary>
public sealed record KnownFile(string Path, ModFile Current);
public sealed record ModUpdate(string Path, string Title, ModFile Current, ModFile New);
public sealed record InstallStep(ModProject Project, ModFile File, ContentKind Kind, bool IsDependency);
public sealed record InstallPlan(IReadOnlyList<InstallStep> Steps, IReadOnlyList<string> Problems);

public sealed class ModException(string message, Exception? inner = null) : Exception(message, inner);

public interface IModSource
{
    ModSource Source { get; }
    bool Available { get; }
    Task<IReadOnlyList<ModProject>> SearchAsync(string text, ContentKind kind, MinecraftTarget? target, int offset, CancellationToken ct, ModSort sort = ModSort.Best, ModCategory? category = null);
    Task<ModDetails> DetailsAsync(string projectId, CancellationToken ct);
    /// <summary>What the author wrote about one version. Empty when nothing was written.</summary>
    Task<IReadOnlyList<DocBlock>> ChangesAsync(ModFile file, CancellationToken ct);
    /// <summary>Compatible files, newest first.</summary>
    Task<IReadOnlyList<ModFile>> FilesAsync(string projectId, ContentKind kind, MinecraftTarget? target, CancellationToken ct);
    Task<IReadOnlyList<ModProject>> ProjectsAsync(IReadOnlyCollection<string> ids, CancellationToken ct);
    /// <summary>Recognises local files by content hash, never by name.</summary>
    Task<IReadOnlyList<KnownFile>> IdentifyAsync(IReadOnlyList<string> files, CancellationToken ct);
    /// <summary>For each recognised file, the newest one that fits, which can be the same file. Files with nothing that fits are left out.</summary>
    Task<IReadOnlyList<(KnownFile Old, ModFile Fits)>> LatestAsync(IReadOnlyList<KnownFile> files, MinecraftTarget target, bool allowBeta, CancellationToken ct);
    /// <summary>For each recognised file, the newest compatible one if it is different.</summary>
    Task<IReadOnlyList<(KnownFile Old, ModFile New)>> UpdatesAsync(IReadOnlyList<KnownFile> files, MinecraftTarget target, bool allowBeta, CancellationToken ct);
}
