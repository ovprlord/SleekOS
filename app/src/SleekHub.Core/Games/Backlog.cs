using System.Globalization;
using SleekHub.Core.Data;

namespace SleekHub.Core.Games;

public enum PlayStatus { None, WantToPlay, Playing, Finished, Dropped }
public sealed record StatusEntry(long GameId, PlayStatus Status, DateTime SinceUtc);

/// <summary>What the user plans to play, is playing and has finished.</summary>
public sealed class Backlog(Database db)
{
    public static string Name(PlayStatus s) => s switch { PlayStatus.WantToPlay => "Want to play", PlayStatus.Playing => "Playing", PlayStatus.Finished => "Finished", PlayStatus.Dropped => "Stopped", _ => "No status" };

    public IReadOnlyDictionary<long, StatusEntry> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT game_id, status, since_utc FROM game_status", null);
        using var r = cmd.ExecuteReader();
        var d = new Dictionary<long, StatusEntry>();
        while (r.Read()) if (Enum.TryParse<PlayStatus>(r.GetString(1), out var s)) d[r.GetInt64(0)] = new(r.GetInt64(0), s, Database.Date(r.GetString(2)));
        return d;
    }
    public PlayStatus Get(long id) => All().GetValueOrDefault(id)?.Status ?? PlayStatus.None;
    public void Set(long id, PlayStatus s, DateTime utc)
    {
        using var c = db.Open();
        if (s == PlayStatus.None) Database.Exec(c, "DELETE FROM game_status WHERE game_id=$i", null, ("$i", id));
        else Database.Exec(c, "INSERT INTO game_status(game_id, status, since_utc) VALUES($i,$s,$n) ON CONFLICT(game_id) DO UPDATE SET since_utc=CASE WHEN status=$s THEN since_utc ELSE $n END, status=$s", null, ("$i", id), ("$s", s.ToString()), ("$n", Database.Iso(utc)));
    }

    /// <summary>One line about a month: how much was played, how many games, and what was finished.</summary>
    public static string Month(IEnumerable<PlaySession> sessions, IEnumerable<StatusEntry> status, DateTime month, TimeZoneInfo zone)
    {
        bool In(DateTime utc) { var l = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone); return l.Year == month.Year && l.Month == month.Month; }
        var s = sessions.Where(x => x.Length > TimeSpan.Zero && In(x.StartUtc)).ToList();
        var done = status.Count(x => x.Status == PlayStatus.Finished && In(x.SinceUtc));
        var name = month.ToString("MMMM", CultureInfo.CurrentCulture);
        if (s.Count == 0 && done == 0) return $"Nothing played in {name} yet.";
        return $"In {name}: {Format.Playtime(new TimeSpan(s.Sum(x => x.Length.Ticks)))} in {Format.Count(s.Select(x => x.GameId).Distinct().Count(), "game")}" + (done > 0 ? $", {done} finished." : ".");
    }
}

public sealed record YearMonth(int Month, TimeSpan Played);
public sealed record YearReview(int Year, TimeSpan Total, int Sessions, int DaysPlayed, int LongestStreak, IReadOnlyList<GameTotal> Games, PlaySession? Longest, IReadOnlyList<YearMonth> Months, DayOfWeek? FavouriteDay, DateOnly? Since)
{
    public YearMonth? Best => Months.Where(m => m.Played > TimeSpan.Zero).MaxBy(m => m.Played);

    public static YearReview For(IEnumerable<PlaySession> all, int year, TimeZoneInfo zone)
    {
        var l = all.Where(s => s.Length > TimeSpan.Zero).Select(s => (S: s, At: TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.StartUtc, DateTimeKind.Utc), zone))).Where(x => x.At.Year == year).ToList();
        var days = l.Select(x => DateOnly.FromDateTime(x.At)).Distinct().Order().ToList();
        int streak = 0, best = 0;
        for (var i = 0; i < days.Count; i++) { streak = i > 0 && days[i].DayNumber == days[i - 1].DayNumber + 1 ? streak + 1 : 1; best = Math.Max(best, streak); }
        static TimeSpan Sum(IEnumerable<(PlaySession S, DateTime At)> x) => new(x.Sum(s => s.S.Length.Ticks));
        return new YearReview(year, Sum(l), l.Count, days.Count, best,
            [.. l.GroupBy(x => x.S.GameId).Select(g => new GameTotal(g.Key, Sum(g), g.Count())).OrderByDescending(g => g.Played)],
            l.Count == 0 ? null : l.MaxBy(x => x.S.Length).S,
            [.. Enumerable.Range(1, 12).Select(m => new YearMonth(m, Sum(l.Where(x => x.At.Month == m))))],
            l.Count == 0 ? null : l.GroupBy(x => x.At.DayOfWeek).MaxBy(g => Sum(g))!.Key, days.Count == 0 ? null : days[0]);
    }
}

/// <summary>Before-and-after numbers, newest first.</summary>
public sealed class Measurements(Database db)
{
    public IReadOnlyList<Monitoring.SpeedMeasure> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT id, at_utc, note, memory, cpu, processes, startup, free FROM measurements ORDER BY at_utc DESC", null);
        using var r = cmd.ExecuteReader();
        var l = new List<Monitoring.SpeedMeasure>();
        while (r.Read()) l.Add(new(r.GetInt64(0), Database.Date(r.GetString(1)), r.GetString(2), r.GetDouble(3), r.GetDouble(4), r.GetInt32(5), r.GetInt32(6), r.GetInt64(7)));
        return l;
    }
    public void Add(Monitoring.SpeedMeasure m)
    {
        using var c = db.Open();
        Database.Exec(c, "INSERT INTO measurements(at_utc, note, memory, cpu, processes, startup, free) VALUES($a,$n,$m,$c,$p,$s,$f)", null, ("$a", Database.Iso(m.AtUtc)), ("$n", m.Note), ("$m", m.MemoryBytes), ("$c", m.CpuPercent), ("$p", m.Processes), ("$s", m.StartupApps), ("$f", m.FreeBytes));
    }
    public void Remove(long id) { using var c = db.Open(); Database.Exec(c, "DELETE FROM measurements WHERE id=$i", null, ("$i", id)); }
}
