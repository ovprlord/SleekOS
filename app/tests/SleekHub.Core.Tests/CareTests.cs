using SleekHub.Core.Cleanup;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Monitoring;

namespace SleekHub.Core.Tests;

public sealed class CareTests
{
    private static byte[] Data(int seed, int n = 1_500_000) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

    [Fact]
    public void Duplicates_compare_contents()
    {
        using var s = new Sandbox();
        var a = s.Bytes(Data(1), "d", "a.mp4");
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddDays(-5));
        var b = s.Bytes(Data(1), "d", "sub", "copy.mp4");
        var almost = Data(1); almost[700_000] ^= 1; // same size, same start and end
        s.Bytes(almost, "d", "almost.mp4");
        s.Bytes(Data(1), "d", "game", "a.mp4");
        s.Bytes(Data(1), "d", "blocked", "a.mp4");
        s.Bytes(Data(1), "d", ".hidden", "a.mp4");
        s.Bytes(Data(2), "d", "x.dll"); s.Bytes(Data(2), "d", "y.dll");
        s.Bytes(Data(3, 100), "d", "s1.txt"); s.Bytes(Data(3, 100), "d", "s2.txt");
        var g = Assert.Single(Duplicates.Find(Path.Combine(s.Root, "d"), f => f.Contains("blocked") ? "no" : null, [Path.Combine(s.Root, "d", "game")], null, default));
        Assert.Equal([a, b], g.Files.Select(f => f.Path));
        Assert.Equal(1_500_000, g.Wasted);

        Assert.Null(Duplicates.CannotRemove(g, new HashSet<string> { b }));
        Assert.NotNull(Duplicates.CannotRemove(g, new HashSet<string> { a, b }));
        File.AppendAllText(a, "edited");
        Assert.NotNull(Duplicates.CannotRemove(g, new HashSet<string> { b })); // b is now the only one left
    }

    [Fact]
    public void Heat_needs_a_minute_and_does_not_nag()
    {
        var w = new HeatWatch();
        var t = new DateTime(2026, 1, 1);
        int Told(int from, int to, double temp) => Enumerable.Range(0, (to - from) / 10).Count(i => w.Add(temp, 85, t.AddSeconds(from + i * 10)));
        Assert.Equal(0, Told(0, 50, 90));
        Assert.Equal(0, Told(50, 60, 70)); // cooled down in between
        Assert.Equal(0, Told(60, 110, 90));
        Assert.Equal(1, Told(110, 600, 90));
        Assert.Equal(1, Told(600, 2400, 90));
        Assert.False(w.Add(null, 85, t.AddSeconds(2410)));
        Assert.False(w.Add(90, 85, t.AddSeconds(9000))); // first reading after a pause
    }

    [Fact]
    public void Low_space_is_told_once()
    {
        const long gb = 1L << 30;
        Assert.True(SpaceWatch.IsLow(9 * gb, 1000 * gb));
        Assert.False(SpaceWatch.IsLow(11 * gb, 1000 * gb));
        Assert.False(SpaceWatch.IsLow(8 * gb, 64 * gb));
        Assert.True(SpaceWatch.IsLow(5 * gb, 64 * gb));
        var w = new SpaceWatch();
        Assert.True(w.Add("C", 9 * gb, 1000 * gb));
        Assert.False(w.Add("C", 8 * gb, 1000 * gb));
        Assert.False(w.Add("C", 11 * gb, 1000 * gb));
        Assert.False(w.Add("C", 9 * gb, 1000 * gb));
        Assert.False(w.Add("C", 50 * gb, 1000 * gb));
        Assert.True(w.Add("C", 9 * gb, 1000 * gb));
    }

    [Fact]
    public void Backup_brings_everything_back_except_what_belongs_to_this_pc()
    {
        using var s = new Sandbox();
        var db = new Database(Path.Combine(s.Root, "g.db"));
        var (games, pins, settings) = (new GameStore(db), new PinStore(db), new SettingsStore(db));
        var spec = new LaunchSpec(LaunchKind.Executable, "/a.exe");
        var id = games.AddManual("Mine", spec, null, ["Indie"]);
        games.UpdateSession(games.BeginSession(id, DateTime.UtcNow), TimeSpan.FromHours(3));
        games.SaveProfile(new GameProfile { GameId = id, CheckBackgroundApps = true });
        pins.Add("Netflix", new LaunchSpec(LaunchKind.Uri, "https://www.netflix.com/"), null);
        new ModSets(db).Save(s.Root, "Light", []);
        settings.Update(x => { x.StartPage = "Library"; x.CurseForgeKeyProtected = "secret-key-text"; });
        void Change(string t) { using var c = db.Open(); Database.Exec(c, "INSERT INTO changes(created_utc,title,description,category,risk,status,updated_utc) VALUES('x',$t,'','','','','x')", null, ("$t", t)); }
        Change("before");
        var file = Path.Combine(s.Root, "b.sleekhub");
        new DataBackup(db).Save(file);
        Assert.DoesNotContain("secret-key-text", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        Assert.Equal(new DataBackup.Contents(1, 1, 1), DataBackup.Check(file));

        Change("after");
        games.Remove(games.All()[0]); pins.Remove(pins.All()[0].Id); games.AddManual("Other", spec, null, []);
        settings.Update(x => { x.StartPage = "Home"; x.CurseForgeKeyProtected = "newer"; });
        new DataBackup(db).Restore(file);
        settings.Reload();
        var g = Assert.Single(games.All());
        Assert.Equal(("Mine", 3.0), (g.Title, g.Playtime.TotalHours));
        Assert.True(games.Profile(g.Id).CheckBackgroundApps);
        Assert.Equal("Netflix", pins.All().Single().Title);
        Assert.Single(new ModSets(db).All(s.Root));
        Assert.Equal(("Library", "newer"), (settings.Current.StartPage, settings.Current.CurseForgeKeyProtected));
        using (var c = db.Open()) Assert.Equal(2L, Database.Scalar(c, "SELECT COUNT(*) FROM changes"));
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "sleekhub-restore-*"));
    }

    [Fact]
    public void Every_table_is_backed_up_or_left_out_on_purpose()
    {
        using var s = new Sandbox();
        var db = new Database(Path.Combine(s.Root, "g.db"));
        var there = new List<string>();
        using (var c = db.Open())
        {
            using var cmd = Database.Cmd(c, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'", null);
            using var r = cmd.ExecuteReader();
            while (r.Read()) there.Add(r.GetString(0));
        }
        Assert.Equal(there.Order(), DataBackup.Known.Order());

        var wishes = new SleekHub.Core.Games.Wishlist(db);
        wishes.Add(new("620", "Portal 2", null, null));
        using (var c = db.Open()) Database.Exec(c, "INSERT INTO pc_state(kind, key, name) VALUES('program', 'x', 'only-on-this-pc')");
        var file = Path.Combine(s.Root, "b.sleekhub");
        new DataBackup(db).Save(file);
        Assert.DoesNotContain("only-on-this-pc", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        wishes.Remove("620");
        new DataBackup(db).Restore(file);
        Assert.Equal("Portal 2", Assert.Single(wishes.All()).Title);
        using (var c = db.Open()) Assert.Equal(1L, Database.Scalar(c, "SELECT COUNT(*) FROM pc_state"));
    }

    [Fact]
    public void Wrong_files_are_refused_and_change_nothing()
    {
        using var s = new Sandbox();
        var db = new Database(Path.Combine(s.Root, "g.db"));
        new GameStore(db).AddManual("Mine", new LaunchSpec(LaunchKind.Executable, "/a.exe"), null, []);
        var b = new DataBackup(db);
        Assert.Throws<InvalidDataException>(() => b.Restore(s.File("hello there, not a backup", "x.sleekhub")));
        var good = Path.Combine(s.Root, "ok.sleekhub");
        b.Save(good);
        var bytes = File.ReadAllBytes(good);
        Assert.Throws<InvalidDataException>(() => b.Restore(s.Bytes(bytes[..(bytes.Length / 2)], "half.sleekhub")));
        foreach (var sql in new[] { "PRAGMA user_version=99", "PRAGMA user_version=2; CREATE TRIGGER t AFTER INSERT ON pins BEGIN DELETE FROM games; END", "PRAGMA user_version=2; DROP TRIGGER t; DROP TABLE sessions" })
        {
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={good};Pooling=False")) { c.Open(); Database.Exec(c, sql); }
            Assert.Throws<InvalidDataException>(() => b.Restore(good));
        }
        Assert.Single(new GameStore(db).All());
    }
}
