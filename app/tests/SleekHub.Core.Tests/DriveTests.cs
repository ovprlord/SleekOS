using System.Buffers.Binary;
using SleekHub.Core.Data;
using SleekHub.Core.Monitoring;

namespace SleekHub.Core.Tests;

public sealed class DriveTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sleekhub-").FullName;
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }

    private const long Gb = 1L << 30, Total = 1000 * Gb;
    private static readonly DateOnly Start = new(2026, 9, 1);
    private static List<SpaceDay> Days(int n, Func<int, double> usedGb, long total = Total) => [.. Enumerable.Range(0, n).Select(i => new SpaceDay(Start.AddDays(i), total - (long)(usedGb(i) * Gb), total))];

    [Fact]
    public void Steady_growth_names_the_week_it_is_full()
    {
        var f = SpaceForecast.From(Days(40, i => 600 + 2 * i)); // 322 GB left at 14 GB a week
        Assert.Equal(SpaceTrend.Filling, f.Trend);
        Assert.Equal(23, f.Weeks);
        Assert.InRange(f.PerWeek / Gb, 13.9, 14.1);
    }
    [Fact] public void One_big_download_is_not_a_trend() => Assert.Null(SpaceForecast.From(Days(40, i => i < 20 ? 500 : 600)).Weeks);
    [Fact] public void Ups_and_downs_name_no_date() => Assert.Null(SpaceForecast.From(Days(40, i => 500 + i * 0.3 + (i % 6 < 3 ? 0 : 60))).Weeks);
    [Fact] public void A_drive_that_empties_is_not_filling() => Assert.Equal(SpaceTrend.NotFilling, SpaceForecast.From(Days(40, i => 600 - i)).Trend);
    [Fact] public void A_drive_that_stays_the_same_is_not_filling() => Assert.Equal(SpaceTrend.NotFilling, SpaceForecast.From(Days(40, _ => 600)).Trend);
    [Fact] public void Years_away_gets_no_number() => Assert.Equal(new(SpaceTrend.Filling, SpaceForecast.From(Days(60, i => 100 + 0.2 * i)).PerWeek, null), SpaceForecast.From(Days(60, i => 100 + 0.2 * i)));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(13)]
    public void Too_few_days_say_so(int n) => Assert.Equal(SpaceTrend.TooFew, SpaceForecast.From(Days(n, i => 600 + i)).Trend);
    [Fact]
    public void Ten_notes_far_apart_are_enough_but_nine_are_not()
    {
        var d = Days(40, i => 600 + 2 * i);
        Assert.Equal(SpaceTrend.Filling, SpaceForecast.From([.. d.Where((_, i) => i % 4 == 0)]).Trend);
        Assert.Equal(SpaceTrend.TooFew, SpaceForecast.From([.. d.Where((_, i) => i % 4 == 0).Skip(1)]).Trend);
    }
    [Fact] public void A_resized_drive_starts_afresh() => Assert.Equal(SpaceTrend.TooFew, SpaceForecast.From([.. Days(30, i => 100 + i, Total / 2), .. Days(35, i => 100 + i).Skip(30)]).Trend);

    [Fact]
    public void The_log_keeps_one_note_a_day()
    {
        var log = new DriveLog(new Database(Path.Combine(_dir, "t.db")));
        var today = DateOnly.FromDateTime(DateTime.Now);
        log.Note(today.AddDays(-500), "C:\\", 5, 10);
        log.Note(today.AddDays(-1), "C:\\", 4, 10);
        log.Note(today, "C:\\", 3, 10);
        log.Note(today, "C:\\", 1, 10);
        log.Note(today, "D:\\", 9, 10);
        log.Note(today, "E:\\", 11, 10); // more free than there is
        Assert.Equal([(today.AddDays(-1), 4L), (today, 3L)], log.Days("C:\\", 1000).Select(d => (d.Day, d.Free)));
        Assert.Single(log.Days("D:\\"));
        Assert.Empty(log.Days("E:\\"));
    }
    [Fact]
    public void Todays_note_comes_from_the_real_drive()
    {
        var log = new DriveLog(new Database(Path.Combine(_dir, "t.db")));
        var root = Path.GetPathRoot(_dir)!;
        log.NoteToday([root, Path.Combine(_dir, "no such drive")]);
        log.NoteToday([root]);
        Assert.Equal(new DriveInfo(root).TotalSize, Assert.Single(log.Days(root)).Total);
    }

    private static byte[] Nvme(int kelvin, byte used, ulong hours)
    {
        var b = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1), (ushort)kelvin);
        b[5] = used;
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(128), hours);
        return b;
    }
    [Fact] public void An_nvme_health_page_is_read() => Assert.Equal(new DriveSelf(41, 7, 12345), DriveSelf.ParseNvme(Nvme(314, 7, 12345)));
    [Fact] public void A_new_drive_may_have_used_nothing() => Assert.Equal(new DriveSelf(30, 0, null), DriveSelf.ParseNvme(Nvme(303, 0, 0)));
    [Fact] public void An_empty_page_is_no_answer() => Assert.Null(DriveSelf.ParseNvme(new byte[512]));
    [Fact] public void A_short_page_is_no_answer() => Assert.Null(DriveSelf.ParseNvme(new byte[100]));

    [Fact] public void Counters_that_are_all_zero_are_missing() => Assert.Equal(new DriveSelf(), DriveSelf.FromCounters(0, 0, 0, true));
    [Fact] public void An_ssd_without_wear_is_new() => Assert.Equal(new DriveSelf(35, 0, 100), DriveSelf.FromCounters(35, 0, 100, true));
    [Fact] public void A_hard_disk_has_no_wear() => Assert.Equal(new DriveSelf(35, null, 100), DriveSelf.FromCounters(35, 0, 100, false));
    [Fact] public void Impossible_temperatures_are_missing() => Assert.Null(DriveSelf.FromCounters(255, 1, 100, true).Celsius);
}
