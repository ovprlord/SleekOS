using System.Globalization;
using SleekHub.Core.Data;

namespace SleekHub.Core.Games;

public sealed record PlayLimit(long GameId, TimeSpan Limit, TimeSpan Played)
{
    public bool Reached => Played >= Limit;
    public double Percent => Math.Min(100, 100 * Played.TotalSeconds / Math.Max(1, Limit.TotalSeconds));
}

/// <summary>How long the user wants to play in a week. A wish and a reminder, never a lock: nothing here closes or blocks a game.</summary>
public sealed class PlayLimits(Database db)
{
    /// <summary>Stands for all games together.</summary>
    public const long Everything = 0;
    public const int Most = 7 * 24 * 60;

    /// <summary>The day the current week began, in the way the user's country counts weeks.</summary>
    public static DateOnly WeekStart(DateTime nowUtc, TimeZoneInfo zone, DayOfWeek? first = null)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
        return today.AddDays(-((7 + (int)today.DayOfWeek - (int)(first ?? CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek)) % 7));
    }
    /// <summary>What was played since the week began. A session that ran into the week counts from there.</summary>
    public static PlayStats Week(GameStore games, DateTime nowUtc, TimeZoneInfo zone, DayOfWeek? first = null)
    {
        var days = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone)).DayNumber - WeekStart(nowUtc, zone, first).DayNumber + 1;
        return PlayStats.For(games.SessionsSince(nowUtc.AddDays(-days)), days, nowUtc, zone);
    }

    /// <summary>All limits with this week's time, the one for everything first. A game that left the library is not listed.</summary>
    public IReadOnlyList<PlayLimit> All(PlayStats week)
    {
        var played = week.Games.ToDictionary(g => g.GameId, g => g.Played);
        return [.. Rows().Select(r => new PlayLimit(r.Id, TimeSpan.FromMinutes(r.Minutes), r.Id == Everything ? week.Total : played.GetValueOrDefault(r.Id)))];
    }
    private List<(long Id, int Minutes, string? Told)> Rows()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT game_id, minutes, told_week FROM play_limits WHERE game_id=0 OR game_id IN (SELECT id FROM games) ORDER BY game_id", null);
        using var r = cmd.ExecuteReader();
        var l = new List<(long, int, string?)>();
        while (r.Read()) l.Add((r.GetInt64(0), (int)r.GetInt64(1), r.StrOrNull("told_week")));
        return l;
    }

    /// <summary>Sets a limit, or takes it away with 0. One that is already reached when it is set needs no reminder: the user is looking at it.</summary>
    public void Set(long game, int minutes, PlayStats week, DateOnly weekStart)
    {
        using var c = db.Open();
        if (minutes <= 0) { Database.Exec(c, "DELETE FROM play_limits WHERE game_id=$g", null, ("$g", game)); return; }
        minutes = Math.Min(minutes, Most);
        var played = game == Everything ? week.Total : week.Games.FirstOrDefault(g => g.GameId == game)?.Played ?? TimeSpan.Zero;
        Database.Exec(c, "INSERT OR REPLACE INTO play_limits(game_id, minutes, told_week) VALUES($g,$m,$t)", null, ("$g", game), ("$m", minutes), ("$t", played.TotalMinutes >= minutes ? Key(weekStart) : null));
    }

    /// <summary>Limits reached this week that were not mentioned yet. Asking marks them as mentioned.</summary>
    public IReadOnlyList<PlayLimit> TakeNews(GameStore games, DateTime nowUtc, TimeZoneInfo zone, DayOfWeek? first = null)
    {
        var week = Key(WeekStart(nowUtc, zone, first));
        var open = Rows().Where(r => r.Told != week).Select(r => r.Id).ToHashSet();
        if (open.Count == 0) return [];
        var news = All(Week(games, nowUtc, zone, first)).Where(l => l.Reached && open.Contains(l.GameId)).ToList();
        if (news.Count == 0) return news;
        using var c = db.Open();
        foreach (var l in news) Database.Exec(c, "UPDATE play_limits SET told_week=$w WHERE game_id=$g", null, ("$w", week), ("$g", l.GameId));
        return news;
    }
    private static string Key(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The next step up or down: half hours for short limits, whole hours after ten.</summary>
    public static int Step(int minutes, bool up)
    {
        var by = minutes > 600 || (up && minutes == 600) ? 60 : 30;
        var n = up ? minutes / by * by + by : (minutes + by - 1) / by * by - by;
        return Math.Clamp(n, 30, Most);
    }
    public static string Say(TimeSpan t)
    {
        var m = (int)t.TotalMinutes;
        return m < 60 ? $"{m} min" : m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60} min";
    }
}
