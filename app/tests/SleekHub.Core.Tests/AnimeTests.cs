using System.Text.Json;
using SleekHub.Core.Anime;
using SleekHub.Core.Data;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Tests;

public sealed class AnimeTests
{
    private static AnimeInfo Info(int id = 1, int? eps = 12, int? next = null, DateTime? at = null, string status = "FINISHED", params EpisodeLink[] links) =>
        new(id, "Show " + id, null, null, eps, 80, status, "Fall 2026", next, at, [new(Services.Crunchyroll, "https://www.crunchyroll.com/series/A/show"), new(Services.Netflix, "https://www.netflix.com/title/1")], links);

    private const string Reply = """
        {"data":{"Page":{"media":[
          {"id":7,"title":{"english":null,"romaji":"Sousou"},"episodes":28,"status":"RELEASING","season":"FALL","seasonYear":2026,"averageScore":91,
           "description":"An elf.<br><br>\n<i>More</i> &amp; more. (Source: X)","coverImage":{"large":"https://s4.anilist.co/x.jpg"},"nextAiringEpisode":{"episode":5,"airingAt":1790000000},
           "externalLinks":[{"url":"http://www.crunchyroll.com/series/G/frieren"},{"url":"https://www.netflix.com/title/817"},{"url":"https://evilcrunchyroll.com/x"},{"url":"https://twitter.com/x"},{"url":null}],
           "streamingEpisodes":[{"title":"Episode 2 - The Mage","url":"http://www.crunchyroll.com/watch/B"},{"title":"Episode 1 - Start","url":"https://www.crunchyroll.com/watch/A"},{"title":"Episode 3","url":"https://www.crunchyroll.com/watch/C"},
             {"title":"Episode 4 - One","url":"https://www.crunchyroll.com/watch/D"},{"title":"Episode 4 - Two","url":"https://www.crunchyroll.com/watch/E"},{"title":"Episode 5.5 - Recap","url":"https://www.crunchyroll.com/watch/F"},{"title":"Episode 6 - X","url":"https://example.com/6"}]},
          {"id":8,"title":{"english":null,"romaji":null}},
          {"id":9,"title":{"english":"Bare","romaji":"B"},"episodes":null,"status":null,"season":null,"seasonYear":null,"averageScore":null,"description":null,"coverImage":null,"nextAiringEpisode":null,"externalLinks":null,"streamingEpisodes":null}
        ]}}}
        """;

    [Fact]
    public void AniList_replies_are_read()
    {
        using var d = JsonDocument.Parse(Reply);
        var l = AniList.Parse(d.RootElement);
        Assert.Equal([7, 9], l.Select(x => x.Id));
        var f = l[0];
        Assert.Equal(("Sousou", 28, 91, "Fall 2026", 5), (f.Title, f.Episodes, f.Score, f.Season, f.NextEpisode));
        Assert.Equal("An elf.\n\nMore & more. (Source: X)", f.Description);
        Assert.Equal([new ServiceLink("Crunchyroll", "https://www.crunchyroll.com/series/G/frieren"), new ServiceLink("Netflix", "https://www.netflix.com/title/817")], f.Links);
        Assert.Equal([(1, "Start"), (2, "The Mage"), (3, null)], f.EpisodeLinks.Select(e => (e.Number, e.Title)));
        Assert.All(f.EpisodeLinks, e => Assert.StartsWith("https://", e.Url));
        Assert.Null(l[1].Season);
        using var bad = JsonDocument.Parse("""{"errors":[{"message":"x"}],"data":null}""");
        Assert.Throws<ModException>(() => AniList.Parse(bad.RootElement));
    }

    [Theory]
    [InlineData("https://www.crunchyroll.com/series/X", "Crunchyroll")]
    [InlineData("http://crunchyroll.com/a", "Crunchyroll")]
    [InlineData("https://www.netflix.com/title/8", "Netflix")]
    [InlineData("https://netflix.com.evil.io/title/8", null)]
    [InlineData("https://notnetflix.com/", null)]
    [InlineData("https://user@netflix.com/", null)]
    [InlineData("https://netflix.com:444/", null)]
    [InlineData("file:///netflix.com", null)]
    [InlineData("javascript:alert(1)//netflix.com", null)]
    [InlineData("netflix.com", null)]
    public void Only_the_two_services_are_accepted(string url, string? service)
    {
        var l = Services.Read(url);
        Assert.Equal(service, l?.Service);
        if (l is not null) Assert.StartsWith("https://", l.Url);
    }

    [Theory]
    [InlineData("[Group] My Show - 05 (1080p) [ABCD1234]", 5)]
    [InlineData("My.Show.S02E11.1080p.WEB.x264", 11)]
    [InlineData("My Show Episode 7", 7)]
    [InlineData("My_Show_-_12v2_[720p]", 12)]
    [InlineData("03", 3)]
    [InlineData("Mob Psycho 100 - 04", 4)]
    [InlineData("86 - 09", 9)]
    [InlineData("Show 2024 1080p 08", 8)]
    [InlineData("Show 2 14", null)]
    [InlineData("Opening", null)]
    public void Episode_numbers_come_from_file_names(string name, int? n) => Assert.Equal(n, EpisodeFiles.Number(name));

    [Fact]
    public void Files_are_found_one_level_deep_and_in_order()
    {
        using var s = new Sandbox();
        foreach (var f in new[] { "Show - 10.mkv", "Show - 2.mp4", "note.txt" }) s.File("", "v", f);
        s.File("", "v", "Extra", "Show - 1.mkv");
        Assert.Equal([1, 2, 10], EpisodeFiles.In(Path.Combine(s.Root, "v")).Select(f => f.Number));
        Assert.Empty(EpisodeFiles.In(Path.Combine(s.Root, "gone")));
        Assert.Empty(EpisodeFiles.In(null));
    }

    [Fact]
    public void Watching_moves_on_finishes_and_goes_back()
    {
        using var s = new Sandbox();
        var a = new AnimeStore(new Database(Path.Combine(s.Root, "a.db")));
        a.Add(Info(1, 3), AnimeState.Planned);
        a.Add(Info(1, 3), AnimeState.Finished); // already there: nothing changes
        var x = Assert.Single(a.All());
        Assert.Equal((AnimeState.Planned, 0, 1), (x.State, x.Watched, x.Next));
        x = a.SetWatched(x, 2);
        Assert.Equal(AnimeState.Watching, a.Get(1)!.State);
        x = a.SetWatched(x, 7);
        Assert.Equal((3, AnimeState.Finished, true), (a.Get(1)!.Watched, a.Get(1)!.State, a.Get(1)!.AllSeen));
        a.SetWatched(x, 2);
        Assert.Equal(AnimeState.Watching, a.Get(1)!.State);
        a.Save(a.Get(1)! with { Service = Services.Netflix, Folder = "f", Link = "https://www.netflix.com/title/9" });
        var kept = a.Get(1)!;
        a.SetInfo([Info(1, 4)], DateTime.UtcNow);
        Assert.Equal((4, Services.Netflix, "f", 2), (a.Get(1)!.Info.Episodes, a.Get(1)!.Service, a.Get(1)!.Folder, a.Get(1)!.Watched));
        a.Remove(1);
        Assert.Empty(a.All());
        a.Restore(kept);
        Assert.Equal((2, "f", Services.Netflix, AnimeState.Watching), (a.Get(1)!.Watched, a.Get(1)!.Folder, a.Get(1)!.Service, a.Get(1)!.State));
    }

    [Fact]
    public void Continue_opens_the_best_address()
    {
        var x = new AnimeShow(Info(1, 12, links: new EpisodeLink(4, "T", "https://www.crunchyroll.com/watch/4")), AnimeState.Watching, null, null, null, 3, DateTime.UtcNow, null);
        Assert.Equal(Services.Crunchyroll, x.Where);
        Assert.Equal(("https://www.crunchyroll.com/watch/4", Landing.Episode), x.Open(Services.Crunchyroll, 4));
        Assert.Equal(("https://www.crunchyroll.com/series/A/show", Landing.Show), x.Open(Services.Crunchyroll, 5));
        Assert.Equal(("https://www.netflix.com/title/1", Landing.Show), x.Open(Services.Netflix, 4));
        var own = x with { Link = "https://www.netflix.com/title/22" };
        Assert.Equal(("https://www.netflix.com/title/22", Landing.Show), own.Open(Services.Netflix, 4));
        Assert.Equal(Landing.Episode, own.Open(Services.Crunchyroll, 4).On);
        var bare = x with { Info = x.Info with { Links = [], EpisodeLinks = [], Title = "A & B" }, Link = "https://evil.io/netflix.com" };
        Assert.Equal(("https://www.netflix.com/search?q=A%20%26%20B", Landing.Search), bare.Open(Services.Netflix, 1));
        Assert.Equal(Services.Files, (bare with { Folder = "f" }).Where);
    }

    [Fact]
    public void News_comes_once_per_episode_and_only_when_it_aired()
    {
        using var s = new Sandbox();
        var a = new AnimeStore(new Database(Path.Combine(s.Root, "a.db")));
        var now = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
        a.Add(Info(1, 12, 5, now.AddHours(1), "RELEASING"), AnimeState.Watching);
        a.Add(Info(2, 12, 5, now.AddHours(-1), "RELEASING"), AnimeState.Planned);
        Assert.Empty(a.TakeNews(now));
        Assert.Equal(4, a.Get(1)!.Info.Aired(now));
        Assert.True((a.Get(1)! with { Watched = 3 }).NextIsOut(now));
        Assert.False((a.Get(1)! with { Watched = 4 }).NextIsOut(now));
        var n = Assert.Single(a.TakeNews(now.AddHours(2)));
        Assert.Equal((1, 5), (n.Show.Info.Id, n.Episode));
        Assert.Empty(a.TakeNews(now.AddHours(2)));
        a.SetInfo([Info(1, 12, 6, now.AddDays(7), "RELEASING")], now);
        Assert.Single(a.TakeNews(now.AddDays(7).AddMinutes(1)));
        Assert.Empty(a.TakeNews(now.AddDays(30)));
    }

    [Fact]
    public void Positions_are_remembered()
    {
        using var s = new Sandbox();
        var a = new AnimeStore(new Database(Path.Combine(s.Root, "a.db")));
        Assert.Null(a.GetSpot("x.mkv"));
        a.SetSpot("x.mkv", 100, 1400);
        a.SetSpot("x.mkv", 1300, 1400);
        a.SetSpot("x.mkv", double.NaN, 1400);
        Assert.Equal(new Spot(1300, 1400), a.GetSpot("x.mkv"));
        Assert.True(a.GetSpot("x.mkv")!.Seen);
    }

    [Theory]
    [InlineData(1, "Winter 2026")]
    [InlineData(6, "Spring 2026")]
    [InlineData(9, "Summer 2026")]
    [InlineData(12, "Fall 2026")]
    public void Seasons_have_names(int month, string name) => Assert.Equal(name, AniList.SeasonName(new DateTime(2026, month, 5)));
}
