using System.IO;
using SleekHub.App.Services;
using SleekHub.App.ViewModels;
using SleekHub.Core.Series;
using Xunit.Abstractions;

namespace SleekHub.Windows.Tests;

public sealed class SeriesTests(ITestOutputHelper o) : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
    private AppServices _s = null!;
    public Task InitializeAsync() { _s = new AppServices(_dir); return Task.CompletedTask; }
    public async Task DisposeAsync() { await _s.DisposeAsync(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public async Task TvMaze_answers_with_shows_and_episodes()
    {
        var hits = await TvMaze.SearchAsync(_s.Http, "stranger things", default);
        foreach (var h in hits) o.WriteLine($"{h.Id} {h.Title} {h.Year} {h.Status} on {h.FirstOn}, site {h.OfficialSite}");
        var f = hits.First(h => h.Title == "Stranger Things");
        Assert.NotNull(f.Cover);
        Assert.Equal(("Netflix", false), (f.FirstOn, f.Full));

        _s.Series.Add(f, SeriesState.Watching);
        await SeriesActions.RefreshAsync(_s, TimeSpan.FromHours(12), default);
        var s = _s.Series.Get(f.Id)!;
        o.WriteLine($"{s.Info.Episodes.Count} episodes, first {s.Next}, opens {s.Open(s.Where!)}");
        Assert.True(s.Info.Full && s.Info.Episodes.Count > 30);
        Assert.Equal("S1 E1", s.Next!.Code);
        Assert.True(s.NextIsOut(DateTime.UtcNow));
        Assert.Equal("Netflix", s.Where);
        Assert.DoesNotContain("<", s.Info.Description);

        // Eight quick questions stay inside what TVmaze allows.
        var took = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(1, 8).Select(i => TvMaze.ByIdAsync(_s.Http, i, default)));
        Assert.InRange(took.Elapsed.TotalSeconds, 4, 60);
    }
}
