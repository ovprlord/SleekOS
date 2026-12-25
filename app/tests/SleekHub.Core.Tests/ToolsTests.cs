using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Monitoring;
using Xunit;

namespace SleekHub.Core.Tests;

public sealed class ToolsTests : IDisposable
{
    private readonly string _d = Directory.CreateTempSubdirectory("sleek").FullName;
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(_d, true); } catch (IOException) { } }
    private Database Db() => new(Path.Combine(_d, Guid.NewGuid().ToString("N") + ".db"));
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    // ---------- why slow, connection ----------
    [Fact]
    public void Slow_names_the_program_that_causes_it()
    {
        var r = SlowCheck.Explain(new SlowInput { Cpu = 95, Ram = 40, Disk = 5, Programs = [new("Chrome", 12, 1e9, 0, 0), new("Encoder", 70, 1e8, 0, 0)], SystemDriveFree = 200L << 30, SystemDriveTotal = 500L << 30 });
        Assert.StartsWith("Encoder", r[0].Title);
        Assert.Equal(2, r[0].Weight);
        Assert.Single(r);
        Assert.Empty(SlowCheck.Explain(new SlowInput { Cpu = 8, Ram = 40, Disk = 2, SystemDriveFree = 200L << 30, SystemDriveTotal = 500L << 30 }));
    }
    [Fact]
    public void Slow_does_not_blame_a_game_for_using_the_graphics_card()
    {
        var r = SlowCheck.Explain(new SlowInput { Cpu = 40, Gpu = 99, Programs = [new("Doom", 40, 1e9, 0, 97, true)], SystemDriveFree = 200L << 30, SystemDriveTotal = 500L << 30 });
        Assert.Equal(0, Assert.Single(r).Weight);
    }
    [Fact]
    public void Connection_is_judged_from_both_sides()
    {
        PingStats P(params double?[] v) => PingStats.From(v);
        Assert.Equal(ConnectionCheck.Rating.Good, ConnectionCheck.Judge(P(2, 2, 3), P(18, 19, 18), false).Rating);
        Assert.Contains("inside your home", ConnectionCheck.Judge(P(40, 90, null), P(80, 120, null), true).Title);
        Assert.Contains("router answers", ConnectionCheck.Judge(P(2, 2), P(null, null), false).Title);
        Assert.Equal("No connection", ConnectionCheck.Judge(null, P(null, null), false).Title);
        // A router that never answers pings is no reason to blame the home network.
        Assert.Equal(ConnectionCheck.Rating.Good, ConnectionCheck.Judge(P(null, null, null), P(18, 19, 18), false).Rating);
        Assert.Equal(1, P(10, 11, null, 12).Jitter);
    }

    // ---------- wishlist ----------
    [Fact]
    public void Wishlist_tells_once_per_price_and_again_when_cheaper()
    {
        var w = new Wishlist(Db());
        w.Add(new StoreHit("10", "Game", null, new StorePrice(2000, 2000, 0, "20", null)));
        Assert.Empty(w.TakeNews());
        w.SetPrice("10", new StorePrice(1500, 2000, 25, "15", "20"), DateTime.UtcNow);
        Assert.Single(w.TakeNews());
        Assert.Empty(w.TakeNews());
        w.SetPrice("10", new StorePrice(1000, 2000, 50, "10", "20"), DateTime.UtcNow);
        Assert.Single(w.TakeNews());
        w.SetPrice("10", new StorePrice(2000, 2000, 0, "20", null), DateTime.UtcNow);
        Assert.Empty(w.TakeNews());
        w.SetPrice("10", new StorePrice(1500, 2000, 25, "15", "20"), DateTime.UtcNow);
        Assert.Single(w.TakeNews()); // a new sale
        w.SetTarget("10", 1200);
        Assert.Empty(w.TakeNews());
        w.SetPrice("10", new StorePrice(1200, 2000, 40, "12", "20"), DateTime.UtcNow);
        Assert.Single(w.TakeNews());
        w.Remove("10");
        Assert.Empty(w.All());
    }
    [Fact]
    public void Steam_replies_are_read()
    {
        var s = Wishlist.ParseSearch(J("""{"total":2,"items":[{"type":"app","name":"Portal 2","id":620,"tiny_image":"https://x/y.jpg","price":{"currency":"EUR","initial":975,"final":195}},{"type":"sub","name":"Pack","id":1},{"type":"app","name":"Free","id":5}]}"""));
        Assert.Equal(2, s.Count);
        Assert.Equal(80, s[0].Price!.Discount);
        Assert.Null(s[1].Price);
        var p = Wishlist.ParsePrices(J("""{"620":{"success":true,"data":{"price_overview":{"currency":"EUR","initial":975,"final":195,"discount_percent":80,"initial_formatted":"9,75€","final_formatted":"1,95€"}}},"5":{"success":true,"data":[]},"9":{"success":false}}"""));
        Assert.Equal(("1,95€", 80), (p["620"].Text, p["620"].Discount));
        Assert.Null(p["5"].Final);
        Assert.False(p.ContainsKey("9"));
        Assert.Equal(1499, Wishlist.ParseMoney("€14,99"));
        Assert.Null(Wishlist.ParseMoney("abc"));
    }

    // ---------- backlog, review, game night, updates, clips ----------
    [Fact]
    public void Backlog_keeps_the_day_a_status_was_set()
    {
        var db = Db();
        new GameStore(db).Merge(GamePlatform.Steam, [new DetectedGame { Platform = GamePlatform.Steam, PlatformId = "1", Title = "A", Launch = new LaunchSpec(LaunchKind.Uri, "steam://rungameid/1") }]);
        var b = new Backlog(db);
        var t = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        b.Set(1, PlayStatus.Finished, t);
        b.Set(1, PlayStatus.Finished, t.AddDays(3));
        Assert.Equal(t, b.All()[1].SinceUtc);
        Assert.Equal("In March: 2.0 h in 1 game, 1 finished.", Backlog.Month([new PlaySession(1, t, TimeSpan.FromHours(2))], b.All().Values, new DateTime(2026, 3, 15), TimeZoneInfo.Utc).Replace("2,0", "2.0"));
        b.Set(1, PlayStatus.None, t);
        Assert.Empty(b.All());
    }
    [Fact]
    public void Year_review_counts_only_its_year()
    {
        DateTime D(int y, int m, int d) => new(y, m, d, 18, 0, 0, DateTimeKind.Utc);
        var r = YearReview.For([new(1, D(2025, 12, 31), TimeSpan.FromHours(9)), new(1, D(2026, 1, 5), TimeSpan.FromHours(1)), new(2, D(2026, 1, 6), TimeSpan.FromHours(3)), new(2, D(2026, 1, 7), TimeSpan.FromHours(1)), new(2, D(2026, 5, 1), TimeSpan.FromHours(2))], 2026, TimeZoneInfo.Utc);
        Assert.Equal(TimeSpan.FromHours(7), r.Total);
        Assert.Equal((4, 3, 2L), (r.DaysPlayed, r.LongestStreak, r.Games[0].GameId));
        Assert.Equal(1, r.Best!.Month);
        Assert.Equal(TimeSpan.FromHours(3), r.Longest!.Length);
        Assert.Null(YearReview.For([], 2026, TimeZoneInfo.Utc).Best);
    }
    [Fact]
    public void Game_lists_round_trip_and_match_across_shops()
    {
        Game G(string t, GamePlatform p) => new() { Id = 1, Platform = p, PlatformId = t, DetectedTitle = t, Launch = new LaunchSpec(LaunchKind.Uri, "steam://x"), Installed = true };
        var f = Path.Combine(_d, "a.json");
        File.WriteAllText(f, GameNight.Write(" Sam ", [G("Rocket League®", GamePlatform.Epic), G("My pack", GamePlatform.Prism), G("Portal 2", GamePlatform.Steam)], DateTime.UtcNow));
        var l = GameNight.Read(f);
        Assert.Equal(("Sam", 2), (l.Name, l.Games.Count));
        var c = GameNight.Common([("Me", ["ROCKET LEAGUE", "Doom"]), ("Sam", l.Games.Select(x => x.Title)), ("Kim", ["Rocket League", "Portal 2"])]);
        Assert.Equal(3, c[0].Owners.Count);
        Assert.Equal(2, c.Count);
        var n = new GameNight(Db());
        n.Add(l); n.Add(l with { Games = [] });
        Assert.Empty(Assert.Single(n.Friends()).Games);
        File.WriteAllText(f, "{\"a\":1}");
        Assert.Throws<InvalidDataException>(() => GameNight.Read(f));
    }
    [Fact]
    public void Steam_updates_come_from_its_own_files()
    {
        string A(int f, string x = "") => $"\"AppState\" {{ \"appid\" \"7\" \"name\" \"G\" \"StateFlags\" \"{f}\" {x} }}";
        Assert.Null(SteamUpdates.Parse(A(4)));
        Assert.Null(SteamUpdates.Parse(A(1026))); // still being installed
        Assert.Equal(70, SteamUpdates.Parse(A(6, "\"BytesToDownload\" \"100\" \"BytesDownloaded\" \"30\""))!.Bytes);
        var fri = new DateTime(2026, 12, 25, 20, 30, 0);
        Assert.True(SteamUpdates.Due(fri, TimeSpan.FromHours(20), [DayOfWeek.Friday], null));
        Assert.False(SteamUpdates.Due(fri, TimeSpan.FromHours(20), [DayOfWeek.Friday], fri.AddMinutes(-20)));
        Assert.False(SteamUpdates.Due(fri, TimeSpan.FromHours(21), [DayOfWeek.Friday], null));
        Assert.False(SteamUpdates.Due(fri, TimeSpan.FromHours(20), [DayOfWeek.Monday], null));
    }
    [Fact]
    public void A_clip_plan_fits_the_size()
    {
        var p = Clips.Fit(30, 10_000_000, 1080)!;
        Assert.True((p.VideoBitrate + p.AudioBitrate) * 30.0 / 8 < 10_000_000);
        Assert.Equal(720u, p.Height);
        Assert.Null(Clips.Fit(600, 10_000_000, 1080));
        Assert.Null(Clips.Fit(10, 500_000_000, 1080)!.Height);
    }

    // ---------- memory, skins ----------
    [Fact]
    public void Memory_changes_three_lines_and_puts_them_back()
    {
        const string cfg = "[General]\nname=Pack\nOverrideMemory=false\nMaxMemAlloc=2048\nnotes=a\\nb\n\n[UI]\nx=1\n";
        File.WriteAllText(Path.Combine(_d, "instance.cfg"), cfg);
        var b = PackMemory.Set(_d, 6144);
        var t = File.ReadAllText(Path.Combine(_d, "instance.cfg"));
        Assert.Contains("OverrideMemory=true\nMaxMemAlloc=6144\nnotes=a\\nb\n\n[UI]\nx=1\n", t);
        Assert.Contains("[General]\nMinMemAlloc=1024\n", t);
        PackMemory.Restore(_d, b);
        Assert.Equal(cfg, File.ReadAllText(Path.Combine(_d, "instance.cfg")));
        const long gb = 1L << 30;
        Assert.True(PackMemory.Advise(200, 2048, true, 32 * gb).ShouldChange);
        Assert.False(PackMemory.Advise(100, 6144, true, 16 * gb).ShouldChange);
        Assert.Equal(4096, PackMemory.Advise(300, 4096, true, 8 * gb).SuggestedMb);
    }
    [Fact]
    public void Skins_are_checked_and_named_safely()
    {
        byte[] Png(int w, int h) { var b = new byte[60]; new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0); BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16), w); BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20), h); return b; }
        var s = new Skins(Path.Combine(_d, "skins"));
        Assert.Equal("evil", s.Add("../..\\evil", Png(64, 64)).Name);
        Assert.Equal("evil 2", s.Add("evil", Png(64, 32)).Name);
        Assert.Throws<InvalidDataException>(() => s.Add("x", Png(128, 128)));
        Assert.Equal("Skin con", s.Add("con", Png(64, 64)).Name);
        var v = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"textures":{"SKIN":{"url":"http://textures.minecraft.net/texture/abc"}}}"""));
        Assert.Equal("https://textures.minecraft.net/texture/abc", Skins.TextureUrl(J($$"""{"properties":[{"name":"textures","value":"{{v}}"}]}""")));
        v = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"textures":{"SKIN":{"url":"http://evil.example/abc"}}}"""));
        Assert.Null(Skins.TextureUrl(J($$"""{"properties":[{"name":"textures","value":"{{v}}"}]}""")));
    }

    // ---------- servers ----------
    [Fact]
    public void Java_versions_are_read_and_picked()
    {
        using var box = new Sandbox();
        void J2(string n, string v) { Directory.CreateDirectory(Path.Combine(_d, "java", n, "bin")); File.WriteAllText(Path.Combine(_d, "java", n, "bin", "java.exe"), ""); File.WriteAllText(Path.Combine(_d, "java", n, "release"), $"IMPLEMENTOR=\"X\"\nJAVA_VERSION=\"{v}\"\n"); }
        J2("a", "1.8.0_402"); J2("b", "21.0.3"); J2("c", "25");
        var l = JavaFinder.Find(box.Paths, [_d]).Where(j => j.Exe.StartsWith(_d, StringComparison.Ordinal)).ToList();
        Assert.Equal([8, 21, 25], l.Select(j => j.Major).Order());
        Assert.Equal(21, JavaFinder.Pick(l, 17)!.Major);
        Assert.Equal(8, JavaFinder.Pick(l, 8)!.Major);
        Assert.Null(JavaFinder.Pick([.. l.Where(j => j.Major != 8)], 8));
        Assert.Null(JavaFinder.Pick(l, 26));
    }
    [Fact]
    public void Server_settings_keep_unknown_lines_and_backups_swap_the_world()
    {
        var st = new ServerStore(new HttpClient(), Path.Combine(_d, "servers"), new FileLog(Path.Combine(_d, "log")));
        var s = new ServerInfo("One", "One", "1.21.4", "Fabric", "0.16", 21, 2048, ["-jar", "x"], DateTime.UtcNow);
        Directory.CreateDirectory(Path.Combine(st.Dir(s), "world", "region"));
        File.WriteAllText(Path.Combine(st.Dir(s), "server.properties"), "#c\r\nmotd=A\r\nview-distance=10\r\n");
        st.Save(s);
        Assert.Equal("One", Assert.Single(st.All()).Name);
        st.SetProperties(s, new Dictionary<string, string> { ["motd"] = ServerStore.Escape("Härter\\"), ["server-port"] = "25570" });
        Assert.Equal("#c\nmotd=H\\u00e4rter\\\\\nview-distance=10\nserver-port=25570\n", File.ReadAllText(Path.Combine(st.Dir(s), "server.properties")));
        Assert.Equal(25570, st.Port(s));
        Assert.Throws<IOException>(() => st.BackUp(s, null, default));
        File.WriteAllText(Path.Combine(st.WorldDir(s), "level.dat"), "old");
        var b = st.BackUp(s, null, default);
        File.WriteAllText(Path.Combine(st.WorldDir(s), "level.dat"), "new");
        Thread.Sleep(1100);
        st.RestoreBackup(s, b, default);
        Assert.Equal("old", File.ReadAllText(Path.Combine(st.WorldDir(s), "level.dat")));
        Assert.Equal(2, st.Backups(s).Count); // the replaced world is still there as a backup
        st.SetProperties(s, new Dictionary<string, string> { ["level-name"] = "../../x" });
        Assert.True(SafeIo.IsInside(st.WorldDir(s), st.Dir(s)));
        Assert.Contains("port", ServerRun.Explain("**** FAILED TO BIND TO PORT!"));
        Assert.Null(ServerRun.Explain("[12:00:00] [Server thread/INFO]: Preparing level"));
        Assert.EndsWith("neoforge-21.4.1-installer.jar", ServerStore.InstallerUrl("NeoForge", "1.21.4", "21.4.1"));
        var needs = ServerStore.ParseNeeds(J("""{"downloads":{"server":{"sha1":"a","url":"https://piston-data.mojang.com/x"}},"javaVersion":{"majorVersion":21}}"""))!;
        Assert.Equal((21, "a"), (needs.JavaMajor, needs.Sha1));
    }
    [Fact]
    public void Client_mods_are_recognised_by_their_own_files()
    {
        string Jar(string n, string entry, string text) { var f = Path.Combine(_d, n); using var z = ZipFile.Open(f, ZipArchiveMode.Create); using var w = new StreamWriter(z.CreateEntry(entry).Open()); w.Write(text); return f; }
        Assert.True(ServerStore.SaysClientOnly(Jar("a.jar", "fabric.mod.json", """{"id":"a","environment":"client"}""")));
        Assert.False(ServerStore.SaysClientOnly(Jar("b.jar", "fabric.mod.json", """{"id":"a","environment":"*"}""")));
        Assert.True(ServerStore.SaysClientOnly(Jar("c.jar", "META-INF/neoforge.mods.toml", "modLoader=\"javafml\"\nclientSideOnly=true\n")));
        Assert.False(ServerStore.SaysClientOnly(Path.Combine(_d, "missing.jar")));
    }

    /// <summary>A stand-in that talks like Minecraft's server. The real one runs in the Windows check.</summary>
    [Fact]
    public async Task A_server_starts_saves_backs_up_and_stops()
    {
        var home = new[] { "JAVA_HOME_21_X64", "JAVA_HOME_17_X64", "JAVA_HOME" }.Select(Environment.GetEnvironmentVariable).Append("/usr").FirstOrDefault(h => h is not null && SafeIo.FirstExisting(Path.Combine(h, "bin", "java.exe"), Path.Combine(h, "bin", "java")) is not null);
        if (home is null) return; // no Java on this PC
        var java = new JavaHome(SafeIo.FirstExisting(Path.Combine(home, "bin", "java.exe"), Path.Combine(home, "bin", "java"))!, 21);
        var st = new ServerStore(new HttpClient(), Path.Combine(_d, "servers"), new FileLog(Path.Combine(_d, "log")));
        var s = new ServerInfo("One", "One", "1.21.4", null, null, 21, 512, ["Fake.java", "nogui"], DateTime.UtcNow);
        Directory.CreateDirectory(Path.Combine(st.Dir(s), "world"));
        File.WriteAllText(Path.Combine(st.Dir(s), "world", "level.dat"), "x");
        File.WriteAllText(Path.Combine(st.Dir(s), "Fake.java"), """
            import java.util.*;
            class Fake { public static void main(String[] a) {
              System.out.println("[12:00:00] [Server thread/INFO]: Done (1.234s)! For help, type \"help\"");
              System.out.println("[12:00:01] [Server thread/INFO]: Steve_1 joined the game");
              System.out.println("[12:00:01] [Server thread/INFO]: <Steve_1> Alex joined the game");
              System.out.println("[12:00:01] [Server thread/INFO]: [Not Secure] <Steve_1> [x]: Alex joined the game");
              Scanner in = new Scanner(System.in);
              while (in.hasNextLine()) { String l = in.nextLine(); System.out.println("got " + l);
                if (l.startsWith("save-all")) System.out.println("[12:00:02] [Server thread/INFO]: Saved the game");
                if (l.equals("stop")) System.exit(0); } } }
            """);
        var run = ServerRun.Start(st, s, java);
        for (var i = 0; i < 200 && run.Players.Count == 0; i++) await Task.Delay(100);
        Assert.Equal((ServerState.Running, "Steve_1"), (run.State, Assert.Single(run.Players)));
        using (var p = ServerRun.Orphan(st.All()[0])) Assert.NotNull(p);
        var b = await run.BackUpAsync(null, default);
        Assert.True(b.Exists);
        run.Send("/say hi\nstop");
        Assert.True(await run.StopAsync(TimeSpan.FromSeconds(20)));
        for (var i = 0; i < 50 && run.State != ServerState.Stopped; i++) await Task.Delay(50);
        Assert.Equal(["save-off", "save-all flush", "save-on", "say histop", "stop"], run.Lines.Where(l => l.StartsWith("got ")).Select(l => l[4..]));
        Assert.Null(ServerRun.Orphan(st.All()[0]));
        Assert.Equal(0, run.ExitCode);
    }

    // ---------- world map ----------
    private static void Name(MemoryStream m, byte tag, string n) { m.WriteByte(tag); Str(m, n); }
    private static void Str(MemoryStream m, string n) { var b = Encoding.UTF8.GetBytes(n); m.WriteByte((byte)(b.Length >> 8)); m.WriteByte((byte)b.Length); m.Write(b); }
    private static void I32(MemoryStream m, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); m.Write(b); }

    /// <summary>One chunk in today's format: stone below, and in the upper section water from y 64 to 67 on one half and grass on the other.</summary>
    private static byte[] Chunk()
    {
        var m = new MemoryStream();
        m.WriteByte(10); Str(m, "");
        Name(m, 3, "DataVersion"); I32(m, 4189);
        Name(m, 10, "structures"); Name(m, 8, "x"); Str(m, "skipped"); m.WriteByte(0);
        Name(m, 9, "sections"); m.WriteByte(10); I32(m, 2);
        Name(m, 1, "Y"); m.WriteByte(3); Name(m, 10, "block_states"); Name(m, 9, "palette"); m.WriteByte(10); I32(m, 1); Name(m, 8, "Name"); Str(m, "minecraft:stone"); m.WriteByte(0); m.WriteByte(0); m.WriteByte(0);
        Name(m, 1, "Y"); m.WriteByte(4); Name(m, 10, "block_states"); Name(m, 9, "palette"); m.WriteByte(10); I32(m, 4);
        foreach (var b in new[] { "minecraft:air", "minecraft:water", "minecraft:grass_block", "minecraft:short_grass" }) { Name(m, 8, "Name"); Str(m, b); m.WriteByte(0); }
        var data = new long[256];
        for (var i = 0; i < 4096; i++)
        {
            int y = i >> 8, x = i & 15;
            long v = y >= 4 ? (y == 4 && x >= 8 ? 3 : 0) : x < 8 ? 1 : 2;
            data[i / 16] |= v << (i % 16 * 4);
        }
        Name(m, 12, "data"); I32(m, 256);
        Span<byte> l = stackalloc byte[8];
        foreach (var d in data) { BinaryPrimitives.WriteInt64BigEndian(l, d); m.Write(l); }
        m.WriteByte(0); m.WriteByte(0); m.WriteByte(0);
        return m.ToArray();
    }
    [Fact]
    public void World_map_draws_water_and_ground()
    {
        var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true)) z.Write(Chunk());
        var region = new byte[8192 + 8192];
        region[33 * 4 + 2] = 2; region[33 * 4 + 3] = 1; // chunk 1,1
        region[5 * 4 + 2] = 3; region[5 * 4 + 3] = 1; // a broken one
        BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(8192), (int)ms.Length + 1);
        region[8196] = 2;
        ms.ToArray().CopyTo(region, 8197);
        BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(12288), 200);
        region[12292] = 2;
        Directory.CreateDirectory(Path.Combine(_d, "region"));
        File.WriteAllBytes(Path.Combine(_d, "region", "r.-1.0.mca"), region);
        File.WriteAllBytes(Path.Combine(_d, "region", "r.4.4.mca"), new byte[10]);
        var map = WorldMap.Open(_d, "Overworld");
        Assert.Equal((-1, 0), Assert.Single(map.Regions));
        var t = map.Render(-1, 0, 1, default)!;
        uint At(int x, int z) => BitConverter.ToUInt32(t.Pixels, (z * 512 + x) * 4);
        Assert.Equal(0u, At(0, 0));
        Assert.Equal(0xFF7CB152, At(28, 20));
        var w = At(18, 20);
        Assert.True((w & 255) > (w >> 16 & 255), "water is blue");
        Assert.Equal(128, map.Render(-1, 0, 4, default)!.Size);
        Assert.Equal(["Overworld"], WorldMap.Dimensions(_d));
    }
    [Theory]
    [InlineData("minecraft:short_grass", 0u)] [InlineData("minecraft:grass_block", 0xFF7CB152)] [InlineData("minecraft:red_wool", 0xFFA12722)] [InlineData("minecraft:light_blue_concrete", 0xFF3AAFD9)]
    [InlineData("minecraft:poppy", 0u)] [InlineData("minecraft:snow", 0xFFF5FAFB)] [InlineData("somemod:maple_leaves", 0xFF4C7A2B)] [InlineData("somemod:strange", 0xFF7E7E7E)] [InlineData("minecraft:oak_wall_sign", 0u)]
    public void Block_colours(string name, uint want) => Assert.Equal(want, Blocks.Color(name));
}
