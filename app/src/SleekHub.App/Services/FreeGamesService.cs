using System.Globalization;
using SleekHub.Core.Games;

namespace SleekHub.App.Services;

/// <summary>Asks the shops at most once every half hour, however often the page is opened.</summary>
public sealed class FreeGamesService(AppServices s)
{
    private readonly SemaphoreSlim _one = new(1, 1);
    private (DateTime At, IReadOnlyList<FreeGame> Games, IReadOnlyList<string> Problems) _last;

    public async Task<(IReadOnlyList<FreeGame> Games, IReadOnlyList<string> Problems)> GetAsync(bool again, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            if (again || DateTime.UtcNow - _last.At > TimeSpan.FromMinutes(30))
            {
                var (games, problems) = await FreeGames.AllAsync(s.Http, RegionInfo.CurrentRegion.TwoLetterISORegionName, ct);
                foreach (var p in problems) s.Log.Error("Free games: " + p);
                _last = (problems.Count == 0 ? DateTime.UtcNow : default, games, problems);
            }
            return (_last.Games, _last.Problems);
        }
        finally { _one.Release(); }
    }

    /// <summary>One line for a notification, or null when there is nothing new to say. Each offer is mentioned once, and once more before it ends.</summary>
    public async Task<(string Title, string Text)?> NewsAsync(CancellationToken ct)
    {
        var (games, _) = await GetAsync(true, ct);
        var c = s.Settings.Current;
        var (fresh, ending) = FreeGames.ToMention(games, c.FreeGamesTold, c.FreeGamesDone, DateTime.UtcNow);
        if (fresh.Count + ending.Count == 0) return null;
        s.Settings.Update(x => { foreach (var g in fresh) x.FreeGamesTold.Add(g.Id); foreach (var g in ending) x.FreeGamesTold.Add(g.Id + ":end"); });
        static string Names(IReadOnlyList<FreeGame> l) => string.Join(", ", l.Take(3).Select(g => $"{g.Title} ({g.Store})")) + (l.Count > 3 ? $" and {l.Count - 3} more" : "");
        return ending.Count > 0 ? ("Last day to get it free", Names(ending)) : (fresh.Count == 1 ? $"{fresh[0].Title} is free to keep" : $"{fresh.Count} games are free to keep", fresh.Count == 1 ? $"On {fresh[0].Store}. Open Free games in SleekHub to get it." : Names(fresh));
    }
}
