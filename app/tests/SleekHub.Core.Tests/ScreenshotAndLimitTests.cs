using SleekHub.Core.Data;
using SleekHub.Core.Games;

namespace SleekHub.Core.Tests;

public sealed class ScreenshotAndLimitTests : IDisposable
{
    private readonly Sandbox _s = new();
    private readonly Database _db;
    private readonly GameStore _games;
    public ScreenshotAndLimitTests() { _db = new Database(Path.Combine(_s.Root, "t.db")); _games = new GameStore(_db); }
    public void Dispose() => _s.Dispose();

    private static Game G(string title, GamePlatform p = GamePlatform.Manual, string id = "") => new() { DetectedTitle = title, Platform = p, PlatformId = id };
    private string Shot(string when, params string[] parts)
    {
        var f = _s.Bytes([1, 2, 3], parts);
        File.SetLastWriteTimeUtc(f, DateTime.Parse(when, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));
        return f;
    }

    [Fact]
    public void Screenshots_come_from_the_places_tools_use_and_nowhere_else()
    {
        string[] videos = ["Users", "me", "Videos"], steam = ["Steam", "userdata", "11", "760", "remote"];
        var bar = Shot("2026-03-01", [.. videos, "Captures", "Rally Unlimited 2026-03-01 20-15-33.png"]);
        var other = Shot("2026-03-02", [.. videos, "Captures", "Some Window 2026-03-02 20-15-33.png"]);
        Shot("2026-03-02", [.. videos, "Captures", "Rally Unlimited 2026-03-01 20-15-33.mp4"]);
        var known = Shot("2026-03-03", [.. steam, "400", "screenshots", "1.jpg"]);
        Shot("2026-03-03", [.. steam, "400", "screenshots", "thumbnails", "1.jpg"]);
        var gone = Shot("2026-03-04", [.. steam, "999", "screenshots", "2.jpg"]);
        var amd = Shot("2026-03-05", [.. videos, "Radeon ReLive", "Old Game", "x.png"]);
        Shot("2026-03-06", [.. videos, "Holiday", "beach.jpg"]);
        var own = Shot("2026-03-07", [.. videos, "Rally Unlimited", "y.jpeg"]);
        var mc = Shot("2026-03-08", ["mc", "screenshots", "2026-03-08_10.00.00.png"]);

        var all = ScreenshotLibrary.Find([G("Rally Unlimited"), G("Portal", GamePlatform.Steam, "400"), G("My pack", GamePlatform.Prism, "prism:a")], _s.Paths, Path.Combine(_s.Root, "Steam"),
            g => g.Platform == GamePlatform.Prism ? Path.Combine(_s.Root, "mc") : null);

        Assert.Equal([(mc, "My pack"), (own, "Rally Unlimited"), (amd, "Old Game"), (gone, ScreenshotLibrary.OtherSteam), (known, "Portal"), (other, ScreenshotLibrary.OtherCaptures), (bar, "Rally Unlimited")],
            all.Select(x => (x.Path, x.Game)));
    }

    [Fact]
    public void No_folders_means_no_screenshots() => Assert.Empty(ScreenshotLibrary.Find([G("A")], _s.Paths, null, _ => null));

    [Theory]
    [InlineData("2026-12-25 23:00", "Today")]
    [InlineData("2026-12-24 00:01", "Yesterday")]
    [InlineData("2026-12-19 10:00", "Last seven days")]
    [InlineData("2027-01-02 10:00", "Today")] // a camera or PC clock that was wrong
    public void Near_days_have_names(string taken, string heading) => Assert.Equal(heading, ScreenshotLibrary.Heading(DateTime.Parse(taken), new DateTime(2026, 12, 25, 9, 0, 0)));
    [Fact]
    public void Older_pictures_stand_under_their_month() => Assert.Equal(new DateTime(2026, 12, 18).ToString("MMMM yyyy"), ScreenshotLibrary.Heading(new DateTime(2026, 12, 18), new DateTime(2026, 12, 25)));

    [Fact]
    public void Favourites_stay_marked()
    {
        var l = new LikedPictures(_db);
        l.Set(@"C:\a.png", true); l.Set(@"C:\a.png", true); l.Set(@"C:\b.png", true); l.Set(@"C:\B.png", false);
        Assert.Single(l.All());
        Assert.Contains(@"c:\A.png", l.All());
    }

    // ---------- limits ----------

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;
    private static readonly DateTime Friday = new(2026, 12, 25, 20, 0, 0, DateTimeKind.Utc);
    private long Add(string title) => _games.AddManual(title, new LaunchSpec(LaunchKind.Uri, "steam://rungameid/1"), null, []);
    private void Play(long id, DateTime start, double hours) => _games.UpdateSession(_games.BeginSession(id, start), TimeSpan.FromHours(hours));

    [Theory]
    [InlineData(DayOfWeek.Monday, "2026-12-21")]
    [InlineData(DayOfWeek.Sunday, "2026-12-20")]
    [InlineData(DayOfWeek.Friday, "2026-12-25")]
    [InlineData(DayOfWeek.Saturday, "2026-12-19")]
    public void A_week_begins_where_the_country_says(DayOfWeek first, string day) => Assert.Equal(DateOnly.Parse(day), PlayLimits.WeekStart(Friday, Zone, first));

    [Fact]
    public void Only_this_weeks_part_of_a_session_counts()
    {
        var a = Add("A");
        Play(a, new DateTime(2026, 12, 20, 23, 0, 0, DateTimeKind.Utc), 3); // two of them on Monday
        Play(a, new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc), 5);
        Play(a, new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc), 1);
        Assert.Equal(TimeSpan.FromHours(3), PlayLimits.Week(_games, Friday, Zone, DayOfWeek.Monday).Total);
    }

    [Fact]
    public void A_reached_limit_is_news_once_a_week()
    {
        var a = Add("A");
        var l = new PlayLimits(_db);
        var none = PlayLimits.Week(_games, Friday, Zone, DayOfWeek.Monday);
        var start = PlayLimits.WeekStart(Friday, Zone, DayOfWeek.Monday);
        l.Set(a, 120, none, start);
        l.Set(PlayLimits.Everything, 600, none, start);
        Play(a, Friday.AddHours(-1.9), 1.9);
        Assert.Empty(l.TakeNews(_games, Friday, Zone, DayOfWeek.Monday));
        Play(a, Friday.AddHours(-5), 0.2);
        var n = Assert.Single(l.TakeNews(_games, Friday, Zone, DayOfWeek.Monday));
        Assert.Equal((a, true), (n.GameId, n.Reached));
        Assert.Empty(l.TakeNews(_games, Friday.AddMinutes(1), Zone, DayOfWeek.Monday));

        Play(a, Friday.AddDays(4), 2.5);
        Assert.Single(l.TakeNews(_games, Friday.AddDays(5), Zone, DayOfWeek.Monday));
    }

    [Fact]
    public void A_limit_below_what_was_played_is_shown_but_not_announced_until_it_is_raised()
    {
        var a = Add("A");
        Play(a, Friday.AddHours(-3), 3);
        var l = new PlayLimits(_db);
        var week = PlayLimits.Week(_games, Friday, Zone, DayOfWeek.Monday);
        var start = PlayLimits.WeekStart(Friday, Zone, DayOfWeek.Monday);
        l.Set(a, 60, week, start);
        Assert.True(Assert.Single(l.All(week)).Reached);
        Assert.Empty(l.TakeNews(_games, Friday, Zone, DayOfWeek.Monday));
        l.Set(a, 240, week, start);
        Play(a, Friday, 1.5);
        Assert.Single(l.TakeNews(_games, Friday.AddHours(2), Zone, DayOfWeek.Monday));
        l.Set(a, 0, week, start);
        Assert.Empty(l.All(week));
    }

    [Fact]
    public void A_limit_for_a_game_that_is_gone_is_left_out()
    {
        var l = new PlayLimits(_db);
        l.Set(77, 60, PlayLimits.Week(_games, Friday, Zone), PlayLimits.WeekStart(Friday, Zone));
        Assert.Empty(l.All(PlayLimits.Week(_games, Friday, Zone)));
    }

    [Theory]
    [InlineData(300, true, 330)]
    [InlineData(600, true, 660)]
    [InlineData(660, false, 600)]
    [InlineData(600, false, 570)]
    [InlineData(30, false, 30)]
    [InlineData(PlayLimits.Most, true, PlayLimits.Most)]
    public void Steps_are_half_hours_then_hours(int from, bool up, int to) => Assert.Equal(to, PlayLimits.Step(from, up));

    [Theory]
    [InlineData(45, "45 min")]
    [InlineData(120, "2 h")]
    [InlineData(150, "2 h 30 min")]
    public void Times_read_plainly(int minutes, string text) => Assert.Equal(text, PlayLimits.Say(TimeSpan.FromMinutes(minutes)));
}
