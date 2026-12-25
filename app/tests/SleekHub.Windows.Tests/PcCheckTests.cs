using SleekHub.App.Services;
using SleekHub.Core.Monitoring;
using SleekHub.Platform;
using Xunit.Abstractions;

namespace SleekHub.Windows.Tests;

public sealed class PcCheckTests(ITestOutputHelper o) : IAsyncLifetime
{
    private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
    private AppServices _s = null!;
    public Task InitializeAsync() { _s = new AppServices(_dir); return Task.CompletedTask; }
    public async Task DisposeAsync() { await _s.DisposeAsync(); try { System.IO.Directory.Delete(_dir, true); } catch (System.IO.IOException) { } }

    [Fact]
    public void Everything_installed_is_read_and_the_same_twice()
    {
        var a = _s.Inventory.Read();
        foreach (var (k, l) in a) o.WriteLine($"{k}: {l.Count}, dated {l.Count(i => i.DateUtc is not null)}, e.g. {l.FirstOrDefault()}");
        Assert.Contains(a[PcKind.Program], p => p.DateUtc is not null);
        Assert.Matches(@"\d{5}\.\d+", a[PcKind.Windows].Single().Value!);
        Assert.Contains(PcKind.Startup, a.Keys);
        _s.PcChanges.Compare(a, DateTime.UtcNow);
        var c = _s.PcChanges.Compare(_s.Inventory.Read(), DateTime.UtcNow);
        foreach (var x in c) o.WriteLine($"{x.Kind} {x.Name}: {x.Text}");
        Assert.Empty(c);
        var u = _s.Inventory.UpdateHistory();
        Assert.NotNull(u);
        o.WriteLine($"update history: {u.Count}, {u.FirstOrDefault()}");
        Assert.All(u, i => Assert.NotNull(i.DateUtc));
    }

    [Fact]
    public void Every_screen_has_a_size_and_a_scale()
    {
        var l = Screens.Read();
        foreach (var s in l) o.WriteLine($"{s} {s.Verdict}");
        Assert.NotEmpty(l);
        Assert.Single(l, s => s.Main);
        Assert.All(l, s => { Assert.True(s.Width > 0 && s.Height > 0); Assert.InRange(s.Scale!.Value, 100, 500); });
    }
}
