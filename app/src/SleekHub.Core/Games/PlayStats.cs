namespace SleekHub.Core.Games;

public sealed record PlaySession(long GameId, DateTime StartUtc, TimeSpan Length);
public sealed record DayTotal(DateOnly Day, TimeSpan Played);
public sealed record GameTotal(long GameId, TimeSpan Played, int Sessions);

/// <summary>Sums up recorded sessions for a stretch of days ending today, in local time.</summary>
public sealed record PlayStats(IReadOnlyList<DayTotal> Days, IReadOnlyList<GameTotal> Games, TimeSpan Total, TimeSpan Longest, int DaysPlayed)
{
    public static PlayStats For(IEnumerable<PlaySession> sessions, int days, DateTime nowUtc, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
        var first = today.AddDays(1 - days);
        var perDay = new TimeSpan[days];
        var perGame = new Dictionary<long, (TimeSpan Time, int Count)>();
        var longest = TimeSpan.Zero;
        foreach (var s in sessions)
        {
            if (s.Length <= TimeSpan.Zero) continue;
            var at = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.StartUtc, DateTimeKind.Utc), zone);
            var left = s.Length;
            var counted = TimeSpan.Zero;
            // A session past midnight belongs to both days.
            while (left > TimeSpan.Zero)
            {
                var part = at.Date.AddDays(1) - at;
                if (part > left) part = left;
                var i = DateOnly.FromDateTime(at).DayNumber - first.DayNumber;
                if (i >= 0 && i < days) { perDay[i] += part; counted += part; }
                at += part;
                left -= part;
            }
            if (counted == TimeSpan.Zero) continue;
            var g = perGame.GetValueOrDefault(s.GameId);
            perGame[s.GameId] = (g.Time + counted, g.Count + 1);
            if (s.Length > longest) longest = s.Length;
        }
        return new PlayStats([.. perDay.Select((t, i) => new DayTotal(first.AddDays(i), t))],
            [.. perGame.Select(g => new GameTotal(g.Key, g.Value.Time, g.Value.Count)).OrderByDescending(g => g.Played)],
            new TimeSpan(perDay.Sum(t => t.Ticks)), longest, perDay.Count(t => t > TimeSpan.Zero));
    }
}
