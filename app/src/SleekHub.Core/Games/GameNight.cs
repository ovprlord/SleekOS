using System.Text.Json;
using SleekHub.Core.Data;

namespace SleekHub.Core.Games;

public sealed record SharedGame(string Title, string Platform);
public sealed record FriendList(string Name, DateTime MadeUtc, IReadOnlyList<SharedGame> Games);
public sealed record CommonGame(string Title, IReadOnlyList<string> Owners);

/// <summary>Game lists that friends swap as small files. Only titles and shops are in them: no playtime, folders or accounts.</summary>
public sealed class GameNight(Database db)
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private const string Kind = "sleekhub-games", KindBefore = "sleekos-games";
    private sealed record Wire(string Format, string Name, DateTime Made, IReadOnlyList<SharedGame> Games);

    public static string Write(string name, IEnumerable<Game> games, DateTime utc) => JsonSerializer.Serialize(new Wire(Kind, name.Trim(), utc,
        [.. games.Where(g => !g.Hidden && g.Platform is not (GamePlatform.Prism or GamePlatform.Manual)).Select(g => new SharedGame(g.Title, PlatformInfo.Name(g.Platform))).DistinctBy(g => Plain(g.Title)).OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase)]),
        new JsonSerializerOptions { WriteIndented = true });

    public static FriendList Read(string file)
    {
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("That file is far too large for a game list.");
        try
        {
            var w = JsonSerializer.Deserialize<Wire>(File.ReadAllText(file));
            if (w is not { Format: Kind or KindBefore, Name: not null, Games: not null }) throw new InvalidDataException("That is not a game list from SleekHub.");
            var name = new string([.. w.Name.Where(c => !char.IsControl(c)).Take(40)]).Trim();
            return new FriendList(name.Length > 0 ? name : "Friend", w.Made, [.. w.Games.Where(g => g is { Title.Length: > 0 and < 300 }).Take(20000)]);
        }
        catch (JsonException e) { throw new InvalidDataException("That is not a game list from SleekHub.", e); }
    }

    public IReadOnlyList<FriendList> Friends()
    {
        using var c = db.Open();
        try { return Database.Scalar(c, "SELECT value FROM settings WHERE key='friends'") is string s ? JsonSerializer.Deserialize<List<FriendList>>(s) ?? [] : []; }
        catch (JsonException) { return []; }
    }
    private void Save(IEnumerable<FriendList> l) { using var c = db.Open(); Database.Exec(c, "INSERT OR REPLACE INTO settings(key, value) VALUES('friends', $v)", null, ("$v", JsonSerializer.Serialize(l))); }
    /// <summary>A newer list from the same friend replaces the old one.</summary>
    public void Add(FriendList f) => Save(Friends().Where(x => !x.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)).Append(f).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase));
    public void Remove(string name) => Save(Friends().Where(x => x.Name != name));

    /// <summary>Titles compared without case, spaces, marks and edition words, because shops write them differently.</summary>
    public static string Plain(string t)
    {
        var s = string.Concat(t.Normalize(System.Text.NormalizationForm.FormD).Where(c => char.IsAsciiLetterOrDigit(c) || c == ' ')).ToLowerInvariant();
        foreach (var w in new[] { "game of the year edition", "goty edition", "definitive edition", "deluxe edition", "standard edition", "java edition" }) s = s.Replace(w, "", StringComparison.Ordinal);
        s = s.Replace(" ", "");
        return s.Length > 0 ? s : t.Trim().ToLowerInvariant();
    }

    /// <summary>What everyone has first, then what only one person lacks.</summary>
    public static IReadOnlyList<CommonGame> Common(IReadOnlyList<(string Name, IEnumerable<string> Titles)> people)
    {
        var d = new Dictionary<string, (string Title, List<string> Who)>();
        foreach (var (name, titles) in people)
        foreach (var t in titles.DistinctBy(Plain))
        {
            if (!d.TryGetValue(Plain(t), out var x)) d[Plain(t)] = x = (t, []);
            x.Who.Add(name);
        }
        return [.. d.Values.Where(x => x.Who.Count >= Math.Max(2, people.Count - 1)).OrderByDescending(x => x.Who.Count).ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).Select(x => new CommonGame(x.Title, x.Who))];
    }
}

/// <param name="Bytes">What is left to download, when Steam has worked that out.</param>
public sealed record PendingUpdate(string AppId, string Title, long? Bytes, bool Started);

/// <summary>Reads which installed Steam games wait for an update. Steam writes this down itself; other launchers do not.</summary>
public static class SteamUpdates
{
    public static IReadOnlyList<PendingUpdate> Find(string steam)
    {
        var l = new List<PendingUpdate>();
        foreach (var lib in SteamScanner.LibraryFolders(steam))
        foreach (var acf in SafeIo.Files(Path.Combine(lib, "steamapps"), "appmanifest_*.acf"))
            if (SafeIo.ReadText(acf) is { } t && Parse(t) is { } p) l.Add(p);
        return [.. l.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)];
    }
    public static PendingUpdate? Parse(string acf)
    {
        var app = Text.Vdf.Parse(acf)["AppState"];
        if (app?.Str("appid") is not { Length: > 0 } id || app.Str("name") is not { Length: > 0 } name || !int.TryParse(app.Str("StateFlags"), out var f)) return null;
        // 4 is installed, 2 is "needs an update". Paused and running updates carry higher bits as well.
        if ((f & 4) == 0 || (f & (2 | 256 | 512 | 1024)) == 0) return null;
        _ = long.TryParse(app.Str("BytesToDownload"), out var all);
        _ = long.TryParse(app.Str("BytesDownloaded"), out var got);
        return new PendingUpdate(id, name.Trim(), all > got ? all - got : null, got > 0);
    }

    /// <summary>True once per chosen evening, within three hours after the time, so a PC that was asleep still catches up.</summary>
    public static bool Due(DateTime now, TimeSpan at, IReadOnlyCollection<DayOfWeek> days, DateTime? last) =>
        days.Contains(now.DayOfWeek) && now.TimeOfDay >= at && now.TimeOfDay < at + TimeSpan.FromHours(3) && last?.Date != now.Date;
}
