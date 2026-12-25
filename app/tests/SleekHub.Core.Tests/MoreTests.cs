using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;

namespace SleekHub.Core.Tests;

public class MoreTests
{
    private static string Flat(IEnumerable<DocBlock> d) => string.Join("|", d.Select(b => $"{b.Kind.ToString()[0]}:{b.Text}"));

    [Fact]
    public void Project_pages_become_plain_text()
    {
        var md = "# Sodium\n[![badge](https://x.y/z.png)](https://x.y)\nFast **and** _light_ `rendering`,\nsee [the wiki](https://a.b/c_(d)).\n\n- one\n* two &amp; three\n\n```\nkeep **this** <b>\n```\n<details><summary>More</summary>hidden<br>line</details>\n<script>alert(1)</script>\n\n| A | B |\n|---|:-:|\n| 1 | snake_case_name |\n\nTitle\n-----\n> 2 * 3 * 4";
        Assert.Equal("H:Sodium|P:Fast and light rendering, see the wiki.|B:one|B:two & three|C:keep **this** <b>|P:More|P:hidden\nline|P:A · B|P:1 · snake_case_name|H:Title|P:2 * 3 * 4", Flat(RichDoc.Parse(md)));
        Assert.Equal("H:About|P:Line one two|B:a|B:b < c", Flat(RichDoc.Parse("<h2>About</h2>\n<p>Line one\ntwo <img src=x></p><ul><li>a</li>\n<li>b &lt; c</li></ul>", true)));
        Assert.Empty(RichDoc.Parse(null));
    }

    [Fact]
    public void Steam_announcements_are_read()
    {
        using var d = JsonDocument.Parse("""{"appnews":{"appid":1,"newsitems":[{"title":"Patch 1.2 &amp; more","url":"https://store.steampowered.com/news/1","date":1700000000,"contents":"[h1]Fixes[/h1][list][*]No more [b]crash[/b][/*][*][url=https://x.y]Maps[/url][/list][img]{STEAM_CLAN_IMAGE}/1/a.png[/img]First\nSecond"},{"title":"Bad link","url":"javascript:x","date":1,"contents":""}]}}""");
        var n = SteamNews.Parse(d.RootElement);
        Assert.Equal("Patch 1.2 & more", n[0].Title);
        Assert.Equal("H:Fixes|B:No more crash|B:Maps|P:First|P:Second", Flat(n[0].Text));
        Assert.Equal("", n[1].Url);
    }

    private static byte[] Png(int w, int h) => [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, (byte)(w >> 8), (byte)w, 0, 0, (byte)(h >> 8), (byte)h];
    private static void Zip(string file, params (string Name, byte[] Data)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var z = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (n, d) in entries) { using var s = z.CreateEntry(n).Open(); s.Write(d); }
    }
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void Icons_are_found_inside_mods_and_packs()
    {
        using var s = new Sandbox();
        var g = Path.Combine(s.Root, "mc");
        Zip(Path.Combine(g, "mods", "a.jar"), ("fabric.mod.json", B("""{"id":"a","name":"A","icon":"./assets/a/icon.png"}""")), ("assets/a/icon.png", Png(64, 64)));
        Zip(Path.Combine(g, "mods", "b.jar.disabled"), ("fabric.mod.json", B("""{"id":"b","name":"B","icon":{"16":"s.png","128":"l.png"}}""")), ("s.png", Png(16, 16)), ("l.png", Png(128, 128)));
        Zip(Path.Combine(g, "mods", "c.jar"), ("META-INF/mods.toml", B("logoFile=\"logo.png\" #x\n[[mods]]\nmodId=\"c\"\ndisplayName=\"C\"")), ("logo.png", Png(512, 128)));
        Zip(Path.Combine(g, "mods", "d.jar"), ("fabric.mod.json", B("""{"id":"d","name":"D","icon":"gone.png"}""")));
        var m = PrismService.ReadGameDir(g).Mods;
        Assert.Equal(["assets/a/icon.png", "l.png", "logo.png", null], m.Select(x => x.IconEntry));
        Assert.Equal([false, false, true, false], m.Select(x => x.WideIcon));
        Assert.EndsWith("a.jar!/assets/a/icon.png", m[0].Icon);
        Zip(Path.Combine(g, "resourcepacks", "P.zip"), ("pack.mcmeta", B("""{"pack":{"description":"hi"}}""")), ("pack.png", Png(64, 64)));
        Directory.CreateDirectory(Path.Combine(g, "resourcepacks", "Folder")); File.WriteAllBytes(Path.Combine(g, "resourcepacks", "Folder", "pack.png"), Png(1, 1));
        var p = Packs.Read(Path.Combine(g, "resourcepacks"));
        Assert.Equal(Path.Combine(g, "resourcepacks", "Folder", "pack.png"), p[0].Icon);
        Assert.EndsWith("P.zip!/pack.png", p[1].Icon);
        Assert.Equal("hi", p[1].Description);
    }

    [Fact]
    public void Copying_between_installations_never_overwrites()
    {
        using var s = new Sandbox();
        string P(params string[] x) => Path.Combine([s.Root, .. x]);
        byte[] Mod(string id) => B($$"""{"id":"{{id}}","name":"{{id}}"}""");
        Zip(P("a", "mods", "x-1.jar"), ("fabric.mod.json", Mod("X"))); Zip(P("a", "mods", "y-1.jar"), ("fabric.mod.json", Mod("Y"))); Zip(P("a", "mods", "z-1.jar.disabled"), ("fabric.mod.json", Mod("Z")));
        Zip(P("b", "mods", "x-2.jar"), ("fabric.mod.json", Mod("X"))); Zip(P("b", "mods", "z-1.jar"), ("fabric.mod.json", Mod("Z")));
        s.File("filename = 'y-1.jar'", "a", "mods", ".index", "y.pw.toml");
        s.File("new", "a", "config", "sub", "one.json"); s.File("theirs", "a", "config", "two.json"); s.File("mine", "b", "config", "two.json");
        s.File("A", "a", "options.txt"); s.File("B", "b", "options.txt"); s.File("same", "a", "servers.dat"); s.File("same", "b", "servers.dat");
        s.File("x", "a", "resourcepacks", "Pack", "pack.mcmeta");
        var a = new MinecraftTarget("A", P("a"), "1.21.1", "Fabric", true); var b = new MinecraftTarget("B", P("b"), "1.21.1", "Fabric", true);
        var plan = InstanceCopy.Plan(a, b);
        Assert.Equal(["y-1.jar", "one.json", "Pack", "options.txt"], plan.Select(i => Path.GetFileName(i.To)));
        Assert.Empty(InstanceCopy.Run(plan, b));
        Assert.True(File.Exists(P("b", "mods", "y-1.jar")) && File.Exists(P("b", "mods", ".index", "y.pw.toml")) && File.Exists(P("b", "resourcepacks", "Pack", "pack.mcmeta")));
        Assert.Equal("mine", File.ReadAllText(P("b", "config", "two.json")));
        Assert.Equal("A", File.ReadAllText(P("b", "options.txt")));
        Assert.Equal("B", File.ReadAllText(Directory.GetFiles(P("b"), "options before *.txt").Single()));
        Assert.DoesNotContain(InstanceCopy.Plan(a, b with { MinecraftVersion = "1.20.1" }), i => i.Part == CopyPart.Mods);
        Assert.Empty(InstanceCopy.Plan(a, a));
    }

    [Fact]
    public async Task A_new_instance_reads_back_like_one_of_Prisms_own()
    {
        using var s = new Sandbox();
        var web = new FakeWeb()
            .Json("net.minecraft/index.json", """{"versions":[{"version":"1.21.1","type":"release","releaseTime":"2024-08-08T00:00:00+00:00"},{"version":"1.21.4","type":"release","releaseTime":"2024-12-03T00:00:00+00:00"},{"version":"25w01a","type":"snapshot","releaseTime":"2025-01-01T00:00:00+00:00"}]}""")
            .Json("net.fabricmc.intermediary/index.json", """{"versions":[{"version":"1.21.1"},{"version":"1.21.4"}]}""")
            .Json("net.fabricmc.fabric-loader/index.json", """{"versions":[{"version":"0.17.0","releaseTime":"2025-06-01T00:00:00+00:00","requires":[{"uid":"net.fabricmc.intermediary"}]},{"version":"0.16.9","recommended":true,"releaseTime":"2024-11-01T00:00:00+00:00"}]}""")
            .Json("org.quiltmc.quilt-loader/index.json", """{"versions":[{"version":"0.28.0-beta.1","releaseTime":"2025-06-01T00:00:00+00:00"},{"version":"0.27.0","releaseTime":"2024-11-01T00:00:00+00:00"}]}""")
            .Json("net.neoforged/index.json", """{"versions":[{"version":"21.1.80","releaseTime":"2024-11-01T00:00:00+00:00","requires":[{"uid":"net.minecraft","equals":"1.21.1"}]},{"version":"21.4.1","releaseTime":"2024-12-04T00:00:00+00:00","requires":[{"uid":"net.minecraft","equals":"1.21.4"}]}]}""")
            .Json("net.minecraftforge/index.json", """{"versions":[{"version":"47.2.0","requires":[{"uid":"net.minecraft","equals":"1.20.1"}]}]}""");
        var make = new PrismCreate(new HttpClient(web));
        Assert.Equal(["1.21.4", "1.21.1"], await make.VersionsAsync(default));
        var l = await make.LoadersAsync("1.21.1", default);
        Assert.Equal(["Fabric 0.16.9", "NeoForge 21.1.80", "Quilt 0.27.0"], l.Select(x => $"{x.Name} {x.Version}"));
        Assert.Equal("Fabric", Assert.Single(await make.LoadersAsync("1.21.1", default, "fabric")).Name);
        Assert.Empty(await make.LoadersAsync("1.2.5", default));
        var prism = new PrismInstall(PrismFlavor.Prism, "x.exe", s.Root, Path.Combine(s.Root, "instances"), Path.Combine(s.Root, "icons"));
        var id = PrismCreate.Create(prism, "My: Pack?", "1.21.1", l[0]);
        Assert.Equal("My- Pack- 2", PrismCreate.Create(prism, "My: Pack?", "1.21.1", null));
        var i = PrismService.ReadInstances(prism).Single(x => x.Id == id);
        Assert.Equal(("My: Pack?", "1.21.1", "Fabric", "0.16.9"), (i.Name, i.MinecraftVersion, i.Loader, i.LoaderVersion));
        Assert.EndsWith("minecraft", i.GameDir);
        Assert.Throws<ArgumentException>(() => PrismCreate.Create(prism, "  ", "1.21.1", null));
        Assert.Equal(2, Directory.GetDirectories(prism.InstancesDir).Length);
        Assert.StartsWith("Modpack con", PrismCreate.Create(prism, "con", "1.21.1", null));
    }

    [Fact]
    public async Task Missing_mods_are_added_with_their_own_needs()
    {
        string V(string id, string deps = "[]") => $$$"""[{"id":"v-{{{id}}}","project_id":"{{{id}}}","version_number":"1","version_type":"release","date_published":"2025-01-01T00:00:00Z","dependencies":{{{deps}}},"files":[{"filename":"{{{id}}}.jar","primary":true,"url":"https://cdn.modrinth.com/{{{id}}}.jar","hashes":{"sha512":"x"}}]}]""";
        var web = new FakeWeb().Json("projects?ids=", """[{"id":"lib","title":"Library","slug":"lib"},{"id":"api","title":"Fabric API","slug":"api"}]""").Json("project/lib/version", V("lib", """[{"project_id":"deep","dependency_type":"required"}]""")).Json("projects?ids=[\"deep\"]", """[{"id":"deep","title":"Deep","slug":"deep"}]""").Json("project/deep/version", V("deep"));
        var http = new HttpClient(web);
        var mm = new ModManager([new ModrinthSource(http), new CurseForgeSource(http, () => null)], http, "x", new NullLog());
        ModFile F(string id, params string[] needs) => new() { Source = ModSource.Modrinth, ProjectId = id, VersionId = id, VersionName = "1", FileName = id, Requires = [.. needs.Select(n => new ModDependency(n, null))] };
        var t = new MinecraftTarget("T", "/x", "1.21.1", "Fabric", false);
        // Fabric API is there from the other site, so only its name gives it away. A mod that is off needs nothing.
        var plan = await mm.PlanMissingAsync(t, [new("/m/a.jar", F("a", "lib", "api")), new("/m/b.jar.disabled", F("b", "never"))], ["A", "fabric api"], false, default);
        Assert.Equal(["Library", "Deep"], plan.Steps.Select(x => x.Project.Title));
        Assert.Empty(plan.Problems);
        // A file the sites do not know still says which id it needs; a project that merely looks alike is not taken.
        web.Json("projects?ids=[\"some_thing", """[{"id":"T1","title":"Thing","slug":"some-thing"},{"id":"T2","title":"Other","slug":"other"}]""").Json("project/T1/version", V("T1"));
        Assert.Equal(["Thing"], (await mm.PlanMissingAsync(t, [], [], false, default, ["some_thing"])).Steps.Select(x => x.Project.Title));
    }

    [Fact]
    public async Task Sorting_subjects_and_details_reach_both_sites()
    {
        var web = new FakeWeb().Json("search?", """{"hits":[]}""").Json("mods/search", """{"data":[]}""").Json("v1/categories", """{"data":[{"id":406,"name":"World Gen"}]}""")
            .Json("v2/project/p", """{"id":"p","title":"P","slug":"p","body":"# Hi","categories":["utility"],"issues_url":"https://i.x","source_url":"file:///c:/","gallery":[{"url":"https://cdn.modrinth.com/a.webp","title":"One","ordering":1},{"url":"https://evil.example/b.png"}]}""");
        var http = new HttpClient(web);
        var gen = ModCategories.For(ContentKind.Mod).Single(c => c.Modrinth == "worldgen");
        var (mr, cf) = (new ModrinthSource(http), new CurseForgeSource(http, () => "key"));
        await mr.SearchAsync("", ContentKind.Mod, null, 0, default, ModSort.Newest, gen);
        await cf.SearchAsync("", ContentKind.Mod, null, 0, default, ModSort.Updated, gen);
        Assert.Contains(web.Log, l => l.Contains("index=newest") && l.Contains("categories:worldgen"));
        Assert.Contains(web.Log, l => l.Contains("sortField=3") && l.Contains("categoryId=406"));
        var n = web.Log.Count;
        Assert.Empty(await cf.SearchAsync("", ContentKind.Mod, null, 0, default, ModSort.Best, ModCategories.For(ContentKind.Mod).Single(c => c.Modrinth == "social")));
        Assert.Equal(n, web.Log.Count);
        var d = await mr.DetailsAsync("p", default);
        Assert.Equal("One", Assert.Single(d.Pictures).Caption);
        Assert.Equal("Report a problem", Assert.Single(d.Links).Name);
    }

    [Fact]
    public void Saves_are_suggested_backed_up_and_put_back()
    {
        using var s = new Sandbox();
        var db = new Database(Path.Combine(s.Root, "d.db"));
        var id = new GameStore(db).AddManual("Night Harbor", new LaunchSpec(LaunchKind.Executable, "x.exe"), null, []);
        var saves = new GameSaves(db, s.Paths, Path.Combine(s.Root, "b"), new NullLog());
        var file = s.File("one", "Users", "me", "AppData", "LocalLow", "Studio", "Night Harbor", "Saves", "slot1.sav");
        s.File("x", "steam", "userdata", "7", "440", "remote", "a.sav");
        var g = new Game { Id = id, DetectedTitle = "Night Harbor", Platform = GamePlatform.Steam, PlatformId = "440" };
        Assert.Equal([Path.Combine(s.Root, "steam", "userdata", "7", "440", "remote"), Path.GetDirectoryName(file)!], saves.Suggest(g, Path.Combine(s.Root, "steam")));
        var docs = Directory.CreateDirectory(Path.Combine(s.Paths.UserProfile, "Documents")).FullName;
        foreach (var bad in new[] { docs, s.Paths.LocalAppData, s.Paths.UserProfile, s.Paths.WindowsDir, Path.Combine(s.Root, "nope") }) Assert.NotNull(saves.Problem(bad));

        Assert.Throws<IOException>(() => saves.Create(id, false));
        saves.SetFolder(id, new SaveFolder(Path.GetDirectoryName(file)!, true));
        Assert.True(saves.Folder(id)!.Automatic);
        var first = saves.Create(id, false)!;
        Assert.Null(saves.Create(id, true, DateTime.UtcNow.AddMinutes(5)));
        File.WriteAllText(file, "two");
        var aside = saves.Restore(id, first)!;
        Assert.Equal("one", File.ReadAllText(file));
        Assert.Equal("two", File.ReadAllText(Path.Combine(aside, "slot1.sav")));
        Assert.Equal(2, saves.List(id).Count); // what was there before is a backup as well
        for (var i = 0; i < GameSaves.KeepAutomatic + 2; i++) saves.Create(id, true);
        Assert.Equal((GameSaves.KeepAutomatic, 2), (saves.List(id).Count(b => b.Automatic), saves.List(id).Count(b => !b.Automatic)));
        // Another folder starts empty, and going back finds the old ones again.
        saves.SetFolder(id, new SaveFolder(Path.GetDirectoryName(s.File("x", "Users", "me", "Saved Games", "NH", "a.sav"))!, false));
        Assert.Empty(saves.List(id));
        saves.SetFolder(id, new SaveFolder(Path.GetDirectoryName(file)!, false));
        Assert.NotEmpty(saves.List(id));
    }

    [Fact]
    public void Captures_are_matched_by_title()
    {
        using var s = new Sandbox();
        s.File("x", "Users", "me", "Videos", "Captures", "Rally Unlimited 2026-03-01 20-15-33.png");
        s.File("x", "Users", "me", "Videos", "Captures", "Rally Unlimited 2 3_1_2026 8_15_33 PM.png");
        s.File("x", "Users", "me", "Videos", "Rally Unlimited", "clip.mp4"); s.File("x", "Users", "me", "Videos", "Rally Unlimited", "shot.jpg");
        s.File("x", "steam", "userdata", "7", "760", "remote", "55", "screenshots", "1.jpg"); s.File("x", "steam", "userdata", "7", "760", "remote", "55", "screenshots", "thumbnails", "1.jpg");
        var g = new Game { DetectedTitle = "Rally Unlimited", Platform = GamePlatform.Steam, PlatformId = "55" };
        Assert.Equal(["1.jpg", "Rally Unlimited 2026-03-01 20-15-33.png", "shot.jpg"], Captures.Find(g, s.Paths, Path.Combine(s.Root, "steam")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
    }
}
