using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;

namespace SleekHub.Core.Tests;

public class NewsAndKeyTests
{
    [Theory]
    [InlineData("key_key.jump:key.keyboard.space", "key.jump", "Space")]
    [InlineData("key_key.attack:key.mouse.left\r", "key.attack", "Left mouse")]
    [InlineData("key_mod:odd:name:key.keyboard.left.shift", "mod:odd:name", "Left Shift")]
    [InlineData("key_key.x:key.keyboard.e:CONTROL", "key.x", "Ctrl + E")]
    [InlineData("key_key.x:key.keyboard.unknown:NONE", "key.x", "No key")]
    [InlineData("key_key.x:key.keyboard.keypad.4", "key.x", "Numpad 4")]
    [InlineData("key_key.x:scancode.86", "key.x", "Key 86")]
    [InlineData("key_key.jump:57", "key.jump", "Space")]
    [InlineData("key_key.attack:-100", "key.attack", "Left mouse")]
    [InlineData("key_key.x:0", "key.x", "No key")]
    [InlineData("key_key.x:46:SHIFT", "key.x", "Shift + C")]
    [InlineData("key_key.x:208", "key.x", "Arrow down")]
    public void Reads_old_and_new_key_lines(string line, string id, string key)
    {
        var a = GameKeys.Parse(line)!;
        Assert.Equal((id, key), (a.Id, GameKeys.Pretty(a.Code, a.With)));
    }
    [Theory]
    [InlineData("fov:0.5")] [InlineData("key_key.x:")] [InlineData("soundCategory_master:1.0")] [InlineData("key_key.x:key.keyboard.")]
    public void Ignores_other_lines(string line) => Assert.Null(GameKeys.Parse(line));

    private static byte[] Jar(params (string Name, byte[] Data)[] files)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var (n, d) in files) { using var s = z.CreateEntry(n).Open(); s.Write(d); }
        return m.ToArray();
    }
    private static byte[] U(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void Finds_clashes_and_names_them_from_the_mods()
    {
        using var s = new Sandbox();
        s.File("version:4189\nkey_key.jump:key.keyboard.space\nkey_key.use:key.mouse.right\nkey_key.map.open:key.keyboard.m\nkey_key.voice.menu:key.keyboard.m\nkey_key.zoom:key.keyboard.c\nkey_key.saveToolbarActivator:key.keyboard.c\n"
            + "key_key.pickItem:key.mouse.middle\nkey_key.spectatorHotbar:key.mouse.middle\nkey_key.jei.showUses:key.mouse.right\nkey_key.other:key.keyboard.unknown\nkey_key.another:key.keyboard.unknown\nkey_key.shifted:key.keyboard.m:SHIFT\n", "mc", "options.txt");
        var a = s.Bytes(Jar(("assets/map/lang/en_us.json", U("""{"key.map.open":"Open the big map", "x":{"nested":1}, }"""))), "mc", "mods", "map.jar");
        var inner = Jar(("assets/voice/lang/en_US.lang", U("# c\nkey.voice.menu=Voice menu\n")));
        var b = s.Bytes(Jar(("META-INF/jars/voice-lib.jar", inner)), "mc", "mods", "voice.jar");
        var bad = s.File("not a zip", "mc", "mods", "bad.jar");
        var dir = Path.Combine(s.Root, "mc");
        var keys = GameKeys.Named(GameKeys.Read(dir)!, [new(bad, "Bad", null, true, 1), new(a, "Big Map", "1", true, 1), new(b, "Voice", "1", true, 1)], default);
        var c = GameKeys.Clashes(keys);
        var real = Assert.Single(c, x => x.WhyFine is null);
        Assert.Equal("M", real.Key);
        Assert.Equal([("Open the big map", "Big Map"), ("Voice menu", "Voice")], real.Actions.Select(x => (x.Name, x.Mod)));
        Assert.Equal(["C", "Middle mouse", "Right mouse"], c.Where(x => x.WhyFine is not null).Select(x => x.Key).Order());
        Assert.DoesNotContain("key.keyboard.m", GameKeys.FreeKeys(keys));
        Assert.Contains("key.keyboard.b", GameKeys.FreeKeys(keys));
    }
    [Fact]
    public void Two_vanilla_actions_the_user_put_together_are_a_clash()
    {
        var c = GameKeys.Clashes([GameKeys.Parse("key_key.jump:key.keyboard.e")!, GameKeys.Parse("key_key.inventory:key.keyboard.e")!]);
        Assert.Null(Assert.Single(c).WhyFine);
    }
    [Fact]
    public void Debug_combinations_do_not_clash()
    {
        var c = GameKeys.Clashes([GameKeys.Parse("key_key.debug.reloadChunk:key.keyboard.a")!, GameKeys.Parse("key_key.left:key.keyboard.a")!]);
        Assert.Contains("F3", Assert.Single(c).WhyFine);
    }
    [Theory] [InlineData("key.examplemod.openMap", "Open map")] [InlineData("examplemod.key.toggle_hud", "Toggle hud")] [InlineData("key.freecam.desc", "Freecam")]
    public void Guesses_a_name(string id, string name) => Assert.Equal(name, GameKeys.Guess(id));

    [Fact]
    public void Changes_one_line_keeps_the_rest_and_can_undo()
    {
        using var s = new Sandbox();
        const string text = "version:3465\r\nlastServer:münchen\r\nkey_key.jump:key.keyboard.space\r\nkey_key.zoom:key.keyboard.c:CONTROL\r\nend:1";
        var f = s.File(text, "mc", "options.txt");
        var dir = Path.GetDirectoryName(f)!;
        var e = new KeyEdits(Path.Combine(s.Root, "backups"));
        Assert.Null(e.Last(dir));
        var zoom = GameKeys.Read(dir)!.Single(a => a.Id == "key.zoom");
        e.Change(dir, zoom, "key.keyboard.v");
        Assert.Equal(text.Replace("key.keyboard.c:CONTROL", "key.keyboard.v:NONE"), File.ReadAllText(f));
        Assert.Equal(U(text), File.ReadAllBytes(e.Last(dir)!.Copy));
        // Minecraft changed something else since. Only the key goes back.
        File.WriteAllText(f, File.ReadAllText(f).Replace("end:1", "end:2"));
        e.Undo(e.Last(dir)!);
        Assert.Equal(text.Replace("end:1", "end:2"), File.ReadAllText(f));
        Assert.Null(e.Last(dir));
        Assert.Throws<IOException>(() => e.Change(dir, zoom with { Line = "key_key.zoom:key.keyboard.q" }, null));
        Assert.Empty(Directory.GetFiles(Path.Combine(s.Root, "backups")));
        Assert.Single(Directory.GetFiles(dir));
    }
    [Fact]
    public void Old_versions_keep_their_numbers()
    {
        var a = GameKeys.Parse("key_key.zoom:46:CONTROL")!;
        Assert.Equal("key_key.zoom:47:NONE", GameKeys.NewLine(a, "key.keyboard.v"));
        Assert.Equal("key_key.zoom:0:NONE", GameKeys.NewLine(a, null));
        Assert.Equal("key_key.zoom:-97", GameKeys.NewLine(GameKeys.Parse("key_key.zoom:46")!, "key.mouse.4"));
        Assert.Throws<IOException>(() => GameKeys.NewLine(a, "key.keyboard.f20"));
        Assert.Throws<IOException>(() => GameKeys.NewLine(GameKeys.Parse("key_key.a:key.keyboard.b")!, "key.keyboard.x\nfov:1"));
    }

    private static ModFile F(string id, int day, ReleaseChannel c = ReleaseChannel.Release) => new() { Source = ModSource.Modrinth, ProjectId = "P", VersionId = id, VersionName = id, FileName = id + ".jar", Channel = c, PublishedUtc = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc) };

    [Fact]
    public async Task Collects_the_notes_between_two_versions()
    {
        static string V(string id, int day, string type, string note) => $$$"""{"id":"{{{id}}}","project_id":"P","version_number":"{{{id}}}","version_type":"{{{type}}}","date_published":"2026-01-{{{day:00}}}T00:00:00Z","changelog":"{{{note}}}","files":[{"filename":"{{{id}}}.jar","primary":true,"hashes":{"sha512":"x"}}]}""";
        var web = new FakeWeb().Json("project/P/version", $"[{V("5", 5, "release", "later")},{V("4", 4, "release", "- New ore\\n- **Breaking**: back up your world")},{V("3b", 3, "beta", "beta")},{V("2", 2, "release", "fix")},{V("1", 1, "release", "first")}]");
        var u = new ModUpdate("x", "Mod", F("1", 1), F("4", 4));
        var n = await ModNotes.ReadAsync(new ModrinthSource(new HttpClient(web)), u, new MinecraftTarget("T", "d", "1.21.1", "Fabric", false), false, default);
        Assert.Equal(["4", "2"], n.Notes.Select(x => x.File.VersionId));
        Assert.Equal(new DocBlock(DocKind.Bullet, "New ore"), n.Notes[0].Text[0]);
        Assert.Contains("back up", ModNotes.Warning(n.Notes));
        Assert.Contains("1.21.1", web.Log.Single());
        Assert.Equal(["4", "3b", "2"], ModNotes.Between([F("4", 4), F("3b", 3, ReleaseChannel.Beta), F("2", 2), F("1", 1)], f => f, u, true).Select(f => f.VersionId));
    }
    [Fact]
    public void Ordinary_notes_raise_no_warning() => Assert.Null(ModNotes.Warning([new(F("1", 1), [new(DocKind.Bullet, "Fixed a crash when opening the backpack")])]));

    [Fact]
    public async Task One_feed_from_several_games()
    {
        static string N(string title, long date, string tags = "") => $$$"""{"title":"{{{title}}}","url":"https://steamstore-a.akamaihd.net/news/1","date":{{{date}}},"contents":"[b]Hi[/b] <script>x</script>"{{{tags}}}}""";
        static string W(params string[] n) => "{\"appnews\":{\"newsitems\":[" + string.Join(",", n) + "]}}";
        var web = new FakeWeb().Json("appid=10&", W(N("Winter sale", 1790000000), N("Patch 1.2", 1780000000), N("Old", 1000))).Json("appid=20&", W(N("Big news", 1785000000, ",\"tags\":[\"patchnotes\"]")));
        var done = 0;
        var f = await SteamNews.FeedAsync(new HttpClient(web), ["10", "20", "30", "10"], DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime, new Now(n => Interlocked.Exchange(ref done, Math.Max(done, n))), default);
        Assert.Equal([("10", "Winter sale", false), ("20", "Big news", true), ("10", "Patch 1.2", true)], f.Items.Select(x => (x.AppId, x.News.Title, x.News.Update)));
        Assert.Equal(["30"], f.Failed);
        Assert.NotNull(f.Why);
        Assert.Equal(3, done);
        Assert.Equal("Hi", f.Items[0].News.Text[0].Text.Trim());
    }
    private sealed class Now(Action<int> a) : IProgress<int> { public void Report(int v) => a(v); }
}
