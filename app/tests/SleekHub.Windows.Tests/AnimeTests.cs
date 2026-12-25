using System.IO;
using SleekHub.App.Services;
using SleekHub.App.ViewModels;
using SleekHub.Core.Anime;
using SleekHub.Platform;
using Xunit.Abstractions;
using Sites = SleekHub.Core.Anime.Services;

namespace SleekHub.Windows.Tests;

public sealed class AnimeTests(ITestOutputHelper o) : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
    private AppServices _s = null!;
    public Task InitializeAsync() { _s = new AppServices(_dir); return Task.CompletedTask; }
    public async Task DisposeAsync() { await _s.DisposeAsync(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public async Task AniList_answers_with_links_to_both_services()
    {
        var hits = await AniList.SearchAsync(_s.Http, "Frieren", default);
        foreach (var h in hits) o.WriteLine($"{h.Id} {h.Title} {h.Season} {h.Episodes} [{string.Join(", ", h.Links)}] {h.EpisodeLinks.Count} episode links");
        var f = hits.First(h => h.LinkOf(Sites.Crunchyroll) is not null);
        Assert.NotNull(f.Cover);
        Assert.NotNull(f.Description);
        Assert.DoesNotContain("<br", f.Description);

        var season = await AniList.SeasonAsync(_s.Http, DateTime.Now, default);
        o.WriteLine($"season: {season.Count}, Crunchyroll {season.Count(x => x.LinkOf(Sites.Crunchyroll) is not null)}, Netflix {season.Count(x => x.LinkOf(Sites.Netflix) is not null)}, with a next episode {season.Count(x => x.NextUtc is not null)}, with episode links {season.Count(x => x.EpisodeLinks.Count > 0)}");
        Assert.True(season.Count > 20);
        Assert.Contains(season, x => x.LinkOf(Sites.Netflix) is not null);
        Assert.Contains(season, x => x.NextUtc > DateTime.UtcNow);

        _s.Anime.Add(f with { Description = "old" }, AnimeState.Watching);
        await AnimeActions.RefreshAsync(_s, default);
        Assert.NotEqual("old", _s.Anime.Get(f.Id)!.Info.Description);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\" --single-argument %1", "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe")]
    [InlineData("C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe --single-argument %1", "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe")]
    [InlineData("\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -osint -url \"%1\"", null)]
    [InlineData("chrome.exe %1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_known_browsers_get_a_plain_window(string? command, string? exe) => Assert.Equal(exe, Browser.Exe(command));

    [Fact]
    public void Browser_refuses_anything_but_secure_pages()
    {
        o.WriteLine($"plain window: {Browser.AppWindow() ?? "no"}");
        Assert.Throws<LaunchException>(() => Browser.Open("http://www.netflix.com"));
        Assert.Throws<LaunchException>(() => Browser.Open("file:///C:/Windows/notepad.exe"));
    }

    private sealed class Spy(string path) : App.Controls.IEpisodeSpot
    {
        public string Path => path;
        public double StartAt => 5.5; // the clip is eight seconds long
        public (double At, double Length) Last;
        public bool NoCodec;
        public void At(double seconds, double length) => Last = (seconds, length);
        public void Failed() => NoCodec = true;
    }
    [Fact]
    public void A_video_plays_from_the_remembered_position_to_the_end()
    {
        var spy = new Spy(Path.Combine(AppContext.BaseDirectory, "samples", "clip.mp4"));
        Exception? error = null;
        var seen = new List<(double Clock, double At)>();
        var took = System.Diagnostics.Stopwatch.StartNew();
        var t = new Thread(() =>
        {
            try
            {
                var w = new System.Windows.Window { Width = 500, Height = 400 };
                foreach (var k in new[] { "Surface", "BorderStrong", "AccentStrong" }) w.Resources[k] = System.Windows.Media.Brushes.Gray;
                var player = new App.Controls.EpisodePlayer { Episode = spy };
                w.Content = player;
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                timer.Tick += (_, _) => { if (seen.Count == 0 || seen[^1].At != player.Position) seen.Add((took.Elapsed.TotalSeconds, player.Position)); if (spy.NoCodec || (spy.Last.Length > 0 && spy.Last.At >= spy.Last.Length) || took.Elapsed > TimeSpan.FromSeconds(30)) { timer.Stop(); w.Close(); w.Dispatcher.InvokeShutdown(); } };
                timer.Start();
                w.Show();
                System.Windows.Threading.Dispatcher.Run();
            }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        o.WriteLine($"codec: {!spy.NoCodec}, {spy.Last}, {took.Elapsed.TotalSeconds:0.0} s");
        o.WriteLine(string.Join("  ", seen.Select(x => $"{x.Clock:0.0}s:{x.At:0.0}")));
        Assert.Null(error);
        // Windows Server has no media features unless they are installed. The page then says so instead of playing.
        if (spy.NoCodec) return;
        Assert.InRange(spy.Last.Length, 7.5, 8.5);
        Assert.Equal(spy.Last.Length, spy.Last.At);
// Most of what played lies after the remembered position. A slow start of the player itself does not count.
        Assert.InRange(seen.Where(x => x.At is > 0.05 and < 4.5).Select(x => x.At).DefaultIfEmpty(0).Max(), 0, 2);
    }
}
