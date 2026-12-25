using System.Buffers.Binary;
using System.Globalization;
using SleekHub.Core.Data;

namespace SleekHub.Core.Monitoring;

public sealed record SpaceDay(DateOnly Day, long Free, long Total) { public long Used => Total - Free; }

public enum SpaceTrend { TooFew, Unsteady, NotFilling, Filling }
/// <param name="PerWeek">Bytes added in a week. Only meant when <see cref="Trend"/> is Filling.</param>
/// <param name="Weeks">Until the drive is full, or null when that is years away.</param>
public sealed record SpaceForecast(SpaceTrend Trend, double PerWeek = 0, int? Weeks = null)
{
    public const int MinDays = 14, MinReadings = 10, Window = 90;

    /// <summary>
    /// A middle slope over all pairs of days, so one big download does not decide it. A date is only named when both halves grew
    /// and the days stay close to the line; anything else is reported as what it is.
    /// </summary>
    public static SpaceForecast From(IReadOnlyList<SpaceDay> days)
    {
        if (days.Count == 0) return new(SpaceTrend.TooFew);
        var last = days[^1];
        // A drive that was resized starts afresh.
        var d = days.Reverse().TakeWhile(x => x.Total == last.Total && last.Day.DayNumber - x.Day.DayNumber < Window).Reverse().ToList();
        var span = last.Day.DayNumber - d[0].Day.DayNumber;
        if (d.Count < MinReadings || span < MinDays) return new(SpaceTrend.TooFew);
        var slope = Slope(d);
        var change = slope * span;
        if (change < Math.Max(1L << 30, last.Total * 0.002)) return new(SpaceTrend.NotFilling);
        var middle = Median(d.Select(x => x.Used - slope * x.Day.DayNumber));
        var off = Median(d.Select(x => Math.Abs(x.Used - slope * x.Day.DayNumber - middle)));
        var cut = d.Count / 2;
        if (off > change * 0.2 || Slope(d[..cut]) <= 0 || Slope(d[cut..]) <= 0) return new(SpaceTrend.Unsteady);
        var weeks = last.Free / slope / 7;
        return new(SpaceTrend.Filling, slope * 7, weeks > 104 ? null : Math.Max(1, (int)Math.Round(weeks)));
    }
    private static double Slope(List<SpaceDay> d)
    {
        var l = new List<double>(d.Count * (d.Count - 1) / 2);
        for (var i = 0; i < d.Count; i++)
            for (var j = i + 1; j < d.Count; j++) l.Add((double)(d[j].Used - d[i].Used) / (d[j].Day.DayNumber - d[i].Day.DayNumber));
        return Median(l);
    }
    private static double Median(IEnumerable<double> v) { var l = v.Order().ToList(); return l.Count == 0 ? 0 : l.Count % 2 == 1 ? l[l.Count / 2] : (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2; }
}

/// <summary>Free space once a day, kept on this PC, so a drive's trend can be shown.</summary>
public sealed class DriveLog(Database db)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateOnly> _noted = new(StringComparer.OrdinalIgnoreCase);
    private const int KeepDays = 400;

    /// <summary>Costs nothing after the first call of a day.</summary>
    public void NoteToday(IEnumerable<string> roots)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var root in roots)
        {
            lock (_gate) if (_noted.TryGetValue(root, out var d) && d == today) continue;
            try { var i = new DriveInfo(root); if (i.IsReady) Note(today, root, i.TotalFreeSpace, i.TotalSize); }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
    }
    /// <summary>The first reading of a day stays.</summary>
    public void Note(DateOnly day, string root, long free, long total)
    {
        if (total <= 0 || free < 0 || free > total) return;
        using (var c = db.Open())
        {
            Database.Exec(c, "INSERT OR IGNORE INTO drive_log(day, root, free, total) VALUES($d,$r,$f,$t)", null, ("$d", Iso(day)), ("$r", root), ("$f", free), ("$t", total));
            Database.Exec(c, "DELETE FROM drive_log WHERE day < $d", null, ("$d", Iso(day.AddDays(-KeepDays))));
        }
        lock (_gate) _noted[root] = day;
    }
    /// <summary>Oldest first.</summary>
    public IReadOnlyList<SpaceDay> Days(string root, int days = SpaceForecast.Window)
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT day, free, total FROM drive_log WHERE root=$r AND day > $d ORDER BY day", null, ("$r", root), ("$d", Iso(DateOnly.FromDateTime(DateTime.Now).AddDays(-days))));
        using var r = cmd.ExecuteReader();
        var l = new List<SpaceDay>();
        while (r.Read()) if (DateOnly.TryParseExact(r.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) l.Add(new(d, r.GetInt64(1), r.GetInt64(2)));
        return l;
    }
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>What a drive says about itself. Null is "not given", never a guess.</summary>
public sealed record DriveSelf(int? Celsius = null, int? WearPercent = null, long? Hours = null)
{
    public DriveSelf Or(DriveSelf o) => new(Celsius ?? o.Celsius, WearPercent ?? o.WearPercent, Hours ?? o.Hours);

    /// <summary>The health page every NVMe drive keeps (NVMe specification, log page 2).</summary>
    public static DriveSelf? ParseNvme(ReadOnlySpan<byte> log)
    {
        if (log.Length < 512 || log.IndexOfAnyExcept((byte)0) < 0) return null;
        var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        var hours = BinaryPrimitives.ReadUInt64LittleEndian(log[128..]);
        return new(Temperature(kelvin - 273), log[5], hours is > 0 and < 1_000_000 ? (long)hours : null);
    }
    public static int? Temperature(int c) => c is > 0 and < 120 ? c : null;

    /// <summary>Windows' counters are plain numbers, so a drive that reports nothing shows up as all zeros.</summary>
    public static DriveSelf FromCounters(long? celsius, long? wear, long? hours, bool ssd)
    {
        if (celsius is null or 0 && wear is null or 0 && hours is null or 0) return new();
        return new(celsius is { } c and < 1000 ? Temperature((int)c) : null, ssd && wear is >= 0 and <= 255 ? (int)wear : null, hours is > 0 and < 1_000_000 ? hours : null);
    }
}
