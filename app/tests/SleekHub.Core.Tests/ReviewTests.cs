using System.Net;
using System.Text;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;

namespace SleekHub.Core.Tests;

/// <summary>Damaged input, failures halfway and other things that go wrong on real PCs.</summary>
public class ReviewTests
{
    [Fact]
    public void Every_table_is_either_backed_up_or_named_as_staying_here()
    {
        using var s = new Sandbox();
        using var c = new Database(Path.Combine(s.Root, "g.db")).Open();
        using var cmd = Database.Cmd(c, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'", null);
        using var r = cmd.ExecuteReader();
        var all = new List<string>();
        while (r.Read()) all.Add(r.GetString(0));
        Assert.Equal(all.Order(), DataBackup.Known.Order());
    }

    [Fact]
    public void Backup_brings_back_status_and_lists_but_not_what_was_seen_of_the_pc()
    {
        using var s = new Sandbox();
        var db = new Database(Path.Combine(s.Root, "g.db"));
        var id = new GameStore(db).AddManual("Mine", new LaunchSpec(LaunchKind.Executable, "/a.exe"), null, []);
        void Sql(string q) { using var c = db.Open(); Database.Exec(c, q); }
        long N(string t) { using var c = db.Open(); return (long)Database.Scalar(c, "SELECT COUNT(*) FROM " + t)!; }
        string[] kept = ["game_status", "wishlist", "crosshairs", "play_limits", "pictures_liked"];
        Sql($"INSERT INTO game_status VALUES({id},'Playing','x'); INSERT INTO wishlist(app_id,title,added_utc) VALUES('1','W','x'); INSERT INTO crosshairs(name,code,added_utc) VALUES('n','c','x');" +
            $"INSERT INTO play_limits VALUES({id},60,NULL); INSERT INTO pictures_liked VALUES('/p','x'); INSERT INTO pc_state VALUES('gpu','k','n','v');");
        var file = Path.Combine(s.Root, "b.sleekhub");
        new DataBackup(db).Save(file);
        Sql(string.Concat(kept.Select(t => $"DELETE FROM {t};")) + "UPDATE pc_state SET value='newer'");
        new DataBackup(db).Restore(file);
        foreach (var t in kept) Assert.True(N(t) == 1, t);
        using var x = db.Open();
        Assert.Equal("newer", Database.Scalar(x, "SELECT value FROM pc_state"));
    }

    [Theory] [InlineData(11)] [InlineData(12)]
    public void A_damaged_length_is_unreadable_not_a_crash(byte tag)
    {
        using var s = new Sandbox();
        foreach (var len in new byte[][] { [0x7f, 0xff, 0xff, 0xff], [0x80, 0, 0, 0], [0x40, 0, 0, 1] })
            Assert.Null(Nbt.ReadFile(s.Bytes([10, 0, 0, tag, 0, 1, (byte)'a', .. len], "level.dat")));
    }

    [Fact]
    public void Arguments_survive_being_written_and_read_again()
    {
        string[] args = ["-a", @"C:\my games\", @"C:\x\", @"\\srv\a b", "say \"hi\"", @"odd\""quote", @"two words\\", "", @"a\b"];
        Assert.Equal(args, CommandLine.Split(CommandLine.Join(args)));
        Assert.Equal([@"C:\dir\file", @"\\srv\x"], CommandLine.Split(@"C:\dir\file \\srv\x"));
    }

    [Fact]
    public void One_odd_epic_manifest_does_not_hide_the_others()
    {
        using var s = new Sandbox();
        string[] at = ["ProgramData", "Epic", "EpicGamesLauncher", "Data", "Manifests"];
        var dir = s.Dir("g").Replace("\\", "\\\\");
        s.File($$"""{"AppName":"a","DisplayName":"Good","InstallLocation":"{{dir}}"}""", [.. at, "a.item"]);
        s.File("[1,2]", [.. at, "b.item"]);
        s.File($$"""{"AppName":"c","DisplayName":"Odd","InstallLocation":"{{dir}}","AppCategories":[1]}""", [.. at, "c.item"]);
        var r = new EpicScanner(new FakeRegistry(), s.Paths).Scan(default);
        Assert.Equal("Good", Assert.Single(r.Games).Title);
        Assert.NotNull(r.Warning);
    }

    [Fact]
    public void One_odd_curseforge_instance_does_not_hide_the_others()
    {
        using var s = new Sandbox();
        string[] at = ["Users", "me", "curseforge", "minecraft", "Instances"];
        s.File("""{"name":"Good","gameVersion":"1.21.1","baseModLoader":{"name":"forge-1"}}""", [.. at, "a", "minecraftinstance.json"]);
        s.File("[]", [.. at, "b", "minecraftinstance.json"]);
        s.File("""{"name":"NoLoader","baseModLoader":{"name":""}}""", [.. at, "c", "minecraftinstance.json"]);
        var r = new MinecraftScanner(s.Paths, _ => null).Scan(default);
        Assert.Equal(["Good", "NoLoader"], r.Games.Where(g => g.Group == "CurseForge").Select(g => g.Title).Order());
    }

    private static (ServerStore, ServerInfo) Server(Sandbox s)
    {
        var st = new ServerStore(new HttpClient(new FakeWeb()), Path.Combine(s.Root, "servers"), new NullLog());
        var i = new ServerInfo("One", "One", "1.21.4", null, null, 21, 512, ["-jar", "x"], DateTime.UtcNow);
        Directory.CreateDirectory(Path.Combine(st.Dir(i), "world"));
        return (st, i);
    }

    [Fact]
    public void A_damaged_server_world_can_be_replaced_and_is_kept()
    {
        using var s = new Sandbox();
        var (st, i) = Server(s);
        var level = Path.Combine(st.WorldDir(i), "level.dat");
        File.WriteAllText(level, "good");
        var b = st.BackUp(i, null, default);
        File.Delete(level);
        File.WriteAllText(Path.Combine(st.WorldDir(i), "rest.txt"), "still here");
        st.RestoreBackup(i, b, default);
        Assert.Equal("good", File.ReadAllText(level));
        Assert.Equal("still here", File.ReadAllText(Path.Combine(Directory.GetDirectories(st.Dir(i), "world damaged*").Single(), "rest.txt")));
        Assert.Single(st.Backups(i));
        var bad = new FileInfo(s.File("no zip", "bad.zip"));
        Assert.ThrowsAny<Exception>(() => st.RestoreBackup(i, bad, default));
        Assert.Equal("good", File.ReadAllText(level));
        Assert.False(Directory.Exists(st.WorldDir(i) + ".new"));
    }

    [Fact]
    public void Server_settings_that_cannot_be_read_are_not_overwritten()
    {
        using var s = new Sandbox();
        var (st, i) = Server(s);
        var f = Path.Combine(st.Dir(i), "server.properties");
        File.WriteAllText(f, "view-distance=10\n");
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => st.SetProperties(i, new Dictionary<string, string> { ["motd"] = "x" }));
        Assert.Equal("view-distance=10\n", File.ReadAllText(f));
    }

    private sealed class Broken(int good) : Stream
    {
        private int _left = good;
        public override int Read(byte[] b, int o, int n) { if (_left == 0) throw new HttpIOException(HttpRequestError.ResponseEnded, "cut"); n = Math.Min(n, _left); _left -= n; return n; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin k) => 0; public override void SetLength(long v) { } public override void Write(byte[] b, int o, int n) { }
    }

    [Fact]
    public async Task A_connection_cut_halfway_is_reported_in_words_and_leaves_no_file()
    {
        using var s = new Sandbox();
        var web = new FakeWeb();
        web.Routes["modrinth.com"] = (_, _) => new(HttpStatusCode.OK) { Content = new StreamContent(new Broken(100)) };
        var http = new HttpClient(web);
        await Assert.ThrowsAsync<ModException>(() => new ModrinthSource(http).ProjectsAsync(["a"], default));
        var mm = new ModManager([], http, Path.Combine(s.Root, "backup"), new NullLog());
        var f = new ModFile { Source = ModSource.Modrinth, ProjectId = "p", VersionId = "2", VersionName = "2", FileName = "b.jar", Url = "https://cdn.modrinth.com/b.jar", Sha512 = "x" };
        var e = await Assert.ThrowsAsync<ModException>(() => mm.DownloadAsync(f, s.Dir("mods"), default));
        Assert.Contains("interrupted", e.Message);
        Assert.Empty(Directory.GetFiles(s.Dir("mods")));
    }

    [Fact]
    public async Task A_time_limit_during_an_update_is_a_failure_of_that_mod_not_the_end_of_the_run()
    {
        using var s = new Sandbox();
        var web = new FakeWeb();
        web.Routes["slow.jar"] = (_, _) => throw new TaskCanceledException("timeout");
        var ok = Encoding.UTF8.GetBytes("new");
        web.File("quick.jar", ok);
        var mm = new ModManager([], new HttpClient(web), Path.Combine(s.Root, "backup"), new NullLog());
        ModFile F(string n) => new() { Source = ModSource.Modrinth, ProjectId = n, VersionId = "2", VersionName = "2", FileName = n + ".jar", Url = $"https://cdn.modrinth.com/{n}.jar", Sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(ok)) };
        var (a, b) = (s.File("a", "i", "mods", "a.jar"), s.File("b", "i", "mods", "b.jar"));
        var r = await mm.UpdateAsync([new ModUpdate(a, "A", F("slow"), F("slow")), new ModUpdate(b, "B", F("quick"), F("quick"))], new MinecraftTarget("I", s.Dir("i"), "1", "Fabric", false), null, default);
        Assert.Equal((1, 1), (r.Updated, r.Failures.Count));
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void Going_back_keeps_the_new_file_when_the_old_one_cannot_return()
    {
        using var s = new Sandbox();
        var (old, now, kept) = (Path.Combine(s.Dir("mods"), "a-1.jar"), s.File("new", "mods", "a-2.jar"), s.File("old", "backup", "1", "000-a-1.jar"));
        File.WriteAllText(old, "in the way");
        var mm = new ModManager([], new HttpClient(new FakeWeb()), Path.Combine(s.Root, "backup"), new NullLog());
        Assert.Single(mm.RollBack(new UpdateBatch("1", DateTime.UtcNow, s.Root, [new BackupEntry(old, kept, now)])));
        Assert.Equal(("new", "old", "in the way"), (File.ReadAllText(now), File.ReadAllText(kept), File.ReadAllText(old)));
    }
}
