using System.Text.Json;
using Microsoft.Data.Sqlite;
using SleekHub.Core.Data;

namespace SleekHub.Core.Series;

public enum SeriesState { Watching, Planned, Finished }

/// <summary>A show the user keeps. How far they are is what they marked: no service shares it.</summary>
/// <param name="Season">The season of the last episode seen.</param>
/// <param name="Watched">The number of the last episode seen in that season, 0 for none.</param>
public sealed record SeriesShow(SeriesInfo Info, SeriesState State, string? Service, string? Link, int Season, int Watched, DateTime TouchedUtc, DateTime? CheckedUtc)
{
    public bool Seen(SeriesEpisode e) => e.Season < Season || (e.Season == Season && e.Number <= Watched);
    public SeriesEpisode? Next => Info.Episodes.FirstOrDefault(e => !Seen(e));
    public int SeenCount => Info.Episodes.Count(Seen);
    /// <summary>Everything TVmaze lists was seen. A running show can still get more.</summary>
    public bool AllSeen => Info.Episodes.Count > 0 && Next is null;
    /// <summary>An episode without a date has not been shown yet, unless the show is over.</summary>
    public static bool IsOut(SeriesInfo i, SeriesEpisode e, DateTime nowUtc) => e.AtUtc is { } at ? at <= nowUtc : i.Ended;
    public bool NextIsOut(DateTime nowUtc) => Next is { } n && IsOut(Info, n, nowUtc);
    public SeriesEpisode? Coming(DateTime nowUtc) => Info.Episodes.FirstOrDefault(e => e.AtUtc > nowUtc && !Seen(e));

    /// <summary>The user's choice, else the service behind the show's official page, else the one it was made for. Null when none of them is known.</summary>
    public string? Where => Service ?? Streaming.Read(Info.OfficialSite)?.Service ?? Streaming.Of(Info.FirstOn);

    /// <summary>The best address known for the show on a service.</summary>
    public (string Url, Landing On) Open(string service)
    {
        foreach (var l in new[] { Streaming.Read(Link), Streaming.Read(Info.OfficialSite) })
            if (l?.Service == service) return (l.Url, new Uri(l.Url).AbsolutePath.Length > 1 ? Landing.Show : Landing.Home);
        return Streaming.Find(service, Info.Title);
    }
}

public sealed class SeriesStore(Database db)
{
    public IReadOnlyList<SeriesShow> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT * FROM series ORDER BY touched_utc DESC", null);
        return Read(cmd);
    }
    public SeriesShow? Get(int id)
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT * FROM series WHERE id=$i", null, ("$i", id));
        return Read(cmd).FirstOrDefault();
    }
    private static List<SeriesShow> Read(SqliteCommand cmd)
    {
        using var r = cmd.ExecuteReader();
        var l = new List<SeriesShow>();
        while (r.Read())
        {
            SeriesInfo? i;
            try { i = JsonSerializer.Deserialize<SeriesInfo>(r.GetString(r.GetOrdinal("info"))); } catch (JsonException) { continue; }
            if (i?.Episodes is null) continue;
            var service = r.StrOrNull("service");
            l.Add(new(i, Enum.TryParse<SeriesState>(r.StrOrNull("state"), out var s) ? s : SeriesState.Planned, service is not null && Streaming.Names.Contains(service) ? service : null, r.StrOrNull("link"),
                (int)r.GetInt64(r.GetOrdinal("season")), (int)r.GetInt64(r.GetOrdinal("watched")), Database.Date(r.GetString(r.GetOrdinal("touched_utc"))), r.DateOrNull("checked_utc")));
        }
        return l;
    }

    public void Add(SeriesInfo i, SeriesState state)
    {
        using var c = db.Open();
        var now = Database.Iso(DateTime.UtcNow);
        // A search result still lacks its episodes, so it counts as not checked.
        Database.Exec(c, "INSERT OR IGNORE INTO series(id, info, state, added_utc, touched_utc, checked_utc) VALUES($i,$j,$s,$n,$n,$c)", null, ("$i", i.Id), ("$j", JsonSerializer.Serialize(i)), ("$s", state.ToString()), ("$n", now), ("$c", i.Full ? now : null));
    }
    /// <summary>Puts a removed show back exactly as it was.</summary>
    public void Restore(SeriesShow s) { Add(s.Info, s.State); Save(s); }
    public void Remove(int id) { using var c = db.Open(); Database.Exec(c, "DELETE FROM series WHERE id=$i", null, ("$i", id)); }

    /// <summary>Saves what the user decides: list, service, link and progress.</summary>
    public void Save(SeriesShow s)
    {
        using var c = db.Open();
        Database.Exec(c, "UPDATE series SET state=$s, service=$v, link=$l, season=$e, watched=$w, touched_utc=$n WHERE id=$i", null,
            ("$i", s.Info.Id), ("$s", s.State.ToString()), ("$v", s.Service), ("$l", s.Link), ("$e", s.Season), ("$w", s.Watched), ("$n", Database.Iso(s.TouchedUtc)));
    }

    /// <summary>Marks everything up to and including an episode as seen; null means nothing was seen. The last episode finishes a show that has ended. One that goes on stays in the list and waits.</summary>
    public SeriesShow SetWatched(SeriesShow s, SeriesEpisode? upTo)
    {
        s = s with { Season = upTo?.Season ?? 1, Watched = upTo?.Number ?? 0, TouchedUtc = DateTime.UtcNow };
        s = s with { State = s.AllSeen && s.Info.Ended ? SeriesState.Finished : upTo is not null || s.State == SeriesState.Finished ? SeriesState.Watching : s.State };
        Save(s);
        return s;
    }

    public void SetInfo(SeriesInfo i, DateTime utc)
    {
        if (!i.Full) return;
        using var c = db.Open();
        Database.Exec(c, "UPDATE series SET info=$j, checked_utc=$n WHERE id=$i", null, ("$i", i.Id), ("$j", JsonSerializer.Serialize(i)), ("$n", Database.Iso(utc)));
        // New episodes of a show that was finished bring it back to where they can be seen.
        if (Get(i.Id) is { State: SeriesState.Finished, AllSeen: false, Watched: > 0 } s && s.Next is { AtUtc: { } at } && at > s.TouchedUtc) Save(s with { State = SeriesState.Watching });
    }

    /// <summary>Episodes of shows being watched that came out in the last three days, are not seen, and were not mentioned yet. Asking marks them as mentioned.</summary>
    public IReadOnlyList<(SeriesShow Show, SeriesEpisode Episode)> TakeNews(DateTime nowUtc)
    {
        var due = All().Where(s => s.State == SeriesState.Watching).Select(s => (s, e: s.Info.Episodes.LastOrDefault(e => e.AtUtc <= nowUtc && nowUtc - e.AtUtc < TimeSpan.FromDays(3) && !s.Seen(e)))).Where(x => x.e is not null).ToList();
        if (due.Count == 0) return [];
        using var c = db.Open();
        return [.. due.Where(x => Database.Exec(c, "UPDATE series SET told=$e WHERE id=$i AND told IS NOT $e", null, ("$i", x.s.Info.Id), ("$e", x.e!.Code)) > 0).Select(x => (x.s, x.e!))];
    }
}
