namespace SleekHub.Core.Monitoring;

/// <summary>Speaks up only when a part stays hot for a minute, and then not again for half an hour.</summary>
public sealed class HeatWatch
{
    private DateTime? _since, _told;
    private DateTime _last;

    public bool Add(double? temp, double limit, DateTime now)
    {
        // A gap means nothing was read, so what came before says nothing about now.
        if (now - _last > TimeSpan.FromSeconds(45)) _since = null;
        _last = now;
        if (temp is not { } t || t < limit) { _since = null; return false; }
        _since ??= now;
        if (now - _since < TimeSpan.FromMinutes(1) || now - _told < TimeSpan.FromMinutes(30)) return false;
        _told = now;
        return true;
    }
}

/// <summary>Tells once when a drive runs low, and again only after it has recovered.</summary>
public sealed class SpaceWatch
{
    private readonly HashSet<string> _low = new(StringComparer.OrdinalIgnoreCase);
    private const long Gb = 1L << 30;

    /// <summary>Under 10 GB, or under 5% on drives where that is less. Small drives would otherwise always count as low.</summary>
    public static bool IsLow(long free, long total) => total > 0 && free < Math.Min(10 * Gb, total / 20 * (total < 100 * Gb ? 2 : 1));

    public bool Add(string drive, long free, long total)
    {
        if (IsLow(free, total)) return _low.Add(drive);
        if (!IsLow((long)(free * 0.8), total)) _low.Remove(drive); // hovering at the edge is not a recovery
        return false;
    }
}
