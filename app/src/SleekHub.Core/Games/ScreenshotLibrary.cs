using SleekHub.Core.Data;

namespace SleekHub.Core.Games;

/// <param name="Game">The title of the game, as far as the folder or file name tells.</param>
public sealed record Screenshot(string Path, string Game, DateTime TakenUtc);

/// <summary>Every screenshot on this PC that a game or a recorder made. It looks only in the folders those tools use, never through all your pictures.</summary>
public static class ScreenshotLibrary
{
    public const string OtherSteam = "Other Steam games", OtherCaptures = "Other captures";

    /// <param name="minecraftFolder">The folder a Minecraft installation plays in, or null for other games.</param>
    public static IReadOnlyList<Screenshot> Find(IReadOnlyList<Game> games, KnownPaths paths, string? steam, Func<Game, string?> minecraftFolder, CancellationToken ct = default)
    {
        var found = new Dictionary<string, Screenshot>(StringComparer.OrdinalIgnoreCase);
        void Add(string dir, Func<string, string?> title)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
                    if (Captures.Pictures.Contains(f.Extension.ToLowerInvariant()) && f.Length > 0 && title(f.Name) is { } t) found.TryAdd(f.FullName, new Screenshot(f.FullName, t, f.LastWriteTimeUtc));
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }

        foreach (var g in games) if (minecraftFolder(g) is { } dir) Add(Path.Combine(dir, "screenshots"), _ => g.Title);

        if (steam is not null)
        {
            var byId = games.Where(g => g.Platform == GamePlatform.Steam).GroupBy(g => g.PlatformId).ToDictionary(g => g.Key, g => g.First().Title);
            foreach (var user in SafeIo.Dirs(Path.Combine(steam, "userdata")))
                foreach (var app in SafeIo.Dirs(Path.Combine(user, "760", "remote")))
                    Add(Path.Combine(app, "screenshots"), _ => byId.GetValueOrDefault(Path.GetFileName(app), OtherSteam));
        }

        var byName = new Dictionary<string, string>();
        foreach (var g in games) foreach (var t in new[] { g.Title, g.DetectedTitle }) if (Captures.Key(t) is { Length: > 1 } k) byName.TryAdd(k, g.Title);
        var videos = Path.Combine(paths.UserProfile, "Videos");
        // Game Bar pictures carry the window's title. One without a match is still a capture, only not of a known game.
        Add(Path.Combine(videos, "Captures"), n => byName.GetValueOrDefault(Captures.Key(Captures.BeforeDate(Path.GetFileNameWithoutExtension(n))), OtherCaptures));
        foreach (var top in new[] { Path.Combine(videos, "NVIDIA"), Path.Combine(videos, "Radeon ReLive") })
            foreach (var d in SafeIo.Dirs(top)) Add(d, _ => byName.GetValueOrDefault(Captures.Key(Path.GetFileName(d)), Path.GetFileName(d)));
        // The Videos folder is the user's own. Only folders named after one of their games count there.
        foreach (var d in SafeIo.Dirs(videos)) if (byName.TryGetValue(Captures.Key(Path.GetFileName(d)), out var title)) Add(d, _ => title);
        return [.. found.Values.OrderByDescending(s => s.TakenUtc).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The heading a picture stands under: near days by name, everything older by month.</summary>
    public static string Heading(DateTime local, DateTime today)
    {
        var d = (today.Date - local.Date).Days;
        return d <= 0 ? "Today" : d == 1 ? "Yesterday" : d < 7 ? "Last seven days" : local.ToString("MMMM yyyy");
    }
}

/// <summary>Which pictures the user marked. Only the file's place is kept, not the picture.</summary>
public sealed class LikedPictures(Database db)
{
    public HashSet<string> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT path FROM pictures_liked", null);
        using var r = cmd.ExecuteReader();
        var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read()) s.Add(r.GetString(0));
        return s;
    }
    public void Set(string path, bool liked)
    {
        using var c = db.Open();
        if (liked) Database.Exec(c, "INSERT OR IGNORE INTO pictures_liked(path, at_utc) VALUES($p,$n)", null, ("$p", path), ("$n", Database.Iso(DateTime.UtcNow)));
        else Database.Exec(c, "DELETE FROM pictures_liked WHERE path=$p COLLATE NOCASE", null, ("$p", path));
    }
}
