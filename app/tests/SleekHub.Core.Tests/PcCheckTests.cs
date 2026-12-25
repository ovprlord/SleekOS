using SleekHub.Core.Data;
using SleekHub.Core.Input;
using SleekHub.Core.Monitoring;

namespace SleekHub.Core.Tests;

public sealed class PcCheckTests
{
    private static readonly DateTime T = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    private static PcItem P(string key, string name, string? v) => new(PcKind.Program, key, name, v);
    private static Dictionary<PcKind, IReadOnlyList<PcItem>> L(params PcItem[] items) => new() { [PcKind.Program] = items };

    [Fact]
    public void The_first_list_has_no_changes_and_later_ones_do()
    {
        using var box = new Sandbox();
        var p = new PcChanges(new Database(Path.Combine(box.Root, "t.db")));
        Assert.Null(p.LastCheck);
        Assert.Empty(p.Compare(L(P("a", "Alpha", "1.0"), P("b", "Beta", null)), T));
        Assert.Equal(T, p.Since);

        var c = p.Compare(L(P("a", "Alpha", "1.1"), P("c", "Gamma", "3")), T.AddDays(1));
        Assert.Equal(["Changed from version 1.0 to 1.1", "Installed, version 3", "Removed"], c.Select(x => x.Text));
        Assert.Equal((T, T.AddDays(1)), (p.Since, p.LastCheck));
        Assert.Equal(3, p.Log().Count);
        Assert.Empty(p.Compare(L(P("A", "Alpha", "1.1"), P("c", "Gamma", "3")), T.AddDays(2)));

        p.Forget();
        Assert.Null(p.LastCheck);
        Assert.Empty(p.Log());
    }

    [Fact]
    public void A_list_that_could_not_be_read_removes_nothing_and_a_new_kind_adds_nothing()
    {
        using var box = new Sandbox();
        var p = new PcChanges(new Database(Path.Combine(box.Root, "t.db")));
        p.Compare(L(P("a", "Alpha", "1")), T);
        Assert.Empty(p.Compare(new Dictionary<PcKind, IReadOnlyList<PcItem>> { [PcKind.Startup] = [new(PcKind.Startup, "x", "X", "on")] }, T.AddDays(1)));
        Assert.Empty(p.Compare(L(P("a", "Alpha", "1")), T.AddDays(2)));
        Assert.Equal("Turned off: does not start with Windows any more", p.Compare(new Dictionary<PcKind, IReadOnlyList<PcItem>> { [PcKind.Startup] = [new(PcKind.Startup, "x", "X", "off")] }, T.AddDays(3)).Single().Text);
        Assert.Equal("No longer starts with Windows", p.Compare(new Dictionary<PcKind, IReadOnlyList<PcItem>> { [PcKind.Startup] = [] }, T.AddDays(4)).Single().Text);
    }

    [Fact]
    public void An_installer_that_registers_each_version_anew_counts_as_one_update()
    {
        var c = PcChanges.Diff(PcKind.Program, [P("{1}", "7-Zip 24.08 (x64)", "24.08"), P("{9}", "Python 3.11.2", "3.11.2")], [P("{2}", "7-Zip 25.01 (x64)", "25.01"), P("{9}", "Python 3.11.2", "3.11.2"), P("{3}", "7-Zip Extra", "1")], T);
        Assert.Equal(["7-Zip 25.01 (x64): Changed from version 24.08 to 25.01", "7-Zip Extra: Installed, version 1"], c.Select(x => $"{x.Name}: {x.Text}"));
    }

    [Theory]
    [InlineData("20260131", true)]
    [InlineData("1/31/2026", false)]
    [InlineData("20991231", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_official_way_to_write_a_day_is_believed(string? s, bool ok) => Assert.Equal(ok, PcChanges.InstallDate(s) is not null);

    [Fact]
    public void Report_rate_needs_steady_movement()
    {
        var m = new RateMeter();
        for (var i = 0; i < 15; i++) m.Add(i * 0.001);
        Assert.Null(m.Now);
        for (var i = 15; i < 700; i++) m.Add(i * 0.001);
        Assert.InRange(m.Now!.Value, 995, 1005);
        m.Pause(0.7);
        Assert.NotNull(m.Now);
        m.Pause(1);
        Assert.Null(m.Now);
        Assert.InRange(m.Best!.Value, 995, 1005);
        // Everything at once, after the PC was busy, is not a fast mouse.
        for (var i = 0; i < 300; i++) m.Add(5 + i * 0.00001);
        Assert.Null(m.Now);
    }

    [Fact]
    public void A_worn_switch_is_told_from_a_quick_finger()
    {
        var c = new ClickWatch();
        c.Down(0, 1000); c.Up(0, 1080);
        c.Down(0, 1170); c.Up(0, 1240); // a real double click
        c.Down(1, 1245); c.Up(1, 1300); // the other button may follow at once
        Assert.Equal((3, 0), (c.Clicks, c.Suspicious));
        c.Down(0, 1252);
        Assert.Equal((4, 1, 12.0), (c.Clicks, c.Suspicious, c.ShortestMs!.Value));
    }

    [Fact]
    public void Drift_is_measured_only_at_rest()
    {
        static (short, short)[] At(short x, short y) => [.. Enumerable.Range(0, 60).Select(i => ((short)(x + i % 3 * 50), y))];
        Assert.InRange(StickRest.Drift(At(1600, 0))!.Value, 4.9, 5.2);
        Assert.InRange(StickRest.Drift(At(0, short.MinValue))!.Value, 99, 100);
        Assert.Null(StickRest.Drift([(0, 0), (20000, 0)]));
        Assert.Null(StickRest.Drift([]));
        Assert.Contains("normal", StickRest.Say(5));
        Assert.Contains("by themselves", StickRest.Say(30));
    }

    [Theory]
    [InlineData(60, 144, true)]
    [InlineData(143, 144, false)]
    [InlineData(59, 60, false)]
    [InlineData(60, 75, true)]
    [InlineData(null, 144, false)]
    [InlineData(60, null, false)]
    public void A_slow_screen_is_named(int? hz, int? best, bool slow)
    {
        var s = new ScreenInfo("S", true, 1920, 1080, hz, best, 1920, 1080, 100, HdrState.Off);
        Assert.Equal(slow, s.Slow);
        Assert.False(s.Small);
        Assert.Equal(slow, s.Verdict.Contains("could do"));
        Assert.True((s with { Width = 1280, Height = 720 }).Small);
    }
}
