using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;

namespace SleekHub.Core.Tests;

public sealed class FriendTests : IDisposable
{
    private readonly Sandbox _b = new();
    public void Dispose() => _b.Dispose();
    private MinecraftTarget Target(string? loader = "Fabric", string? mc = "1.21.1", string dir = "pack", bool prism = false) => new("My pack", _b.Dir(dir), mc, loader, prism);
    private void Bin(string f) => File.Move(f, Path.Combine(_b.Dir("bin"), Guid.NewGuid() + Path.GetFileName(f)));

    // ---------- Sleek Host ----------

    // Made with the mod's own code, for addresses that belong to nobody.
    private const string Good = "sleek-join-Ab9ZA7tYyzUtRBqYFuAcoJyG9hS7eOiXXmVRYpRlgmI1A9ArxwIEywBxB5xAECABDbgAAAAAAAAAAAAAAAGcQQzg";
    private const string Reply = "sleek-reply-Ab9ZA7tYyzUtRBqYFuAcoJwCBMsAcQecQBAgAQ24AAAAAAAAAAAAAAABnEFoUg";

    [Fact]
    public void An_invite_is_found_in_a_message_and_only_when_whole()
    {
        Assert.Equal(Good, SleekHost.Invite($"hey join us: {Good} hurry!"));
        Assert.Equal(Good, SleekHost.Invite($"{Good[..60]}\n{Good}"));
        Assert.Null(SleekHost.Invite(Good[..^1]));
        Assert.Null(SleekHost.Invite(Good.Replace("Ab9Z", "Ab9Y")));
        Assert.Null(SleekHost.Invite(Reply));
        Assert.Null(SleekHost.Invite("sleek-join-" + new string('A', 90)));
        Assert.Null(SleekHost.Invite("sleek-join-\" --evil"));
        Assert.Null(SleekHost.Invite(null));
        Assert.Null(SleekHost.Invite(new string('x', 30_000) + Good));
    }

    [Theory]
    [InlineData("Fabric", "1.21.1", true)]
    [InlineData("Fabric", "26.4.1", true)]
    [InlineData("Fabric", "1.13.2", false)]
    [InlineData("Quilt", "1.20.1", true)]
    [InlineData("Forge", "1.7.10", true)]
    [InlineData("Forge", "1.6.4", false)]
    [InlineData("NeoForge", "1.21", true)]
    [InlineData("NeoForge", "1.20", false)]
    [InlineData("Fabric", "24w14a", false)]
    [InlineData("Fabric", null, false)]
    [InlineData(null, "1.21.1", false)]
    [InlineData("LiteLoader", "1.12.2", false)]
    public void The_mod_is_offered_only_where_it_fits(string? loader, string? mc, bool fits) => Assert.Equal(fits, SleekHost.WhyNot(new("x", "", mc, loader, false)) is null);

    private static byte[] Jar(string version, string id = "sleekhost", int pad = 150_000)
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
        {
            using (var w = new StreamWriter(z.CreateEntry("fabric.mod.json").Open())) w.Write($$"""{"id":"{{id}}","name":"{{id}}","version":"{{version}}"}""");
            using var s = z.CreateEntry(id == "sleekhost" ? "sleekhost/window.bin" : "other.bin", CompressionLevel.NoCompression).Open();
            s.Write(new byte[pad]);
        }
        return m.ToArray();
    }

    [Fact]
    public void Adding_updating_and_removing_leaves_exactly_one_or_no_file()
    {
        var host = new SleekHost(() => new MemoryStream(Jar("1.2.0")), _b.Dir("copy"));
        var t = Target();
        _b.Bytes(Jar("9.0.0", "bigmod"), "pack", "mods", "bigmod.jar");
        Assert.Empty(SleekHost.Installed(t));
        Assert.False(SleekHost.Is(Path.Combine(t.Folder(ContentKind.Mod), "bigmod.jar")));
        Assert.True(SleekHost.Is(_b.Bytes(Jar("1.0.0"), "pack", "elsewhere", "any name.jar")));
        Assert.Equal("1.2.0", host.Version);

        host.Put(t, Bin);
        var one = Assert.Single(SleekHost.Installed(t));
        Assert.Equal(("1.2.0", true, "sleek-host-1.2.0.jar"), (one.Version, one.Enabled, Path.GetFileName(one.Path)));
        Assert.False(host.IsOlder(one));

        SleekHost.Take(t, one, Bin);
        // An old copy under another name, and one that is turned off.
        _b.Bytes(Jar("1.0.0"), "pack", "mods", "renamed.jar");
        _b.Bytes(Jar("1.1.0"), "pack", "mods", "sleek-host-1.1.0.jar.disabled");
        Assert.Equal(2, SleekHost.Installed(t).Count(host.IsOlder));
        host.Put(t, Bin);
        Assert.Equal("1.2.0", Assert.Single(SleekHost.Installed(t)).Version);
        Assert.Equal(["bigmod.jar", "sleek-host-1.2.0.jar"], Directory.GetFiles(t.Folder(ContentKind.Mod)).Select(Path.GetFileName).Order());

        // The same version again, turned off: replaced as well.
        File.Move(one.Path, one.Path + ".disabled");
        host.Put(t, Bin);
        Assert.True(Assert.Single(SleekHost.Installed(t)).Enabled);
        Assert.Throws<IOException>(() => host.Put(Target("Fabric", "1.12.2", "old"), Bin));
        Assert.Throws<IOException>(() => SleekHost.Take(t, new(_b.File("x", "elsewhere.jar"), null, true), Bin));
    }

    [Fact]
    public void Every_pack_gets_the_mod_once_and_keeps_what_the_user_chose()
    {
        var host = new SleekHost(() => new MemoryStream(Jar("1.2.0")), _b.Dir("copy"));
        var seen = new Dictionary<string, string>();
        MinecraftTarget a = Target(dir: "a/minecraft"), b = Target("Forge", "1.20.1", "b/minecraft"), plain = Target(null, dir: "c/minecraft"), off = Target(dir: "d/minecraft"), had = Target(dir: "e/minecraft");
        File.WriteAllBytes(Path.Combine(_b.Dir("d/minecraft/mods"), "x.jar.disabled"), Jar("1.0.0"));
        File.WriteAllBytes(Path.Combine(_b.Dir("e/minecraft/mods"), "sleek-host-1.0.0.jar"), Jar("1.0.0"));
        void Fail(MinecraftTarget t, Exception e) => throw e;
        IReadOnlyList<string> Fill(SleekHost h, Action<string>? bin = null) => h.Fill([a, b, plain, off, had], seen, bin ?? Bin, Fail);

        Assert.Equal(2, Fill(host).Count);
        Assert.All(new[] { a, b, had }, t => Assert.Equal(("1.2.0", true), Assert.Single(SleekHost.Installed(t)) is var f ? (f.Version, f.Enabled) : default));
        Assert.Empty(SleekHost.Installed(plain)); // until it gets a loader
        Assert.False(seen.ContainsKey(plain.GameDir));
        Assert.False(Assert.Single(SleekHost.Installed(off)).Enabled);

        // Taken out by hand: it stays out, also when a newer version comes, while the others are brought up to date.
        SleekHost.Take(a, SleekHost.Installed(a)[0], Bin);
        Assert.Empty(Fill(host));
        var newer = new SleekHost(() => new MemoryStream(Jar("1.3.0")), _b.Dir("copy"));
        Assert.Empty(Fill(newer));
        Assert.Empty(SleekHost.Installed(a));
        Assert.Equal("1.3.0", Assert.Single(SleekHost.Installed(b)).Version);

        // A locked file is tried again, and a pack made anew under the old name is a new pack.
        var next = new SleekHost(() => new MemoryStream(Jar("1.4.0")), _b.Dir("copy"));
        var failed = 0;
        next.Fill([b], seen, _ => throw new IOException("in use"), (_, _) => failed++);
        Assert.Equal((1, "1.3.0"), (failed, seen[b.GameDir]));
        Directory.Delete(Path.GetDirectoryName(a.GameDir)!, true);
        next.Fill([b], seen, Bin, Fail);
        Assert.False(seen.ContainsKey(a.GameDir));
        Directory.CreateDirectory(a.GameDir);
        Assert.Single(next.Fill([a, b], seen, Bin, Fail));
    }

    [Fact]
    public void A_locked_old_file_leaves_everything_as_it_was()
    {
        var host = new SleekHost(() => new MemoryStream(Jar("1.2.0")), _b.Dir("copy"));
        var t = Target();
        var old = _b.Bytes(Jar("1.0.0"), "pack", "mods", "sleek-host-1.0.0.jar");
        Assert.Throws<IOException>(() => host.Put(t, _ => throw new IOException("in use")));
        Assert.Equal([old], Directory.GetFiles(t.Folder(ContentKind.Mod)));
    }

    [Fact]
    public void A_changed_copy_is_written_again()
    {
        var host = new SleekHost(() => new MemoryStream(Jar("1.2.0")), _b.Dir("copy"));
        var f = host.Copy();
        var b = File.ReadAllBytes(f);
        b[^1] ^= 1;
        File.WriteAllBytes(f, b);
        host.Copy();
        Assert.Equal(Jar("1.2.0").Length, File.ReadAllBytes(f).Length);
        Assert.NotEqual(b, File.ReadAllBytes(f));
    }

    [Fact]
    public void The_file_that_ships_with_SleekHub_is_whole()
    {
        var d = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(d, "assets", "sleek-host.jar"))) d = Path.GetDirectoryName(d)!;
        var host = new SleekHost(() => File.OpenRead(Path.Combine(d, "assets", "sleek-host.jar")), _b.Dir("copy"));
        var t = Target();
        host.Put(t, Bin);
        Assert.Equal(host.Version, Assert.Single(SleekHost.Installed(t)).Version);
    }

    [Fact]
    public void Java_17_or_the_next_newer_one_is_used()
    {
        Assert.Null(SleekHost.Java([new("a", 8), new("b", 16)]));
        Assert.Equal("c", SleekHost.Java([new("a", 8), new("d", 21), new("c", 17)])!.Exe);
    }

    // ---------- matching ----------

    private static string Sum(byte[] b) => Convert.ToHexStringLower(SHA512.HashData(b));
    private static byte[] Mod(string id, string v) => Jar(v, id, 10);
    /// <summary>A site that knows the files it is given.</summary>
    private sealed class Site(ModSource source = ModSource.Modrinth) : IModSource
    {
        public Dictionary<string, (ModFile File, byte[] Data)> Files = [];
        public ModSource Source => source;
        public bool Available { get; set; } = true;
        public byte[] Add(string project, string release, string v, string[]? needs = null, bool link = true)
        {
            var b = Mod(project, v);
            Files[release] = (new ModFile
            {
                Source = source, ProjectId = project, VersionId = release, VersionName = v, FileName = $"{project}-{v}.jar", Url = link ? $"https://cdn.modrinth.com/{release}.jar" : null, Sha512 = Sum(b), Size = b.Length,
                Requires = [.. (needs ?? []).Select(n => new ModDependency(n, null))],
            }, b);
            return b;
        }
        private static ModProject P(string id) => new(ModSource.Modrinth, id, id, id, "", null, null, 0, null, "https://modrinth.com/mod/" + id);
        public Task<IReadOnlyList<ModFile>> FilesAsync(string id, ContentKind k, MinecraftTarget? t, CancellationToken ct) => Task.FromResult<IReadOnlyList<ModFile>>([.. Files.Values.Select(f => f.File).Where(f => f.ProjectId == id)]);
        public Task<IReadOnlyList<ModProject>> ProjectsAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Task.FromResult<IReadOnlyList<ModProject>>([.. ids.Where(i => Files.Values.Any(f => f.File.ProjectId == i)).Select(P)]);
        public Task<IReadOnlyList<KnownFile>> IdentifyAsync(IReadOnlyList<string> l, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KnownFile>>([.. l.Select(f => (f, sum: Sum(File.ReadAllBytes(f)))).Where(x => Files.Values.Any(y => y.File.Sha512 == x.sum)).Select(x => new KnownFile(x.f, Files.Values.First(y => y.File.Sha512 == x.sum).File))]);
        public Task<IReadOnlyList<ModProject>> SearchAsync(string text, ContentKind kind, MinecraftTarget? target, int offset, CancellationToken ct, ModSort sort = ModSort.Best, ModCategory? category = null) => throw new NotSupportedException();
        public Task<ModDetails> DetailsAsync(string projectId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<DocBlock>> ChangesAsync(ModFile file, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<(KnownFile Old, ModFile Fits)>> LatestAsync(IReadOnlyList<KnownFile> files, MinecraftTarget target, bool allowBeta, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<(KnownFile Old, ModFile New)>> UpdatesAsync(IReadOnlyList<KnownFile> files, MinecraftTarget target, bool allowBeta, CancellationToken ct) => throw new NotSupportedException();
    }
    private ModManager Manager(Site s)
    {
        var web = new FakeWeb();
        foreach (var (r, f) in s.Files) web.File($"https://cdn.modrinth.com/{r}.jar", f.Data);
        return new([s, new Site(ModSource.CurseForge) { Available = false }], new HttpClient(web), _b.Dir("backups"), new NoLog());
    }
    private sealed class NoLog : IAppLog { public void Info(string m) { } public void Error(string m, Exception? e = null) { } }

    [Fact]
    public async Task A_friends_list_makes_the_mods_the_same()
    {
        var site = new Site();
        var (a, b1, b2, c, lib) = (site.Add("aaaaaaaa", "aaaaaaa1", "1.0"), site.Add("bbbbbbbb", "bbbbbbb1", "1.0"), site.Add("bbbbbbbb", "bbbbbbb2", "2.0"), site.Add("cccccccc", "ccccccc1", "3.0", ["llllllll"]), site.Add("llllllll", "lllllll1", "1.0"));
        var (d, gone, page) = (site.Add("dddddddd", "ddddddd1", "1.0"), Mod("homemade", "1.0"), site.Add("pppppppp", "ppppppp1", "1.0", link: false));
        var mods = Manager(site);
        // The friend: a, b in version 2, c, d, something no site knows, and one that only its page offers. The library c needs is missing there as well.
        foreach (var (n, x) in new[] { ("a", a), ("b", b2), ("c", c), ("d", d), ("homemade", gone), ("p", page) }) _b.Bytes(x, "friend", "mods", n + ".jar");
        foreach (var (n, x) in new[] { ("a.jar", a), ("b.jar", b1), ("d.jar.disabled", d), ("mine.jar", Mod("mine", "1.0")) }) _b.Bytes(x, "pack", "mods", n);

        var text = PackMatch.Write((await PackMatch.ReadAsync(mods, Target(dir: "friend"), default)).List);
        Assert.DoesNotContain(_b.Root, text);
        Assert.DoesNotContain("friend", text);
        var theirs = PackMatch.Parse(text);
        var t = Target();
        var mine = await PackMatch.ReadAsync(mods, t, default);
        Assert.Null(PackMatch.WhyNot(t, theirs));
        var rows = PackMatch.Compare(mine, theirs);
        Assert.Equal("aaaaaaaa:Same bbbbbbbb:Different cccccccc:OnlyThem dddddddd:OffHere homemade:OnlyThem mine:OnlyYou pppppppp:OnlyThem", string.Join(" ", rows.Select(r => $"{r.Mod.Name}:{r.Kind}")));

        var plan = await PackMatch.PlanAsync(mods, mine, theirs, rows, null, default);
        Assert.Equal(3, plan.Steps.Count);
        Assert.Equal("llllllll", Assert.Single(plan.Extra).Project.Id);
        Assert.Equal(["homemade", "pppppppp"], plan.Lost.Select(l => l.Name));
        Assert.All(plan.Lost, l => Assert.StartsWith("https://modrinth.com/", l.Url));

        var (done, bad) = await PackMatch.ApplyAsync(mods, mine, plan, null, default);
        Assert.Empty(bad);
        Assert.Equal(4, done);
        Assert.Equal(["a.jar", "bbbbbbbb-2.0.jar", "cccccccc-3.0.jar", "d.jar", "llllllll-1.0.jar", "mine.jar"], Directory.GetFiles(t.Folder(ContentKind.Mod)).Select(Path.GetFileName).Order());
        rows = PackMatch.Compare(await PackMatch.ReadAsync(mods, t, default), theirs);
        Assert.Equal(4, rows.Count(r => r.Kind == MatchKind.Same));
        Assert.Empty(mods.RollBack(mods.LastBatch(t.GameDir)!));
        Assert.True(File.Exists(Path.Combine(t.Folder(ContentKind.Mod), "b.jar")));
    }

    [Fact]
    public async Task A_file_with_another_checksum_is_never_taken()
    {
        var site = new Site();
        site.Add("cccccccc", "ccccccc1", "3.0");
        var mods = Manager(site);
        var mine = await PackMatch.ReadAsync(mods, Target(), default);
        var theirs = new PackList("x", "1.21.1", "fabric", [new("C", "3.0", "c.jar", new string('a', 128), ModSource.Modrinth, "cccccccc", "ccccccc1"), new("K", null, "k.jar", new string('b', 128), ModSource.CurseForge, "123", "456")]);
        var plan = await PackMatch.PlanAsync(mods, mine, theirs, PackMatch.Compare(mine, theirs), null, default);
        Assert.Empty(plan.Steps);
        Assert.Contains("not the one", plan.Lost[0].Why);
        Assert.Contains("key", plan.Lost[1].Why);
        Assert.Equal("https://www.curseforge.com/projects/123", plan.Lost[1].Url);
    }

    [Fact]
    public void Friends_on_another_version_or_loader_cannot_be_matched()
    {
        var p = new PackList("x", "1.21.1", "fabric", []);
        Assert.Null(PackMatch.WhyNot(Target("Quilt"), p));
        Assert.Contains("same version", PackMatch.WhyNot(Target(mc: "1.20.1"), p));
        Assert.Contains("NeoForge", PackMatch.WhyNot(Target(), p with { Loader = "neoforge" }));
        Assert.NotNull(PackMatch.WhyNot(Target(), p with { Loader = "quilt" }));
    }

    [Fact]
    public void Lists_from_strangers_are_read_strictly()
    {
        string Doc(string mods, string mc = "1.21.1", string loader = "fabric", int v = 1) => $$"""{"sleekPack":{{v}},"name":"P\u202Eevil\n","minecraft":"{{mc}}","loader":"{{loader}}","mods":[{{mods}}]}""";
        var h = new string('a', 128);
        string M(string site, string project, string release, string sum) => $$"""{"name":"A","version":"1","file":"..\\..\\x.jar","sha512":"{{sum}}","site":"{{site}}","project":"{{project}}","release":"{{release}}"}""";

        var p = PackMatch.Parse(Doc(M("modrinth", "AANobbMI", "abcdEFGH", h)));
        Assert.Equal("Pevil", p.Name);
        Assert.Equal("AANobbMI", p.Mods[0].ProjectId);
        // An address where a project number belongs is dropped, and with it any way to fetch the mod.
        Assert.Null(PackMatch.Parse(Doc(M("modrinth", "../../x", "abcdEFGH", h))).Mods[0].Source);
        Assert.Null(PackMatch.Parse(Doc(M("curseforge", "12a", "4", h))).Mods[0].Source);
        Assert.Null(PackMatch.Parse(Doc(M("elsewhere", "AANobbMI", "abcdEFGH", h))).Mods[0].Source);

        foreach (var bad in new[]
        {
            "", "[]", "null", "{}", "MZ", Doc(M("modrinth", "AANobbMI", "abcdEFGH", "short")), Doc("null"), Doc("", "1.21\\u000a"), Doc("", loader: "evil"), Doc("", v: 2), Doc("", v: 0),
            Doc(string.Join(",", Enumerable.Repeat(M("modrinth", "AANobbMI", "abcdEFGH", h), 1001))), new string('[', 5000), new string(' ', 3 << 20),
        }) Assert.Throws<InvalidDataException>(() => PackMatch.Parse(bad));
        var big = _b.Bytes(Encoding.ASCII.GetBytes(new string(' ', 3 << 20)), "big.sleekpack");
        Assert.Throws<InvalidDataException>(() => PackMatch.Open(big));
    }
}
