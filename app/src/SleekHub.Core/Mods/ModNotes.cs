using System.Text.RegularExpressions;
using SleekHub.Core.Text;

namespace SleekHub.Core.Mods;

/// <summary>What the author wrote about one version.</summary>
public sealed record ModNote(ModFile File, IReadOnlyList<DocBlock> Text);
/// <param name="Left">Older versions in between that were not fetched.</param>
public sealed record UpdateNotes(IReadOnlyList<ModNote> Notes, int Left);

/// <summary>The notes of every version between the installed one and the new one, newest first.</summary>
public static partial class ModNotes
{
    public const int Most = 12;

    public static async Task<UpdateNotes> ReadAsync(IModSource source, ModUpdate u, MinecraftTarget t, bool beta, CancellationToken ct)
    {
        if (source is ModrinthSource m)
        {
            var all = Between(await m.NotesAsync(u.New.ProjectId, t, ct), n => n.File, u, beta);
            if (all.Count == 0) all = [new(u.New, await m.ChangesAsync(u.New, ct))];
            return new([.. all.Take(Most)], Math.Max(0, all.Count - Most));
        }
        // CurseForge wants one request for each version, so fewer are fetched.
        const int few = 5;
        var files = Between(await source.FilesAsync(u.New.ProjectId, ContentKind.Mod, t, ct), f => f, u, beta);
        if (files.Count == 0) files = [u.New];
        var l = new List<ModNote>();
        foreach (var f in files.Take(few)) l.Add(new(f, await source.ChangesAsync(f, ct)));
        return new(l, Math.Max(0, files.Count - few));
    }

    /// <summary>After the installed version, up to and with the new one. Betas count only if the user takes them or the new one is one.</summary>
    public static IReadOnlyList<T> Between<T>(IEnumerable<T> all, Func<T, ModFile> file, ModUpdate u, bool beta) =>
        [.. all.Where(x => file(x) is var f && (f.VersionId == u.New.VersionId || f.VersionId != u.Current.VersionId && f.PublishedUtc > u.Current.PublishedUtc && f.PublishedUtc < u.New.PublishedUtc && (beta || f.Channel <= u.New.Channel)))
            .DistinctBy(x => file(x).VersionId).OrderByDescending(x => file(x).PublishedUtc)];

    [GeneratedRegex(@"\bbreaking\b|\bback\s?up\b|\bincompatib|\bcorrupt|not compatible|no longer (?:supports?|compatible)|\breset\w* (?:your |the )?config|\bdelete (?:your |the )?(?:old )?config|before updating", RegexOptions.IgnoreCase, 500)] private static partial Regex Careful();
    /// <summary>The first line that sounds like it could matter to a world or a config.</summary>
    public static string? Warning(IEnumerable<ModNote> notes)
    {
        try { return notes.SelectMany(n => n.Text).FirstOrDefault(b => b.Kind is not DocKind.Code && Careful().IsMatch(b.Text))?.Text is { } s ? s.Length > 220 ? s[..220].TrimEnd() + "…" : s : null; }
        catch (RegexMatchTimeoutException) { return null; }
    }
}
