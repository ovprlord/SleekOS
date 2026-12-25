namespace SleekHub.Core.Games;

/// <summary>Which games asked for a power plan. With several open, the one started last decides, and the original comes back only after the last of them.</summary>
public sealed class PlanQueue
{
    private readonly List<(long Game, Guid Plan, DateTime At)> _l = [];

    public void Add(long game, Guid plan, DateTime at) { _l.RemoveAll(x => x.Game == game); _l.Add((game, plan, at)); }

    /// <returns>Restore: nobody needs a plan any more. Next: the plan that now applies, or null when it stays as it is.</returns>
    public (bool Restore, Guid? Next) End(long game)
    {
        var i = _l.FindIndex(x => x.Game == game);
        if (i < 0) return (false, null);
        var decided = i == _l.Count - 1;
        _l.RemoveAt(i);
        return _l.Count == 0 ? (true, null) : (false, decided ? _l[^1].Plan : null);
    }

    public IReadOnlyList<long> Before(DateTime at) => [.. _l.Where(x => x.At < at).Select(x => x.Game)];
}
