namespace SleekHub.Core.Games;

/// <summary>Screenshots of a game taken with Steam, the Xbox Game Bar or an NVIDIA/AMD recorder, found where those tools put them.</summary>
public static class Captures
{
    internal static readonly string[] Pictures = [".png", ".jpg", ".jpeg"];

    public static IReadOnlyList<string> Find(Game g, KnownPaths paths, string? steam, CancellationToken ct = default)
    {
        var found = new List<string>();
        if (g.Platform == GamePlatform.Steam && steam is not null && g.PlatformId.All(char.IsAsciiDigit))
            foreach (var u in SafeIo.Dirs(Path.Combine(steam, "userdata"))) found.AddRange(SafeIo.Files(Path.Combine(u, "760", "remote", g.PlatformId, "screenshots")));
        var titles = new[] { g.Title, g.DetectedTitle }.Select(Key).Where(k => k.Length > 1).ToHashSet();
        var videos = Path.Combine(paths.UserProfile, "Videos");
        // Game Bar names a picture after the window title, then the date: "Rally Unlimited 2026-03-01 20-15-33.png", with the date in the user's own format.
        foreach (var f in SafeIo.Files(Path.Combine(videos, "Captures"))) if (titles.Contains(Key(BeforeDate(Path.GetFileNameWithoutExtension(f))))) found.Add(f);
        // The recorders make one folder for each game.
        foreach (var top in new[] { videos, Path.Combine(videos, "NVIDIA"), Path.Combine(videos, "Radeon ReLive") })
            foreach (var d in SafeIo.Dirs(top)) if (titles.Contains(Key(Path.GetFileName(d)))) found.AddRange(SafeIo.Files(d));
        ct.ThrowIfCancellationRequested();
        return [.. found.Where(f => Pictures.Contains(Path.GetExtension(f).ToLowerInvariant())).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(When)];
    }

    private static DateTime When(string f) { try { return File.GetLastWriteTimeUtc(f); } catch (Exception e) when (SafeIo.IsExpected(e)) { return default; } }
    internal static string Key(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
    internal static string BeforeDate(string n) => System.Text.RegularExpressions.Regex.Replace(n, @"\s+\d{1,4}[-_. ]\d{1,2}[-_. ]\d{1,4}\s.*$", "");
}
