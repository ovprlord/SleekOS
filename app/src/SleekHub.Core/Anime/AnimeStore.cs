using System.Text.Json;
using SleekHub.Core.Data;

namespace SleekHub.Core.Anime;

public enum AnimeState { Watching, Planned, Finished }

/// <summary>A show the user keeps. How far they are is what they marked: no service shares it.</summary>
public sealed record AnimeShow(AnimeInfo Info, AnimeState State, string? Service, string? Link, string? Folder, int Watched, DateTime TouchedUtc, DateTime? CheckedUtc)
{
    public int Next => Watched + 1;
    public bool AllSeen => Info.Episodes is { } n && Watched >= n;
    /// <summary>False only when AniList says the next episode is not out yet.</summary>
    public bool NextIsOut(DateTime nowUtc) => Info.Aired(nowUtc) is not { } a || Next <= a;

    /// <summary>The chosen service, or the first one that has the show.</summary>
    public string Where => Service ?? Info.Links.FirstOrDefault()?.Service ?? (Folder is not null ? Services.Files : Services.Crunchyroll);

    /// <summary>The best address for an episode, and whether it is the episode itself, the show's page or only a search.</summary>
    public (string Url, Landing On) Open(string service, int episode)
    {
        var own = Services.Read(Link);
        if (service == Services.Crunchyroll && own?.Service != service && Info.EpisodeLinks.FirstOrDefault(e => e.Number == episode) is { } e) return (e.Url, Landing.Episode);
        if (own?.Service == service) return (own.Url, Landing.Show);
        return Info.LinkOf(service) is { } u ? (u, Landing.Show) : (Services.SearchUrl(service, Info.Title), Landing.Search);
    }
}
public enum Landing { Episode, Show, Search }
public sealed record Spot(double Seconds, double Length)
{
    public double Part => Length > 0 ? Math.Clamp(Seconds / Length, 0, 1) : 0;
    /// <summary>The credits do not count.</summary>
    public bool Seen => Part >= 0.9;
}

public sealed class AnimeStore(Database db)
{
    public IReadOnlyList<AnimeShow> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT * FROM anime ORDER BY touched_utc DESC", null);
        using var r = cmd.ExecuteReader();
        var l = new List<AnimeShow>();
        while (r.Read())
        {
            AnimeInfo? i;
            try { i = JsonSerializer.Deserialize<AnimeInfo>(r.GetString(r.GetOrdinal("info"))); } catch (JsonException) { continue; }
            if (i is null) continue;
            l.Add(new AnimeShow(i, Enum.TryParse<AnimeState>(r.StrOrNull("state"), out var s) ? s : AnimeState.Planned, r.StrOrNull("service"), r.StrOrNull("link"), r.StrOrNull("folder"),
                (int)r.GetInt64(r.GetOrdinal("watched")), Database.Date(r.GetString(r.GetOrdinal("touched_utc"))), r.DateOrNull("checked_utc")));
        }
        return l;
    }
    public AnimeShow? Get(int id) => All().FirstOrDefault(s => s.Info.Id == id);

    public void Add(AnimeInfo i, AnimeState state)
    {
        using var c = db.Open();
        var now = Database.Iso(DateTime.UtcNow);
        Database.Exec(c, "INSERT OR IGNORE INTO anime(id, info, state, added_utc, touched_utc, checked_utc) VALUES($i,$j,$s,$n,$n,$n)", null, ("$i", i.Id), ("$j", JsonSerializer.Serialize(i)), ("$s", state.ToString()), ("$n", now));
    }
    /// <summary>Puts a removed show back exactly as it was.</summary>
    public void Restore(AnimeShow s) { Add(s.Info, s.State); Save(s); }
    public void Remove(int id) { using var c = db.Open(); Database.Exec(c, "DELETE FROM anime WHERE id=$i", null, ("$i", id)); }

    /// <summary>Saves what the user decides: list, service, link, folder and progress.</summary>
    public void Save(AnimeShow s)
    {
        using var c = db.Open();
        Database.Exec(c, "UPDATE anime SET state=$s, service=$v, link=$l, folder=$f, watched=$w, touched_utc=$n WHERE id=$i", null,
            ("$i", s.Info.Id), ("$s", s.State.ToString()), ("$v", s.Service), ("$l", s.Link), ("$f", s.Folder), ("$w", s.Watched), ("$n", Database.Iso(s.TouchedUtc)));
    }

    /// <summary>Marks episodes up to a number as seen. The last one finishes the show, going back reopens it.</summary>
    public AnimeShow SetWatched(AnimeShow s, int episodes)
    {
        episodes = Math.Clamp(episodes, 0, s.Info.Episodes ?? 9999);
        var done = s.Info.Episodes is { } n && episodes >= n;
        s = s with { Watched = episodes, State = done ? AnimeState.Finished : episodes > 0 || s.State == AnimeState.Finished ? AnimeState.Watching : s.State, TouchedUtc = DateTime.UtcNow };
        Save(s);
        return s;
    }

    public void SetInfo(IEnumerable<AnimeInfo> fresh, DateTime utc)
    {
        using var c = db.Open();
        foreach (var i in fresh) Database.Exec(c, "UPDATE anime SET info=$j, checked_utc=$n WHERE id=$i", null, ("$i", i.Id), ("$j", JsonSerializer.Serialize(i)), ("$n", Database.Iso(utc)));
    }

    /// <summary>Shows being watched whose next episode has aired since, and was not mentioned yet. Asking marks them as mentioned.</summary>
    public IReadOnlyList<(AnimeShow Show, int Episode)> TakeNews(DateTime nowUtc)
    {
        var due = All().Where(s => s.State == AnimeState.Watching && s.Info is { NextEpisode: not null, NextUtc: { } at } && at <= nowUtc && nowUtc - at < TimeSpan.FromDays(3) && s.Watched < s.Info.NextEpisode).ToList();
        if (due.Count == 0) return [];
        using var c = db.Open();
        return [.. due.Where(s => Database.Exec(c, "UPDATE anime SET told=$e WHERE id=$i AND (told IS NULL OR told < $e)", null, ("$i", s.Info.Id), ("$e", s.Info.NextEpisode)) > 0).Select(s => (s, s.Info.NextEpisode!.Value))];
    }

    // Positions in the user's own video files
    public Spot? GetSpot(string path)
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT seconds, length FROM anime_spots WHERE path=$p", null, ("$p", path));
        using var r = cmd.ExecuteReader();
        return r.Read() ? new Spot(r.GetDouble(0), r.GetDouble(1)) : null;
    }
    public void SetSpot(string path, double seconds, double length)
    {
        if (!double.IsFinite(seconds) || !double.IsFinite(length) || length <= 0) return;
        using var c = db.Open();
        Database.Exec(c, "INSERT INTO anime_spots(path, seconds, length, at_utc) VALUES($p,$s,$l,$n) ON CONFLICT(path) DO UPDATE SET seconds=$s, length=$l, at_utc=$n", null,
            ("$p", path), ("$s", Math.Clamp(seconds, 0, length)), ("$l", length), ("$n", Database.Iso(DateTime.UtcNow)));
    }
}
