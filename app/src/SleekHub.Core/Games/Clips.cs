namespace SleekHub.Core.Games;

public sealed record Clip(string Path, long Size, DateTime ChangedUtc)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Folder => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path) ?? "");
}
/// <param name="Height">Null keeps the picture size.</param>
public sealed record ClipPlan(uint VideoBitrate, uint AudioBitrate, uint? Height);

public static class Clips
{
    private static readonly string[] Types = [".mp4", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".m4v"];

    /// <summary>Recordings in the Videos folder, where Game Bar, NVIDIA, AMD and OBS put theirs. Newest first.</summary>
    public static IReadOnlyList<Clip> Find(IEnumerable<string> folders, int max = 1000)
    {
        var o = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden };
        var l = new Dictionary<string, Clip>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in folders.Where(Directory.Exists))
            try { foreach (var i in new DirectoryInfo(f).EnumerateFiles("*", o)) if (Types.Contains(i.Extension.ToLowerInvariant())) l[i.FullName] = new Clip(i.FullName, i.Length, i.LastWriteTimeUtc); }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        return [.. l.Values.OrderByDescending(c => c.ChangedUtc).Take(max)];
    }

    /// <summary>The bitrate that fits a clip into a size, with a tenth to spare because encoders overshoot. Null when it could only look awful.</summary>
    public static ClipPlan? Fit(double seconds, long maxBytes, uint height)
    {
        if (seconds <= 0) return null;
        var total = maxBytes * 8 * 0.9 / seconds;
        var audio = total > 1_500_000 ? 128_000u : 96_000u;
        var video = total - audio;
        if (video < 250_000) return null;
        // Fewer pixels look better than a full picture that is starved of data.
        uint want = video >= 6_000_000 ? 1440u : video >= 3_000_000 ? 1080u : video >= 1_300_000 ? 720u : video >= 700_000 ? 540u : 360u;
        return new ClipPlan((uint)Math.Min(video, 20_000_000), audio, want < height ? want : null);
    }

    public static string FreeName(string source, string suffix)
    {
        var dir = Path.GetDirectoryName(source)!;
        var name = Path.GetFileNameWithoutExtension(source) + " " + suffix;
        var f = Path.Combine(dir, name + ".mp4");
        for (var n = 2; File.Exists(f); n++) f = Path.Combine(dir, $"{name} {n}.mp4");
        return f;
    }
}
