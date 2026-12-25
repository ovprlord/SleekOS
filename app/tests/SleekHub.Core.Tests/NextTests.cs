using System.IO.Compression;
using System.Text.Json;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Tests;

public sealed class NextTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sleekhub-next").FullName;
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }
    private static readonly DateTime T0 = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Dictionary<string, IReadOnlySet<string>> None = [];

    private static (HuntState End, int Tries) Hunt(string[] mods, Func<IReadOnlyCollection<string>, bool> crashes, Dictionary<string, IReadOnlySet<string>>? needs = null)
    {
        var s = ModHunt.Start(mods, needs ?? None, T0);
        var n = 0;
        for (; s.End == HuntEnd.None; n++)
        {
            Assert.True(n < 30);
            var on = mods.Except(s.Off).ToList();
            // Nothing may be left on while something it needs is off.
            foreach (var m in on) if (needs?.GetValueOrDefault(m) is { } x) Assert.Empty(x.Except(on));
            s = ModHunt.Answer(s, !crashes(on), needs ?? None, T0);
        }
        return (s, n);
    }

    [Fact]
    public void Hunt_finds_every_possible_single_culprit()
    {
        foreach (var count in new[] { 1, 2, 3, 7, 40 })
        {
            var mods = Enumerable.Range(0, count).Select(i => $"m{i}.jar").ToArray();
            foreach (var bad in mods)
            {
                var (s, tries) = Hunt(mods, on => on.Contains(bad));
                Assert.Equal((HuntEnd.Found, bad), (s.End, Assert.Single(s.Suspects)));
                Assert.True(tries <= Math.Ceiling(Math.Log2(count)) + 1, $"{count} mods took {tries}");
            }
        }
    }

    [Fact]
    public void Hunt_finds_one_of_two_mods_that_clash_and_says_when_no_mod_is_to_blame()
    {
        var mods = Enumerable.Range(0, 16).Select(i => $"m{i}.jar").ToArray();
        for (var a = 0; a < 16; a++) for (var b = a + 1; b < 16; b++)
        {
            var (s, _) = Hunt(mods, on => on.Contains(mods[a]) && on.Contains(mods[b]));
            Assert.Equal(HuntEnd.Found, s.End);
            Assert.Contains(Assert.Single(s.Suspects), new[] { mods[a], mods[b] });
        }
        Assert.Equal(HuntEnd.Several, Hunt(mods, _ => true).End.End);
    }

    [Fact]
    public void Hunt_never_leaves_a_mod_without_what_it_needs()
    {
        var mods = Enumerable.Range(0, 12).Select(i => $"m{i}.jar").ToArray();
        var needs = new Dictionary<string, IReadOnlySet<string>> { ["m1.jar"] = new HashSet<string> { "m0.jar" }, ["m2.jar"] = new HashSet<string> { "m0.jar", "m1.jar" }, ["m5.jar"] = new HashSet<string> { "m4.jar" }, ["m6.jar"] = new HashSet<string> { "m7.jar" }, ["m7.jar"] = new HashSet<string> { "m6.jar" } };
        foreach (var bad in mods)
        {
            var (s, _) = Hunt(mods, on => on.Contains(bad), needs);
            Assert.Equal(HuntEnd.Found, s.End);
            Assert.Contains(bad, s.Suspects);
            if (bad == "m0.jar") Assert.Equal(["m0.jar", "m1.jar", "m2.jar"], s.Off.Order());
            if (bad == "m3.jar") Assert.Equal(["m3.jar"], s.Off);
            Assert.Equal(bad is "m6.jar" or "m7.jar" ? 2 : 1, s.Suspects.Count);
        }
    }

    [Fact]
    public void Hunt_puts_back_exactly_what_was_on()
    {
        string F(string n) { var p = Path.Combine(_dir, n); File.WriteAllText(p, n); return p; }
        foreach (var n in new[] { "a.jar", "b.jar", "c.jar.disabled", "d.jar" }) F(n);
        IReadOnlyList<MinecraftMod> Mods() => [.. Directory.GetFiles(_dir).Order().Select(f => new MinecraftMod(f, Path.GetFileName(f), null, f.EndsWith(".jar"), 1))];
        string[] on = ["a.jar", "b.jar", "d.jar"];
        ModHunt.Apply(Mods(), on, ["a.jar", "b.jar"]);
        Assert.Equal(["a.jar.disabled", "b.jar.disabled", "c.jar.disabled", "d.jar"], Mods().Select(m => m.FileName));
        ModHunt.Apply(Mods(), on, []);
        Assert.Equal(["a.jar", "b.jar", "c.jar.disabled", "d.jar"], Mods().Select(m => m.FileName));

        // A change that fails half way leaves nothing changed.
        F("d.jar.disabled");
        Assert.ThrowsAny<IOException>(() => ModHunt.Apply([.. Mods().Where(m => m.FileName != "d.jar.disabled")], on, on));
        Assert.Contains("a.jar", Mods().Select(m => m.FileName));
        Assert.Contains("b.jar", Mods().Select(m => m.FileName));
    }

    [Fact]
    public void Hunt_is_remembered_and_notices_new_crash_reports()
    {
        var db = new Database(Path.Combine(_dir, "t.db"));
        var s = ModHunt.Start(["a.jar", "b.jar", "c.jar"], None, T0);
        ModHunt.Save(db, _dir, s);
        var back = ModHunt.Load(db, _dir + Path.DirectorySeparatorChar)!;
        Assert.Equal(s.Off, back.Off);
        Assert.Equal(s.RoundUtc, back.RoundUtc);
        ModHunt.Save(db, _dir, null);
        Assert.Null(ModHunt.Load(db, _dir));

        var r = Directory.CreateDirectory(Path.Combine(_dir, "crash-reports")).FullName;
        File.WriteAllText(Path.Combine(r, "crash-1.txt"), "");
        File.SetLastWriteTimeUtc(Path.Combine(r, "crash-1.txt"), T0);
        Assert.Null(ModHunt.CrashSince(_dir, T0.AddMinutes(1)));
        Assert.NotNull(ModHunt.CrashSince(_dir, T0.AddMinutes(-1)));
    }

    [Fact]
    public void Needs_ties_a_mod_to_the_file_that_provides_what_it_needs()
    {
        MinecraftMod Jar(string file, string json) { var p = Path.Combine(_dir, file); using (var z = ZipFile.Open(p, ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry("fabric.mod.json").Open())) w.Write(json); return new(p, file, null, file.EndsWith(".jar"), 1); }
        var n = ModCheck.Needs([Jar("lib.jar.disabled", """{"id":"lib"}"""), Jar("app.jar", """{"id":"app","depends":{"lib":"*","minecraft":"*","fabric-events-v0":"*"}}"""), Jar("fapi.jar", """{"id":"fabric-api"}""")]);
        Assert.Equal(["fapi.jar", "lib.jar"], n["app.jar"].Order());
        Assert.Empty(n["lib.jar"]);
    }

    private PrismInstance Instance(string? loader = "Fabric", string? loaderVersion = "0.16.9")
    {
        var d = Directory.CreateDirectory(Path.Combine(_dir, "inst")).FullName;
        var g = Directory.CreateDirectory(Path.Combine(d, "minecraft")).FullName;
        foreach (var (f, t) in new[] { ("mods/known.jar", "known"), ("mods/own.jar", "own"), ("mods/off.jar.disabled", "off"), ("config/a/b.json", "{}"), ("resourcepacks/Faithful.zip", "pack"), ("resourcepacks/Mine/pack.mcmeta", "{}"), ("options.txt", "fov:1"), ("servers.dat", "s"), ("saves/World/level.dat", "w"), ("logs/latest.log", "secret") })
        {
            var p = Path.Combine(g, f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, t);
        }
        return new PrismInstance { Id = "inst", Name = "Inst", Dir = d, MinecraftVersion = "1.21.1", Loader = loader, LoaderVersion = loaderVersion };
    }

    [Fact]
    public void Export_names_modrinth_mods_and_packs_only_what_was_asked_for()
    {
        var x = Instance();
        var known = new KnownFile(Path.Combine(x.GameDir, "mods/known.jar"), new ModFile { Source = ModSource.Modrinth, ProjectId = "p", VersionId = "v", VersionName = "1", FileName = "known.jar", Url = "https://cdn.modrinth.com/data/p/known.jar" });
        File.WriteAllText(Path.Combine(_dir, "out.mrpack.part"), "left by a stopped export");
        var r = PackExport.Write(Path.Combine(_dir, "out.mrpack"), "My pack", "1.2", x, [known], PackParts.ModSettings | PackParts.ResourcePacks);
        Assert.Equal(1, r.Linked);
        Assert.Equal(["own.jar", "Faithful.zip"], r.Included);
        using var z = ZipFile.OpenRead(r.Path);
        Assert.Equal(["modrinth.index.json", "overrides/config/a/b.json", "overrides/mods/own.jar", "overrides/resourcepacks/Faithful.zip", "overrides/resourcepacks/Mine/pack.mcmeta"], z.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using var j = JsonDocument.Parse(z.GetEntry("modrinth.index.json")!.Open());
        var root = j.RootElement;
        Assert.Equal((1, "minecraft", "My pack", "1.2"), (root.GetProperty("formatVersion").GetInt32(), root.GetProperty("game").GetString(), root.GetProperty("name").GetString(), root.GetProperty("versionId").GetString()));
        Assert.Equal("0.16.9", root.GetProperty("dependencies").GetProperty("fabric-loader").GetString());
        var f = root.GetProperty("files")[0];
        Assert.Equal(("mods/known.jar", 5), (f.GetProperty("path").GetString(), f.GetProperty("fileSize").GetInt32()));
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData("known"u8)), f.GetProperty("hashes").GetProperty("sha1").GetString());
        Assert.Equal(128, f.GetProperty("hashes").GetProperty("sha512").GetString()!.Length);
    }

    [Fact]
    public void Export_refuses_a_pack_nobody_could_import_and_leaves_nothing_behind()
    {
        var x = Instance(loaderVersion: null);
        Assert.Throws<IOException>(() => PackExport.Write(Path.Combine(_dir, "no.mrpack"), "a", "1", x, [], PackParts.None));
        Assert.Empty(Directory.GetFiles(_dir, "no.mrpack*"));
        // A link to anywhere but the known sites is not passed on; the file is packed instead.
        var evil = new KnownFile(Path.Combine(x.GameDir, "mods/known.jar"), new ModFile { Source = ModSource.Modrinth, ProjectId = "p", VersionId = "v", VersionName = "1", FileName = "known.jar", Url = "https://example.com/known.jar" });
        Assert.Equal(0, PackExport.Write(Path.Combine(_dir, "ok.mrpack"), "a", "1", x with { LoaderVersion = "1" }, [evil], PackParts.None).Linked);
    }

    [Fact]
    public void Free_games_reads_epic_offers()
    {
        const string json = """
        {"data":{"Catalog":{"searchStore":{"elements":[
          {"title":"Now Free","id":"a1","description":"A game.","productSlug":null,"keyImages":[{"type":"Thumbnail","url":"https://cdn1.epicgames.com/t.jpg"},{"type":"OfferImageWide","url":"https://cdn1.epicgames.com/w.jpg"}],"catalogNs":{"mappings":[{"pageSlug":"now-free-1","pageType":"productHome"}]},"offerMappings":[],
           "promotions":{"promotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-24T16:00:00.000Z","endDate":"2026-12-26T16:00:00.000Z","discountSetting":{"discountType":"PERCENTAGE","discountPercentage":0}}]}],"upcomingPromotionalOffers":[]}},
          {"title":"Soon","id":"b2","productSlug":"soon/home","keyImages":[],"catalogNs":{"mappings":null},"offerMappings":null,
           "promotions":{"promotionalOffers":[],"upcomingPromotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-26T16:00:00.000Z","endDate":"2027-01-02T16:00:00.000Z","discountSetting":{"discountPercentage":0}}]}]}},
          {"title":"Only cheaper","id":"c3","promotions":{"promotionalOffers":[{"promotionalOffers":[{"startDate":"2026-12-24T16:00:00.000Z","endDate":"2026-12-26T16:00:00.000Z","discountSetting":{"discountPercentage":40}}]}],"upcomingPromotionalOffers":[]}},
          {"title":"No offer","id":"d4","promotions":null}]}}}}
        """;
        using var d = JsonDocument.Parse(json);
        var g = FreeGames.Epic(d.RootElement);
        Assert.Equal(["Now Free", "Soon"], g.Select(x => x.Title));
        Assert.Equal(("https://store.epicgames.com/p/now-free-1", "https://cdn1.epicgames.com/w.jpg", "A game."), (g[0].Url, g[0].Picture, g[0].About));
        Assert.Equal("https://store.epicgames.com/p/soon", g[1].Url);
        Assert.True(g[0].Now(T0));
        Assert.False(g[1].Now(T0));
        Assert.False(g[0].Now(T0.AddDays(3)));

        var (fresh, ending) = FreeGames.ToMention(g, new HashSet<string>(), new HashSet<string>(), T0);
        Assert.Equal("Now Free", Assert.Single(fresh).Title);
        Assert.Empty(ending);
        var told = new HashSet<string> { g[0].Id };
        Assert.Empty(FreeGames.ToMention(g, told, new HashSet<string>(), T0).Ending); // 28 hours left
        Assert.Single(FreeGames.ToMention(g, told, new HashSet<string>(), T0.AddHours(6)).Ending);
        Assert.Empty(FreeGames.ToMention(g, told, told, T0.AddHours(6)).Ending);
    }

    [Fact]
    public void Free_games_reads_only_full_discounts_from_steam()
    {
        const string html = """
        <a href="https://store.steampowered.com/app/10/A/?snr=1" data-ds-appid="10" class="search_result_row ds_collapse_flag"><div><img src="https://shared.akamai.steamstatic.com/10.jpg?t=1&amp;x=2" ></div><span class="title">Tom &amp; Co</span><div class="search_discount_block" data-price-final="0" data-discount="100"></div></a>
        <a href="x" data-ds-appid="20" class="search_result_row"><span class="title">Half off</span><div data-discount="50"></div></a>
        """;
        var g = Assert.Single(FreeGames.Steam(html));
        Assert.Equal(("Tom & Co", "https://store.steampowered.com/app/10/", "https://shared.akamai.steamstatic.com/10.jpg?t=1&x=2"), (g.Title, g.Url, g.Picture));
        Assert.Empty(FreeGames.Steam("<!-- List Items --><!-- End List Items -->"));
    }

    [Fact]
    public void Controller_presses_once_repeats_directions_and_waits_after_a_game()
    {
        var p = new SleekHub.Core.Input.PadKeys();
        SleekHub.Core.Input.PadState S(int b = 0, int x = 0, int y = 0, int lt = 0) => new((ushort)b, (byte)lt, 0, (short)x, (short)y, 0);
        Assert.Empty(p.Read(S(0x1000), 0)); // still held from before
        Assert.Empty(p.Read(S(), 30));
        Assert.Equal([SleekHub.Core.Input.PadKey.Accept], p.Read(S(0x1000), 60));
        Assert.Empty(p.Read(S(0x1000), 5000));
        Assert.Equal([SleekHub.Core.Input.PadKey.Right], p.Read(S(0, 30000, 17000), 5100));
        Assert.Empty(p.Read(S(0, 30000), 5400));
        Assert.Equal([SleekHub.Core.Input.PadKey.Right], p.Read(S(0, 30000), 5530));
        Assert.Empty(p.Read(S(0, 30000), 5600));
        Assert.Equal([SleekHub.Core.Input.PadKey.Right], p.Read(S(0, 30000), 5650));
        Assert.Empty(p.Read(S(0, 8000, 8000), 5700)); // a worn stick that never rests at zero
        Assert.Equal([SleekHub.Core.Input.PadKey.Down], p.Read(S(0, 0, -32768), 5800));
        Assert.Equal([SleekHub.Core.Input.PadKey.PageBack], p.Read(S(lt: 255), 5900));
        p.Reset();
        Assert.Empty(p.Read(S(0x2000), 6000));
    }
}
