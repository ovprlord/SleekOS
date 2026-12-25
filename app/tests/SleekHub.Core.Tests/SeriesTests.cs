using System.Text.Json;
using SleekHub.Core.Data;
using SleekHub.Core.Mods;
using SleekHub.Core.Series;

namespace SleekHub.Core.Tests;

public sealed class SeriesTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private static SeriesInfo Info(int id = 1, string status = "Running", string? on = "Netflix", string? site = null, params (int S, int N, int Days)[] eps) =>
        new(id, "Show " + id, null, null, 8.1, status, "Drama", 2020, on, site, [.. eps.Select(e => new SeriesEpisode(e.S, e.N, null, Now.AddDays(e.Days)))], true);
    private static readonly (int, int, int)[] Two = [(1, 1, -400), (1, 2, -390), (2, 1, -2), (2, 2, 5)];

    private const string Show = """
        {"id":17861,"name":" Dark ","genres":["Drama","Crime","Thriller","Family"],"status":"Ended","premiered":"2017-12-01","officialSite":"https://www.netflix.com/title/80100172",
         "rating":{"average":8.7},"network":null,"webChannel":{"id":1,"name":"Netflix","country":null},"image":{"medium":"http://static.tvmaze.com/m.jpg","original":"https://static.tvmaze.com/o.jpg"},
         "summary":"<p><b>Dark</b> is odd.</p><p>Very &amp; so.</p>",
         "_embedded":{"episodes":[{"season":2,"number":1,"name":"B","airstamp":"2019-06-21T12:00:00+00:00"},{"season":1,"number":2,"name":"","airdate":"2017-12-02","airstamp":null},{"season":1,"number":1,"name":"Secrets","airstamp":"2017-12-01T12:00:00+00:00"},
           {"season":1,"number":null,"name":"Special","airstamp":"2018-01-01T12:00:00+00:00"},{"season":3,"number":1,"name":"TBA","airdate":"","airstamp":null}]}}
        """;

    [Fact]
    public void TvMaze_replies_are_read()
    {
        using var d = JsonDocument.Parse(Show);
        var s = TvMaze.ParseShow(d.RootElement)!;
        Assert.Equal((17861, "Dark", 8.7, "Drama, Crime, Thriller", 2017, "Netflix", true, true), (s.Id, s.Title, s.Score, s.Genres, s.Year, s.FirstOn, s.Full, s.Ended));
        Assert.Equal("https://static.tvmaze.com/m.jpg", s.Cover);
        Assert.StartsWith("Dark is odd.\n", s.Description);
        Assert.EndsWith("Very & so.", s.Description);
        Assert.Equal(["S1 E1", "S1 E2", "S2 E1", "S3 E1"], s.Episodes.Select(e => e.Code));
        Assert.Equal(new DateTime(2017, 12, 2, 0, 0, 0, DateTimeKind.Utc), s.Episodes[1].AtUtc);
        Assert.Null(s.Episodes[1].Name);
        Assert.Null(s.Episodes[3].AtUtc);

        using var l = JsonDocument.Parse("""[{"score":1,"show":{"id":5,"name":"Bare","rating":{"average":null},"image":null,"summary":null,"webChannel":null,"network":{"name":"BBC One"},"premiered":null,"officialSite":null}},{"show":null},{"score":1}]""");
        var b = Assert.Single(TvMaze.ParseSearch(l.RootElement));
        Assert.Equal(("Bare", null, "BBC One", false), (b.Title, b.Score, b.FirstOn, b.Full));
        using var bad = JsonDocument.Parse("{}");
        Assert.Throws<ModException>(() => TvMaze.ParseSearch(bad.RootElement));
        Assert.Null(TvMaze.ParseShow(bad.RootElement));
    }

    [Theory]
    [InlineData("https://www.netflix.com/title/1", "Netflix")]
    [InlineData("http://www.disneyplus.com/series/x", "Disney+")]
    [InlineData("https://www.primevideo.com/detail/x", "Prime Video")]
    [InlineData("https://www.amazon.de/gp/video/detail/B0", "Prime Video")]
    [InlineData("https://www.amazon.de/dp/B0", null)]
    [InlineData("https://play.max.com/show/x", "HBO Max")]
    [InlineData("https://play.hbomax.com/show/x", "HBO Max")]
    [InlineData("https://tv.apple.com/us/show/x", "Apple TV")]
    [InlineData("https://www.apple.com/tv", null)]
    [InlineData("https://www.hulu.com/series/x", "Hulu")]
    [InlineData("https://youtu.be/x", "YouTube")]
    [InlineData("https://notmax.com/x", null)]
    [InlineData("https://netflix.com.evil.io/x", null)]
    [InlineData("https://a@netflix.com/x", null)]
    [InlineData("https://netflix.com:8443/x", null)]
    [InlineData("javascript:alert(1)//hulu.com", null)]
    [InlineData("hulu.com", null)]
    public void Only_known_services_are_accepted(string url, string? service)
    {
        var l = Streaming.Read(url);
        Assert.Equal(service, l?.Service);
        if (l is not null) Assert.StartsWith("https://", l.Url);
    }

    [Fact]
    public void Every_address_of_a_service_is_one_it_accepts_itself()
    {
        foreach (var n in Streaming.Names) { var (url, on) = Streaming.Find(n, "A & B?"); Assert.Equal(n, Streaming.Read(url)?.Service); if (on == Landing.Search) Assert.EndsWith("A%20%26%20B%3F", url); }
    }

    [Fact]
    public void The_service_and_link_follow_the_user_then_the_show()
    {
        var s = new SeriesShow(Info(on: "BBC One", eps: Two), SeriesState.Watching, null, null, 1, 0, Now, null);
        Assert.Null(s.Where);
        Assert.Equal("Netflix", (s with { Info = Info() }).Where);
        Assert.Equal("Hulu", (s with { Info = Info(on: "Netflix", site: "https://www.hulu.com/dark") }).Where);
        s = s with { Info = Info(site: "https://www.netflix.com/title/9") };
        Assert.Equal(("https://www.netflix.com/title/9", Landing.Show), s.Open("Netflix"));
        Assert.Equal(("https://www.netflix.com/title/10", Landing.Show), (s with { Link = "https://www.netflix.com/title/10" }).Open("Netflix"));
        Assert.Equal(("https://www.disneyplus.com/", Landing.Home), s.Open("Disney+"));
        Assert.Equal(Landing.Search, s.Open("YouTube").On);
    }

    [Fact]
    public void Progress_runs_across_seasons_and_back()
    {
        using var box = new Sandbox();
        var st = new SeriesStore(new Database(Path.Combine(box.Root, "a.db")));
        st.Add(Info(eps: Two), SeriesState.Planned);
        var s = st.Get(1)!;
        Assert.Equal("S1 E1", s.Next!.Code);
        s = st.SetWatched(s, s.Info.Episodes[1]);
        Assert.Equal((SeriesState.Watching, "S2 E1", 2), (s.State, s.Next!.Code, s.SeenCount));
        Assert.True(s.NextIsOut(Now));
        s = st.SetWatched(s, s.Next);
        Assert.False(s.NextIsOut(Now));
        Assert.Equal("S2 E2", s.Coming(Now)!.Code);
        s = st.SetWatched(s, s.Next);
        // It still runs, so it waits in the list.
        Assert.Equal((true, SeriesState.Watching), (s.AllSeen, s.State));
        Assert.Equal(s with { TouchedUtc = default, Info = null! }, st.Get(1)! with { TouchedUtc = default, Info = null! });
        s = st.SetWatched(s, null);
        Assert.Equal(("S1 E1", 0), (s.Next!.Code, s.SeenCount));

        st.SetInfo(Info(status: "Ended", eps: [.. Two[..3]]), Now);
        s = st.SetWatched(st.Get(1)!, st.Get(1)!.Info.Episodes[^1]);
        Assert.Equal(SeriesState.Finished, s.State);
        st.SetInfo(Info(eps: [.. Two[..3], (3, 1, 3000)]), Now);
        Assert.Equal((SeriesState.Watching, "S3 E1"), (st.Get(1)!.State, st.Get(1)!.Next!.Code));

        st.Remove(1);
        Assert.Null(st.Get(1));
        st.Restore(s with { Link = "https://www.hulu.com/x", Service = "Hulu" });
        Assert.Equal(("Hulu", 2, 1), (st.Get(1)!.Where, st.Get(1)!.Season, st.Get(1)!.Watched));
    }

    [Fact]
    public void A_new_episode_is_mentioned_once()
    {
        using var box = new Sandbox();
        var st = new SeriesStore(new Database(Path.Combine(box.Root, "a.db")));
        st.Add(Info(1, eps: Two), SeriesState.Watching);
        st.Add(Info(2, eps: Two), SeriesState.Planned);
        st.Add(Info(3, eps: Two), SeriesState.Watching);
        st.SetWatched(st.Get(3)!, st.Get(3)!.Info.Episodes[2]);
        Assert.Equal((1, "S2 E1"), Assert.Single(st.TakeNews(Now)) is var (s, e) ? (s.Info.Id, e.Code) : default);
        Assert.Empty(st.TakeNews(Now));
        Assert.Equal(["S2 E2", "S2 E2"], st.TakeNews(Now.AddDays(5.5)).Select(x => x.Episode.Code));
        Assert.Empty(st.TakeNews(Now.AddDays(9)));
    }

    [Fact]
    public void An_episode_without_a_date_is_out_only_when_the_show_is_over()
    {
        var e = new SeriesEpisode(1, 1, null, null);
        Assert.False(SeriesShow.IsOut(Info(), e, Now));
        Assert.True(SeriesShow.IsOut(Info(status: "Ended"), e, Now));
    }
}
