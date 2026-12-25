using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Monitoring;

namespace SleekHub.Core.Tests;

public class StoreTests
{
    private static DetectedGame G(string id, string title, double? min = null) => new()
    { Platform = GamePlatform.Steam, PlatformId = id, Title = title, Launch = new LaunchSpec(LaunchKind.Uri, "steam://rungameid/" + id), LauncherPlaytime = min is { } m ? TimeSpan.FromMinutes(m) : null };

    [Fact]
    public void Rescans_keep_everything_the_user_changed()
    {
        using var s = new Sandbox();
        var st = new GameStore(new Database(Path.Combine(s.Root, "g.db")));
        Assert.Equal(new MergeResult(2, 0, 0), st.Merge(GamePlatform.Steam, [G("1", "One", 60), G("2", "Two")]));
        var one = st.All().Single(g => g.PlatformId == "1");
        one.CustomTitle = "Uno"; one.Favorite = true; one.Categories = ["Shooters", "shooters", " Co-op "]; one.Notes = "n";
        st.SaveEdits(one);
        st.Remove(st.All().Single(g => g.PlatformId == "2"));

        Assert.Equal(new MergeResult(0, 2, 0), st.Merge(GamePlatform.Steam, [G("1", "One!", 90), G("2", "Two")]));
        one = st.All().Single(g => g.PlatformId == "1");
        Assert.Equal(("Uno", "One!", true, "n"), (one.Title, one.DetectedTitle, one.Favorite, one.Notes));
        Assert.Equal(["Co-op", "Shooters"], one.Categories);
        Assert.Equal(90, one.Playtime.TotalMinutes);
        Assert.True(st.All().Single(g => g.PlatformId == "2").Hidden);
        Assert.Equal(1, st.RestoreHidden());

        Assert.Equal(2, st.Merge(GamePlatform.Steam, []).Uninstalled);
        Assert.All(st.All(), g => Assert.False(g.Installed));
        st.Merge(GamePlatform.Steam, [G("1", "One")]);
        Assert.Equal(90, st.All().Single(g => g.PlatformId == "1").Playtime.TotalMinutes);
    }

    [Fact]
    public void Playtime_is_not_double_counted_and_sessions_extend()
    {
        using var s = new Sandbox();
        var st = new GameStore(new Database(Path.Combine(s.Root, "g.db")));
        st.Merge(GamePlatform.Steam, [G("1", "One", 60)]);
        var id = st.All()[0].Id;
        var ses = st.BeginSession(id, DateTime.UtcNow);
        st.UpdateSession(ses, TimeSpan.FromMinutes(5));
        st.UpdateSession(ses, TimeSpan.FromMinutes(20));
        var g = st.All()[0];
        Assert.Equal(20, g.TrackedPlaytime.TotalMinutes);
        Assert.Equal(60, g.Playtime.TotalMinutes);
    }

    [Fact]
    public void Manual_games_and_profiles_round_trip()
    {
        using var s = new Sandbox();
        var st = new GameStore(new Database(Path.Combine(s.Root, "g.db")));
        var id = st.AddManual("Mine", new LaunchSpec(LaunchKind.Executable, "/g/a.exe", ["-x", "a b"], "/g"), null, ["Indie"]);
        var g = st.All().Single();
        Assert.Equal(["-x", "a b"], g.Launch.Args);
        var plan = Guid.NewGuid();
        st.SaveProfile(new GameProfile { GameId = id, PowerScheme = plan, CheckBackgroundApps = true });
        Assert.Equal((plan, true), (st.Profile(id).PowerScheme!.Value, st.Profile(id).CheckBackgroundApps));
        Assert.Contains(id, st.GamesWithProfiles());
        st.SaveProfile(new GameProfile { GameId = id });
        Assert.Empty(st.GamesWithProfiles());
        st.Remove(g);
        Assert.Empty(st.All());
    }

    [Fact]
    public void Settings_persist_and_bad_data_falls_back()
    {
        using var s = new Sandbox();
        var db = new Database(Path.Combine(s.Root, "g.db"));
        new SettingsStore(db).Update(x => { x.Theme = AppTheme.Light; x.DashboardMetrics.Remove("Gpu"); });
        var again = new SettingsStore(db).Current;
        Assert.Equal(AppTheme.Light, again.Theme);
        Assert.DoesNotContain("Gpu", again.DashboardMetrics);
        using (var c = db.Open()) Database.Exec(c, "UPDATE settings SET value='{bad'");
        Assert.Equal(AppTheme.Dark, new SettingsStore(db).Current.Theme);
    }

    [Fact]
    public void History_is_bounded_and_ordered()
    {
        var h = new History<int>(3);
        Assert.Empty(h.Last(5));
        for (var i = 1; i <= 5; i++) h.Add(i);
        Assert.Equal([3, 4, 5], h.Last(10));
        Assert.Equal([4, 5], h.Last(2));
    }

    [Theory]
    [InlineData("netflix.com", "https://netflix.com/")] [InlineData(" https://www.twitch.tv/x?y=1 ", "https://www.twitch.tv/x?y=1")] [InlineData("http://192.168.1.2:8080", "http://192.168.1.2:8080/")]
    [InlineData("javascript:alert(1)", null)] [InlineData("file:///c:/x", null)] [InlineData("not a site", null)] [InlineData("word", null)] [InlineData("https://a@b.com", null)] [InlineData("", null)]
    public void Website_addresses(string typed, string? expected) => Assert.Equal(expected, PinStore.NormalizeUrl(typed));

    [Fact]
    public void Pins_keep_their_order()
    {
        using var s = new Sandbox();
        var p = new PinStore(new Database(Path.Combine(s.Root, "g.db")));
        var a = p.Add("Netflix", new LaunchSpec(LaunchKind.Uri, "https://www.netflix.com/"), null);
        var b = p.Add("Paint", new LaunchSpec(LaunchKind.Executable, "/x/paint.exe"), null);
        Assert.True(a.IsWebsite && !b.IsWebsite);
        p.Reorder([b.Id, a.Id]);
        Assert.Equal(["Paint", "Netflix"], p.All().Select(x => x.Title));
        p.Remove(b.Id);
        Assert.Single(p.All());
    }

    [Fact]
    public void Formatting()
    {
        Assert.Equal("1.5 GB", Format.Bytes(1.5 * 1024 * 1024 * 1024));
        Assert.Equal("512 B", Format.Bytes(512));
        Assert.Equal("yesterday", Format.Ago(DateTime.UtcNow.AddHours(-30)));
        Assert.Equal("Never", Format.Ago(null));
        Assert.Equal("1 file", Format.Count(1, "file"));
        Assert.Null(new MetricsSnapshot().CpuPercent);
        Assert.Null(new MetricsSnapshot().RamPercent);
    }
}
