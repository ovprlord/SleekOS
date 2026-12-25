namespace SleekHub.Core.Monitoring;

public static class Resample
{
    /// <summary>
    /// Places samples on an even time axis ending at <paramref name="end"/>. Readings close together are averaged, short distances are joined
    /// with a straight line, and anything longer than <paramref name="maxGap"/> seconds stays empty, because nothing was measured then.
    /// </summary>
    public static double?[] Even(IReadOnlyList<MetricsSnapshot> h, Func<MetricsSnapshot, double?> get, DateTime end, double seconds, int slots, double maxGap)
    {
        var sum = new double[slots];
        var n = new int[slots];
        var step = seconds / Math.Max(1, slots - 1);
        foreach (var s in h)
        {
            if (get(s) is not { } v) continue;
            var i = slots - 1 - (int)Math.Round((end - s.TimeUtc).TotalSeconds / step);
            if (i < 0 || i >= slots) continue;
            sum[i] += v; n[i]++;
        }
        var r = new double?[slots];
        var last = -1;
        for (var i = 0; i < slots; i++)
        {
            if (n[i] == 0) continue;
            var v = sum[i] / n[i];
            r[i] = v;
            if (last >= 0 && i - last > 1 && (i - last - 1) * step <= maxGap)
                for (var k = last + 1; k < i; k++) r[k] = r[last] + (v - r[last]) * (k - last) / (i - last);
            last = i;
        }
        return r;
    }
}
