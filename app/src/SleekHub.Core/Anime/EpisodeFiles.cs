using System.Globalization;
using System.Text.RegularExpressions;

namespace SleekHub.Core.Anime;

public sealed record EpisodeFile(string Path, int? Number) { public string Name => System.IO.Path.GetFileName(Path); }

/// <summary>The user's own video files. Read only: nothing is renamed or moved.</summary>
public static partial class EpisodeFiles
{
    private static readonly string[] Types = [".mkv", ".mp4", ".m4v", ".avi", ".mov", ".webm", ".wmv"];

    /// <summary>Videos in a folder and one level below it, such as a folder per season.</summary>
    public static IReadOnlyList<EpisodeFile> In(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return [];
        return [.. SafeIo.Dirs(folder).Prepend(folder).SelectMany(d => SafeIo.Files(d)).Where(f => Types.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()))
            .Select(f => new EpisodeFile(f, Number(System.IO.Path.GetFileNameWithoutExtension(f)))).OrderBy(f => f.Number ?? int.MaxValue).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The episode number in a file name, or null when there is none that is certain.</summary>
    public static int? Number(string name)
    {
        // Groups, sizes and checksums sit in brackets; the year and the picture height are not episodes either.
        var s = Noise().Replace(Brackets().Replace(name.Replace('_', ' '), " "), " ");
        foreach (var r in new[] { SeasonEpisode(), Word(), Dash() })
            if (r.Match(s) is { Success: true } m) return Read(m);
        var all = Loose().Matches(s);
        return all.Count == 1 ? Read(all[0]) : null;
    }
    private static int? Read(Match m) => int.TryParse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and < 5000 ? n : null;

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")] private static partial Regex Brackets();
    [GeneratedRegex(@"\b(?:\d{3,4}[pi]|[xh]\.?26[45]|10.?bit|8.?bit|(?:19|20)\d\d|(?:aac|ddp?|flac)\d(?:\.\d)?|\d{3,4}x\d{3,4})\b", RegexOptions.IgnoreCase)] private static partial Regex Noise();
    [GeneratedRegex(@"\bs\d{1,2}[ .]?e(\d{1,4})(?!\d)", RegexOptions.IgnoreCase)] private static partial Regex SeasonEpisode();
    [GeneratedRegex(@"\b(?:episode|ep|e)[ .]?(\d{1,4})(?!\d)", RegexOptions.IgnoreCase)] private static partial Regex Word();
    [GeneratedRegex(@"\s[-–]\s*(\d{1,4})(?:v\d)?(?=\s|$|\.)", RegexOptions.IgnoreCase)] private static partial Regex Dash();
    [GeneratedRegex(@"(?<![\w.])(\d{1,4})(?:v\d)?(?![\w])", RegexOptions.IgnoreCase)] private static partial Regex Loose();
}
