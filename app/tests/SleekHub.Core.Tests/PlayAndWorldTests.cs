using System.IO.Compression;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Monitoring;

namespace SleekHub.Core.Tests;

public sealed class PlayAndWorldTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private sealed class NoLog : IAppLog { public void Info(string m) { } public void Error(string m, Exception? e = null) { } }

    [Fact]
    public void Playtime_counts_only_time_the_PC_was_awake()
    {
        // Seen ten minutes after it started, played for an hour, then a night of sleep during which the awake time stands still.
        var c = new PlayClock(TimeSpan.FromMinutes(10), TimeSpan.FromHours(5));
        Assert.Equal(TimeSpan.FromMinutes(10), c.At(TimeSpan.FromHours(5)));
        Assert.Equal(TimeSpan.FromMinutes(70), c.At(TimeSpan.FromHours(6)));
        Assert.Equal(TimeSpan.FromMinutes(10), c.At(TimeSpan.FromHours(4)));
    }

    [Fact]
    public void Playtime_splits_at_midnight_and_ignores_older_days()
    {
        var s = PlayStats.For(
        [
            new(1, Now.Date.AddDays(-1).AddHours(23), TimeSpan.FromHours(3)), // 1 h yesterday, 2 h today
            new(2, Now.Date.AddHours(4), TimeSpan.FromMinutes(30)),
            new(2, Now.Date.AddDays(-40), TimeSpan.FromHours(9)),
            new(2, Now.Date.AddHours(5), TimeSpan.Zero),
        ], 7, Now, TimeZoneInfo.Utc);
        Assert.Equal(7, s.Days.Count);
        Assert.Equal(new DateOnly(2026, 12, 25), s.Days[^1].Day);
        Assert.Equal(TimeSpan.FromHours(2.5), s.Days[^1].Played);
        Assert.Equal(TimeSpan.FromHours(1), s.Days[^2].Played);
        Assert.Equal(TimeSpan.FromHours(3.5), s.Total);
        Assert.Equal((2, TimeSpan.FromHours(3)), (s.DaysPlayed, s.Longest));
        Assert.Equal([1L, 2L], s.Games.Select(g => g.GameId));
        Assert.Equal(1, s.Games[1].Sessions);
    }

    [Fact]
    public void Sessions_are_read_back()
    {
        using var s = new Sandbox();
        var g = new GameStore(new Database(Path.Combine(s.Root, "g.db")));
        var id = g.AddManual("A", new LaunchSpec(LaunchKind.Executable, "/x/a.exe"), null, []);
        g.UpdateSession(g.BeginSession(id, Now.AddDays(-30)), TimeSpan.FromHours(1));
        g.UpdateSession(g.BeginSession(id, Now.AddDays(-1)), TimeSpan.FromHours(2));
        g.UpdateSession(g.BeginSession(id, Now.AddDays(-7).AddMinutes(-30)), TimeSpan.FromHours(1)); // runs into the range
        Assert.Equal([1.0, 2.0], g.SessionsSince(Now.AddDays(-7)).Select(x => x.Length.TotalHours));
    }

    [Fact]
    public void World_backup_restores_next_to_the_original()
    {
        using var s = new Sandbox();
        var game = Path.Combine(s.Root, "mc");
        var world = Path.Combine(game, "saves", "My World");
        Directory.CreateDirectory(Path.Combine(world, "region"));
        File.WriteAllText(Path.Combine(world, "level.dat"), "v1");
        File.WriteAllText(Path.Combine(world, "region", "r.0.0.mca"), new string('x', 5000));
        File.WriteAllText(Path.Combine(world, "session.lock"), "");
        var b = new WorldBackups(Path.Combine(s.Root, "backups"), new NoLog());

        var made = b.Create(game, "My World", false);
        File.WriteAllText(Path.Combine(world, "level.dat"), "v2");
        Assert.Equal(made.Path, Assert.Single(b.List(game, "My World")).Path);
        var a = b.Restore(made, game);
        var again = b.Restore(made, game);
        Assert.NotEqual(a, again);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(game, "saves", a, "level.dat")));
        Assert.Equal(5000, new FileInfo(Path.Combine(game, "saves", a, "region", "r.0.0.mca")).Length);
        Assert.False(File.Exists(Path.Combine(game, "saves", a, "session.lock")));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(world, "level.dat")));
        Assert.Empty(b.List(Path.Combine(s.Root, "other"), "My World"));

        for (var i = 0; i < WorldBackups.KeepAutomatic + 2; i++) b.Create(game, "My World", true);
        var all = b.List(game, "My World");
        Assert.Equal(WorldBackups.KeepAutomatic, all.Count(x => x.Automatic));
        Assert.Contains(all, x => x.Path == made.Path); // the user's own backup is never thinned out
        Assert.Contains("My World", WorldBackups.ChangedSince(game, DateTime.UtcNow.AddMinutes(-1)));
        Assert.Empty(WorldBackups.ChangedSince(game, DateTime.UtcNow.AddMinutes(1)));
    }

    [Fact]
    public void World_backup_refuses_bad_input_and_leaves_nothing_behind()
    {
        using var s = new Sandbox();
        var game = Path.Combine(s.Root, "mc");
        Directory.CreateDirectory(Path.Combine(game, "saves", "Empty"));
        var b = new WorldBackups(Path.Combine(s.Root, "backups"), new NoLog());
        Assert.Throws<ArgumentException>(() => b.Create(game, "../x", false));
        Assert.Throws<IOException>(() => b.Create(game, "Empty", false));
        var evil = Path.Combine(s.Root, "evil.zip");
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create)) { using (z.CreateEntry("level.dat").Open()) { } using (z.CreateEntry("../../out.txt").Open()) { } }
        Assert.Throws<InvalidDataException>(() => b.Restore(new WorldBackup(evil, "Empty", Now, 1, false), game));
        Assert.False(File.Exists(Path.Combine(game, "out.txt")));
        Assert.Single(Directory.GetDirectories(Path.Combine(game, "saves")));
    }

    [Fact]
    public void Chart_axis_keeps_pauses_as_gaps_and_joins_slow_readings()
    {
        MetricsSnapshot At(int ago, double v) => new() { TimeUtc = Now.AddSeconds(-ago), CpuPercent = v };
        var r = Resample.Even([At(60, 10), At(20, 40), At(15, 50), At(0, 20)], m => m.CpuPercent, Now, 60, 61, 10);
        Assert.Equal((10d, 40d, 50d, 20d), (r[0], r[40], r[45], r[60]));
        Assert.Equal(44, r[42]!.Value, 6);
        Assert.All(r[1..40], v => Assert.Null(v)); // paused
        Assert.All(r[46..60], v => Assert.Null(v));
    }
}
