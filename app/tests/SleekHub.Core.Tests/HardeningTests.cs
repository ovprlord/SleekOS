using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SleekHub.Core.Changes;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;

namespace SleekHub.Core.Tests;

public class HardeningTests
{
    private static readonly WorkItem Plain = new(1, WorkKind.Apply, new PowerSchemeOp(Guid.NewGuid(), "x"), null), Admin = new(2, WorkKind.Apply, new OptionalFeatureOp("TFTP"), null);
    private static WorkBatch Batch => new([Plain, Admin], false, "S-1", "");

    [Fact]
    public async Task Nothing_runs_after_a_declined_administrator_prompt()
    {
        var ran = 0;
        var r = await BatchRunner.RunAsync(Batch, false, _ => throw new PromptDeclinedException(), i => { ran++; return new(i.Id, true); }, new NullLog(), default);
        Assert.Equal(0, ran);
        Assert.Equal([1L, 2L], r.Results.Select(x => x.Id));
        Assert.All(r.Results, x => Assert.Equal((false, PromptDeclinedException.Text), (x.Ok, x.Error)));
    }

    [Fact]
    public async Task A_broken_helper_does_not_stop_the_other_changes()
    {
        var r = await BatchRunner.RunAsync(Batch, false, _ => throw new TimeoutException("no answer"), i => new(i.Id, true), new NullLog(), default);
        Assert.Equal([(1L, true, null), (2L, false, "no answer")], r.Results.OrderBy(x => x.Id).Select(x => (x.Id, x.Ok, x.Error)));
        r = await BatchRunner.RunAsync(Batch, true, _ => throw new InvalidOperationException(), i => new(i.Id, true), new NullLog(), default);
        Assert.All(r.Results, x => Assert.True(x.Ok));
    }

    [Fact]
    public void A_second_shortcut_with_the_same_name_gets_its_own_copy()
    {
        using var s = new Sandbox();
        var d = s.Dir("backup");
        Assert.Equal(Path.Combine(d, "Discord.lnk"), StartupShortcutOp.FreeBackup(d, "Discord.lnk"));
        s.File("first", "backup", "Discord.lnk");
        s.File("second", "backup", "Discord (2).lnk");
        Assert.Equal(Path.Combine(d, "Discord (3).lnk"), StartupShortcutOp.FreeBackup(d, "Discord.lnk"));
    }

    [Fact]
    public void Shortcut_copies_only_go_directly_into_the_backup_folder()
    {
        using var s = new Sandbox();
        var c = new SafetyContext(s.Dir("u"), s.Dir("m"), s.Dir("us"), s.Dir("cs"));
        var from = Path.Combine(c.CommonStartup, "a.lnk");
        SafetyPolicy.Validate(new StartupShortcutOp(from, Path.Combine(c.MachineBackup, "a.lnk"), true), c);
        Assert.Throws<SafetyException>(() => SafetyPolicy.Validate(new StartupShortcutOp(from, Path.Combine(c.MachineBackup, "link", "a.lnk"), true), c));
        Assert.Throws<SafetyException>(() => SafetyPolicy.Validate(new StartupShortcutOp(from, Path.Combine(c.UserBackup, "a.lnk"), true), c));
    }

    [Fact]
    public void The_power_plan_comes_back_after_the_last_game()
    {
        Guid x = Guid.NewGuid(), y = Guid.NewGuid();
        var t = new DateTime(2026, 1, 1);
        var q = new PlanQueue();
        q.Add(1, x, t);
        q.Add(2, x, t.AddMinutes(1));
        Assert.Equal((false, null), q.End(1)); // game 2 wants the same plan and is still open
        Assert.Equal((false, null), q.End(9));
        Assert.Equal((true, null), q.End(2));
        q.Add(1, x, t);
        q.Add(2, y, t.AddMinutes(1));
        Assert.Equal([1L], q.Before(t.AddSeconds(30)));
        Assert.Equal((false, x), q.End(2)); // back to what game 1 wants
        Assert.Equal((true, null), q.End(1));
        Assert.Equal((false, null), q.End(1));
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) foreach (var (n, d) in files) { using var o = z.CreateEntry(n).Open(); o.Write(d); }
        return ms.ToArray();
    }

    [Fact]
    public void Padded_jars_inside_a_mod_are_not_unpacked()
    {
        using var s = new Sandbox();
        var zeros = new byte[30 << 20];
        var inner = Zip(("fabric.mod.json", """{"id":"inner"}"""u8.ToArray()));
        List<(string, byte[])> all = [("fabric.mod.json", """{"id":"outer","depends":{"inner":"*"}}"""u8.ToArray()), ("META-INF/jars/inner.jar", inner)];
        for (var i = 0; i < 20; i++) all.Add(($"META-INF/jars/pad{i}.jar", zeros));
        var jar = s.Bytes(Zip([.. all]), "mods", "outer.jar");
        var before = GC.GetAllocatedBytesForCurrentThread();
        var p = ModCheck.Run([new MinecraftMod(jar, "Outer", null, true, 1)], "Fabric");
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 20 << 20);
        Assert.Empty(p); // the real jar inside is still read
    }

    [Fact]
    public void A_chunk_that_unpacks_to_gigabytes_leaves_a_hole()
    {
        using var s = new Sandbox();
        var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Fastest, true)) for (var i = 0; i < 100; i++) z.Write(new byte[1 << 20]);
        var file = new byte[8192 + 5 + packed.Length];
        file[2] = 2; file[3] = 255;
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8192), (int)packed.Length + 1);
        file[8196] = 2;
        packed.ToArray().CopyTo(file, 8197);
        s.Bytes(file, "w", "region", "r.0.0.mca");
        var before = GC.GetAllocatedBytesForCurrentThread();
        var t = WorldMap.Open(Path.Combine(s.Root, "w"), "Overworld").Render(0, 0, 4, default);
        Assert.NotNull(t);
        Assert.All(t.Pixels, b => Assert.Equal(0, b));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 160 << 20);
        Assert.Throws<InvalidDataException>(() => SafeIo.ReadAtMost(new MemoryStream(new byte[101]), 100, 5000));
        Assert.Equal(100, SafeIo.ReadAtMost(new MemoryStream(new byte[100]), 100, 5000).Length);
    }

    [Fact]
    public void Nbt_with_millions_of_tiny_entries_is_refused()
    {
        var d = new byte[10 + 3_000_000];
        new byte[] { 10, 0, 0, 9, 0, 1, (byte)'a', 1 }.CopyTo(d, 0); // a list of single bytes
        BinaryPrimitives.WriteInt32BigEndian(d.AsSpan(8), 2_900_000);
        Assert.Throws<InvalidDataException>(() => Nbt.Parse(d));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"hits":{},"data":{}}""")]
    [InlineData("""{"hits":null,"data":null}""")]
    [InlineData("7")]
    public async Task An_odd_reply_is_said_and_not_thrown_as_a_fault(string body)
    {
        var http = new HttpClient(new FakeWeb().Json("", body));
        foreach (IModSource x in new IModSource[] { new ModrinthSource(http), new CurseForgeSource(http, () => "k") })
        {
            var e = await Assert.ThrowsAsync<ModException>(() => x.SearchAsync("a", ContentKind.Mod, null, 0, default));
            Assert.Contains("unexpected", e.Message);
            await Assert.ThrowsAsync<ModException>(() => x.DetailsAsync("5", default));
        }
    }

    [Fact]
    public async Task Odd_entries_in_a_good_reply_are_left_out()
    {
        const string body = """{"hits":[3,null,{"title":"no id"},{"project_id":"p","title":"Good","categories":[1]}],"data":[3,null,{"id":4,"name":"Good","links":null,"authors":[]}]}""";
        var http = new HttpClient(new FakeWeb().Json("", body));
        Assert.Equal("Good", Assert.Single(await new ModrinthSource(http).SearchAsync("a", ContentKind.Mod, null, 0, default)).Title);
        Assert.Equal("Good", Assert.Single(await new CurseForgeSource(http, () => "k").SearchAsync("a", ContentKind.Mod, null, 0, default)).Title);
    }

    [Fact]
    public void Only_own_covers_that_no_game_uses_are_leftovers()
    {
        using var s = new Sandbox();
        var store = new GameStore(new Database(Path.Combine(s.Root, "t.db")));
        string Cover(char c) => s.File("x", "covers", $"custom-{new string(c, 32)}.png");
        var (used, old) = (Cover('a'), Cover('b'));
        s.File("x", "covers", "steam-1.jpg");
        s.File("x", "covers", "custom-mine.png");
        store.AddManual("Game", new LaunchSpec(LaunchKind.Executable, "/x.exe"), used, []);
        Assert.Equal([old], store.UnusedCovers(Path.Combine(s.Root, "covers")));
    }
}
