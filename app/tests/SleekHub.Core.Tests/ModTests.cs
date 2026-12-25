using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Tests;

/// <summary>Stands in for both sites. Anything not registered is a 404, so a test cannot reach the network by accident.</summary>
public sealed class FakeWeb : HttpMessageHandler
{
    public Dictionary<string, Func<HttpRequestMessage, string, HttpResponseMessage>> Routes = [];
    public List<string> Log = [];
    public FakeWeb Json(string contains, string body) { Routes[contains] = (_, _) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }; return this; }
    public FakeWeb File(string url, byte[] body) { Routes[url] = (_, _) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }; return this; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
    {
        var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
        var url = Uri.UnescapeDataString(r.RequestUri!.ToString());
        Log.Add($"{r.Method} {url} {body}");
        var hit = Routes.Where(k => url.Contains(k.Key)).OrderByDescending(k => k.Key.Length).FirstOrDefault();
        var res = hit.Value?.Invoke(r, body) ?? new HttpResponseMessage(HttpStatusCode.NotFound);
        res.RequestMessage = r;
        return res;
    }
}

public class ModTests
{
    private static string Sha512(byte[] b) => Convert.ToHexStringLower(SHA512.HashData(b));
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    private static string Version(string id, string project, string file, byte[] content, string date, string deps = "[]", string type = "release") =>
        $$$"""{"id":"{{{id}}}","project_id":"{{{project}}}","version_number":"{{{id}}}","version_type":"{{{type}}}","date_published":"{{{date}}}","game_versions":["1.21.1"],"loaders":["fabric"],"dependencies":{{{deps}}},"files":[{"filename":"{{{file}}}","primary":true,"size":5,"url":"https://cdn.modrinth.com/data/{{{project}}}/{{{file}}}","hashes":{"sha512":"{{{Sha512(content)}}}","sha1":"x"}}]}""";

    private static (Sandbox, FakeWeb, ModManager, MinecraftTarget) Setup()
    {
        var s = new Sandbox();
        var web = new FakeWeb();
        var http = new HttpClient(web);
        var mm = new ModManager([new ModrinthSource(http), new CurseForgeSource(http, () => "key")], http, Path.Combine(s.Root, "backup"), new NullLog());
        return (s, web, mm, new MinecraftTarget("Inst", s.Dir("inst", "minecraft"), "1.21.1", "Fabric", true));
    }

    private static ModProject P(string id, string title) => new(ModSource.Modrinth, id, title.ToLowerInvariant(), title, "", null, null, 0, null, "https://modrinth.com/mod/x");

    [Theory]
    [InlineData("", 1540447798u)] [InlineData("a", 626045324u)] [InlineData("hello world\r\nfoo", 1776490315u)] [InlineData("0123456789abcdef", 3500483126u)]
    public void Curseforge_fingerprint_matches_reference(string text, uint expected) => Assert.Equal(expected, CurseForgeSource.Fingerprint(B(text)));

    [Fact]
    public async Task Installs_with_missing_dependencies_and_writes_prism_index()
    {
        var (s, web, mm, t) = Setup(); using var _ = s;
        web.Json("project/SOD/version", $"[{Version("s1", "SOD", "sodium.jar", B("sodium"), "2026-01-01T00:00:00Z", """[{"dependency_type":"required","project_id":"API"},{"dependency_type":"optional","project_id":"OPT"}]""")}]")
           .Json("project/API/version", $"[{Version("a2", "API", "api-beta.jar", B("beta"), "2026-02-01T00:00:00Z", type: "beta")},{Version("a1", "API", "api.jar", B("api"), "2026-01-01T00:00:00Z")}]")
           .Json("v2/projects?ids", """[{"id":"API","slug":"fabric-api","title":"Fabric API"}]""")
           .File("SOD/sodium.jar", B("sodium")).File("API/api.jar", B("api"));

        var plan = await mm.PlanAsync(P("SOD", "Sodium"), ContentKind.Mod, t, [], false, default);
        Assert.Equal([("Sodium", false), ("Fabric API", true)], plan.Steps.Select(x => (x.Project.Title, x.IsDependency)));
        Assert.Equal("a1", plan.Steps[1].File.VersionId); // release preferred over newer beta
        Assert.Empty(plan.Problems);
        Assert.Contains("loaders=[\"fabric\"]", web.Log[0]);

        await mm.InstallAsync(plan, t, null, default);
        Assert.Equal("sodium", File.ReadAllText(Path.Combine(t.GameDir, "mods", "sodium.jar")));
        var toml = File.ReadAllText(Path.Combine(t.GameDir, "mods", ".index", "sodium.pw.toml"));
        Assert.Contains("filename = 'sodium.jar'", toml);
        Assert.Contains("[update.modrinth]\nmod-id = 'SOD'\nversion = 's1'", toml);
        Assert.Empty(Directory.GetFiles(Path.Combine(t.GameDir, "mods"), "*.part"));
    }

    [Fact]
    public async Task A_tampered_download_never_reaches_the_mods_folder()
    {
        var (s, web, mm, t) = Setup(); using var _ = s;
        web.Json("project/SOD/version", $"[{Version("s1", "SOD", "sodium.jar", B("sodium"), "2026-01-01T00:00:00Z")}]").File("SOD/sodium.jar", B("malware"));
        var plan = await mm.PlanAsync(P("SOD", "Sodium"), ContentKind.Mod, t, [], false, default);
        var e = await Assert.ThrowsAsync<ModException>(() => mm.InstallAsync(plan, t, null, default));
        Assert.Contains("checksum", e.Message);
        Assert.Empty(Directory.GetFiles(Path.Combine(t.GameDir, "mods")));
    }

    [Theory]
    [InlineData("https://cdn.modrinth.com/a.jar", true)] [InlineData("https://edge.forgecdn.net/files/1/a.jar", true)] [InlineData("http://cdn.modrinth.com/a.jar", false)]
    [InlineData("https://cdn.modrinth.com.evil.net/a.jar", false)] [InlineData("https://cdn.modrinth.com:8443/a.jar", false)] [InlineData("https://evil@cdn.modrinth.com.x/a", false)] [InlineData("file:///etc/passwd", false)] [InlineData(null, false)]
    public void Only_the_sites_own_servers_are_used(string? url, bool ok) => Assert.Equal(ok, ModManager.IsAllowedUrl(url));

    [Theory] [InlineData("..\\..\\evil.exe")] [InlineData("a.exe")] [InlineData(".hidden.jar")] [InlineData("a:b.jar")] [InlineData("")] [InlineData("x.jar.exe")]
    public void Bad_file_names_are_refused(string n) => Assert.Throws<ModException>(() => ModManager.SafeName(n, ContentKind.Mod));
    [Fact] public void Paths_in_names_are_dropped() => Assert.Equal("evil.jar", ModManager.SafeName("../../evil.jar", ContentKind.Mod));

    [Fact]
    public async Task Updates_keep_the_old_version_and_roll_back()
    {
        var (s, web, mm, t) = Setup(); using var _ = s;
        var old = s.File("old", "inst", "minecraft", "mods", "sodium-1.jar");
        var off = s.File("oldlith", "inst", "minecraft", "mods", "lithium-1.jar.disabled");
        var custom = s.File("mine", "inst", "minecraft", "mods", "custom.jar");
        PrismIndex.Write(Path.GetDirectoryName(old)!, "sodium", "Sodium", new ModFile { Source = ModSource.Modrinth, ProjectId = "SOD", VersionId = "s1", VersionName = "1", FileName = "sodium-1.jar" }, "sodium-1.jar");
        web.Json("version_files", $$"""{"{{Sha512(B("old"))}}":{{Version("s1", "SOD", "sodium-1.jar", B("old"), "2026-01-01T00:00:00Z")}},"{{Sha512(B("oldlith"))}}":{{Version("l1", "LIT", "lithium-1.jar", B("oldlith"), "2026-01-01T00:00:00Z")}}}""")
           .Json("version_files/update", $$"""{"{{Sha512(B("old"))}}":{{Version("s2", "SOD", "sodium-2.jar", B("new"), "2026-03-01T00:00:00Z")}},"{{Sha512(B("oldlith"))}}":{{Version("l2", "LIT", "lithium-2.jar", B("newlith"), "2026-03-01T00:00:00Z")}}}""")
           .Json("v2/projects?ids", """[{"id":"SOD","slug":"sodium","title":"Sodium"},{"id":"LIT","slug":"lithium","title":"Lithium"}]""")
           .Json("fingerprints/432", """{"data":{"exactMatches":[]}}""")
           .File("sodium-2.jar", B("new")).File("lithium-2.jar", B("newlith"));

        var inv = await mm.IdentifyAsync([old, off, custom], default);
        Assert.Equal([custom], inv.Unknown);
        var (ups, problems) = await mm.FindUpdatesAsync(inv.Known, t, false, default);
        Assert.Empty(problems);
        Assert.Equal(["Lithium", "Sodium"], ups.Select(u => u.Title));
        Assert.Contains(web.Log, l => l.Contains("version_files/update") && l.Contains("\"release\""));

        var r = await mm.UpdateAsync(ups, t, null, default);
        Assert.Equal((2, 0), (r.Updated, r.Failures.Count));
        var mods = Path.Combine(t.GameDir, "mods");
        Assert.True(File.Exists(Path.Combine(mods, "sodium-2.jar")) && !File.Exists(old));
        Assert.True(File.Exists(Path.Combine(mods, "lithium-2.jar.disabled")) && !File.Exists(off)); // stays turned off
        Assert.Contains("filename = 'sodium-2.jar'", File.ReadAllText(Path.Combine(mods, ".index", "sodium.pw.toml")));

        Assert.Empty(mm.RollBack(mm.LastBatch(t.GameDir)!));
        Assert.Equal("old", File.ReadAllText(old));
        Assert.True(File.Exists(off) && !File.Exists(Path.Combine(mods, "sodium-2.jar")));
        Assert.Null(mm.LastBatch(t.GameDir));
    }

    [Fact]
    public async Task A_failed_update_leaves_the_old_mod_in_place()
    {
        var (s, web, mm, t) = Setup(); using var _ = s;
        var old = s.File("old", "inst", "minecraft", "mods", "a.jar");
        ModFile f = new() { Source = ModSource.Modrinth, ProjectId = "p", VersionId = "2", VersionName = "2", FileName = "b.jar", Url = "https://cdn.modrinth.com/b.jar", Sha512 = Sha512(B("right")) };
        web.File("b.jar", B("wrong"));
        var r = await mm.UpdateAsync([new ModUpdate(old, "A", f, f), new ModUpdate(old, "NoLink", f, f with { Url = null })], t, null, default);
        Assert.Equal((0, 2), (r.Updated, r.Failures.Count));
        Assert.Equal("old", File.ReadAllText(old));
        Assert.Null(r.Batch);
    }

    [Fact]
    public async Task Curseforge_sends_the_key_filters_loaders_and_respects_opt_outs()
    {
        var (s, web, mm, t) = Setup(); using var _ = s;
        string? key = null;
        web.Routes["mods/search"] = (r, _) => { key = r.Headers.GetValues("x-api-key").Single(); return new(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":238222,"slug":"jei","name":"JEI","summary":"x","downloadCount":5e8,"links":{"websiteUrl":"https://www.curseforge.com/minecraft/mc-mods/jei"},"authors":[{"name":"mezz"}]}]}""") }; };
        web.Json("mods/238222/files", """
            {"data":[{"id":3,"modId":238222,"displayName":"forge","fileName":"f.jar","downloadUrl":"https://edge.forgecdn.net/f.jar","releaseType":1,"fileDate":"2026-03-01T00:00:00Z","gameVersions":["1.21.1","NeoForge"],"hashes":[]},
                     {"id":2,"modId":238222,"displayName":"fabric","fileName":"g.jar","downloadUrl":null,"releaseType":1,"fileDate":"2026-02-01T00:00:00Z","gameVersions":["1.21.1","Fabric"],"hashes":[{"value":"aa","algo":1}],"dependencies":[]}]}
            """);
        var cf = mm.Get(ModSource.CurseForge);
        var p = Assert.Single(await cf.SearchAsync("jei", ContentKind.Mod, t, 0, default));
        Assert.Equal(("key", "JEI", "mezz", 500000000L), (key, p.Title, p.Author, p.Downloads));
        Assert.Contains("modLoaderType=4", web.Log[0]);
        var plan = await mm.PlanAsync(p, ContentKind.Mod, t, [], false, default);
        Assert.Equal("2", Assert.Single(plan.Steps).File.VersionId);
        Assert.Contains("does not allow other apps", Assert.Single(plan.Problems));
        Assert.Empty(await mm.InstallAsync(plan, t, null, default));
        Assert.False(new CurseForgeSource(new HttpClient(web), () => " ").Available);
    }

    [Fact]
    public async Task Site_errors_read_as_sentences()
    {
        var (s, web, mm, t) = Setup(); using var _ = s;
        web.Routes["search"] = (_, _) => new(HttpStatusCode.InternalServerError);
        Assert.Contains("having problems", (await Assert.ThrowsAsync<ModException>(() => mm.Get(ModSource.Modrinth).SearchAsync("a", ContentKind.Mod, t, 0, default))).Message);
        web.Routes["search"] = (_, _) => new(HttpStatusCode.Forbidden);
        Assert.Contains("API key", (await Assert.ThrowsAsync<ModException>(() => mm.Get(ModSource.CurseForge).SearchAsync("a", ContentKind.Mod, t, 0, default))).Message);
    }
}

public class GameLogTests
{
    [Fact]
    public void Finds_causes_and_marks_stack_traces()
    {
        var p = GameLogs.Parse("""
            [12:00:00] [main/INFO]: Loading Minecraft 1.21.1 with Fabric Loader 0.16
            [12:00:01] [main/WARN]: Something odd
            [12:00:02] [main/ERROR]: Incompatible mods found!
            net.fabricmc.loader.impl.FormattedException: Some of your mods are incompatible with the game or each other!
             - Mod 'Mod Menu' (modmenu) 11.0 requires any version of fabric-api, which is missing!
            	at net.fabricmc.loader.Foo.bar(Foo.java:1)
            Caused by: java.lang.UnsupportedClassVersionError: x has been compiled by a more recent version of the Java Runtime (class file version 65.0), this
            [12:00:03] [main/INFO]: Done
            """);
        Assert.Equal(1, p.Warnings);
        Assert.Equal(LogLevel.Error, p.Lines.Single(l => l.Text.Contains("at net.fabricmc")).Level);
        Assert.Equal(LogLevel.Info, p.Lines[^1].Level);
        Assert.Contains(p.Findings, f => f.Title == "Mod Menu needs fabric-api");
        Assert.Contains(p.Findings, f => f.Title == "This needs Java 21 or newer");
    }

    [Fact]
    public void Reads_forge_and_crash_reports()
    {
        var p = GameLogs.Parse("---- Minecraft Crash Report ----\nDescription: Rendering overlay\n\njava.lang.OutOfMemoryError: Java heap space\n\tat a.b(C.java)\nMod ID: 'jei', Requested by: 'ae2', Expected range: '[19,)', Actual version: '[MISSING]'\n");
        Assert.Contains(p.Findings, f => f.Title == "Crash: Rendering overlay");
        Assert.Contains(p.Findings, f => f.Title.Contains("out of memory"));
        Assert.Contains(p.Findings, f => f.Title == "ae2 needs jei");
    }

    [Fact]
    public void Login_tokens_are_hidden()
    {
        var p = GameLogs.Parse("args --username Bob --accessToken eyJabc.def.ghi --uuid 1234 --version x\nSession ID is token:secret:1\n");
        var t = string.Join('\n', p.Lines.Select(l => l.Text));
        Assert.DoesNotContain("eyJ", t); Assert.DoesNotContain("secret", t); Assert.DoesNotContain("1234", t);
        Assert.Contains("--username Bob", t);
    }

    [Fact]
    public void A_healthy_log_has_no_findings() => Assert.Empty(GameLogs.Parse("[12:00:00] [main/INFO]: Setting user: Bob\n[12:00:01] [Render thread/INFO]: Stopping!\n").Findings);
}
