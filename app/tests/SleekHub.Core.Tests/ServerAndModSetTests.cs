using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SleekHub.Core.Data;
using SleekHub.Core.Minecraft;

namespace SleekHub.Core.Tests;

public sealed class ServerAndModSetTests
{
    [Theory]
    [InlineData("play.example.net", "play.example.net", null)] [InlineData("1.2.3.4:25570", "1.2.3.4", 25570)] [InlineData("[::1]:9", "::1", 9)] [InlineData("::1", "::1", null)]
    public void Addresses(string a, string host, int? port) => Assert.Equal((host, port), ServerPing.Split(a));

    [Theory] [InlineData("a:0")] [InlineData("a:99999")] [InlineData("-x")] [InlineData("a b")] [InlineData(":25565")] [InlineData("[::1]9")]
    public void Bad_addresses(string a) => Assert.Null(ServerPing.Split(a));

    /// <summary>A tiny real server on this machine, so the actual bytes are tested.</summary>
    private static (int Port, Task<byte[]> Hello) Serve(Func<NetworkStream, Task> reply)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return (((IPEndPoint)l.LocalEndpoint).Port, Task.Run(async () =>
        {
            using var c = await l.AcceptTcpClientAsync();
            l.Stop();
            var s = c.GetStream();
            var hello = new byte[s.ReadByte()];
            await s.ReadExactlyAsync(hello);
            await s.ReadExactlyAsync(new byte[2]);
            await reply(s);
            return hello;
        }));
    }

    [Fact]
    public async Task Status_of_a_real_connection()
    {
        var json = Encoding.UTF8.GetBytes("""{"version":{"name":"§aPaper 1.21.1"},"players":{"online":12,"max":100},"description":{"text":"§6Hello\n","extra":[{"text":"wide "},"world"]}}""" + new string(' ', 200));
        var (port, hello) = Serve(async s =>
        {
            var len = json.Length;
            await s.WriteAsync(new byte[] { (byte)((len + 3) & 0x7F | 0x80), (byte)((len + 3) >> 7), 0, (byte)(len & 0x7F | 0x80), (byte)(len >> 7) });
            await s.WriteAsync(json);
            var ping = new byte[10];
            await s.ReadExactlyAsync(ping);
            await s.WriteAsync(ping);
        });
        string? asked = null;
        var r = await ServerPing.QueryAsync("localhost", h => { asked = h; return ("127.0.0.1", port); });
        Assert.Equal((12, 100, "Paper 1.21.1", "Hello wide world"), (r.Online, r.Max, r.Version, r.Message));
        Assert.True(r.PingMs >= 1);
        Assert.Equal("localhost", asked);
        Assert.Contains("localhost", Encoding.UTF8.GetString(await hello), StringComparison.Ordinal); // the name the user typed, as proxies need it
    }

    [Fact]
    public async Task Broken_and_absent_servers_give_a_reason()
    {
        var (port, _) = Serve(s => s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\n\r\n")).AsTask());
        await Assert.ThrowsAsync<IOException>(() => ServerPing.QueryAsync($"127.0.0.1:{port}"));
        var (huge, _) = Serve(s => s.WriteAsync(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x07 }).AsTask()); // claims 2 GB
        await Assert.ThrowsAsync<IOException>(() => ServerPing.QueryAsync($"127.0.0.1:{huge}"));
        Assert.Equal("Offline", (await Assert.ThrowsAsync<IOException>(() => ServerPing.QueryAsync($"127.0.0.1:{port}"))).Message);
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) foreach (var (n, d) in files) { using var s = z.CreateEntry(n).Open(); s.Write(d); }
        return ms.ToArray();
    }
    private static byte[] Fabric(string json, params (string, byte[])[] more) => Zip([("fabric.mod.json", Encoding.UTF8.GetBytes(json)), .. more]);
    private static MinecraftMod Mod(Sandbox s, string file, string name, byte[] jar) => new(s.Bytes(jar, "mods", file), name, null, file.EndsWith(".jar"), jar.Length);

    [Fact]
    public void Mod_check_finds_real_problems_only()
    {
        using var s = new Sandbox();
        var sodium = Fabric("""{"id":"sodium","depends":{"minecraft":"*","fabricloader":">=0.16","fabric-rendering-v1":"*"},"provides":["indium"],"breaks":{"optifabric":"*","lithium":"<0.1"}}""");
        List<MinecraftMod> mods =
        [
            Mod(s, "sodium.jar", "Sodium", sodium), Mod(s, "sodium-old.jar", "Sodium", sodium),
            Mod(s, "api.jar", "Fabric API", Fabric("""{"id":"fabric-api"}""", ("META-INF/jars/r.jar", Fabric("""{"id":"fabric-rendering-v1","depends":{"nothing-real":"*"}}""")))),
            Mod(s, "a.jar", "A", Fabric("""{"id":"a","depends":{"indium":"*","fabric":"*","cloth-config":"*","modmenu":"*"}}""")),
            Mod(s, "b.jar", "B", Fabric("""{"id":"b","depends":{"cloth-config":"*"}}""")),
            Mod(s, "menu.jar.disabled", "Mod Menu", Fabric("""{"id":"modmenu"}""")),
            Mod(s, "lithium.jar", "Lithium", Fabric("""{"id":"lithium"}""")),
            Mod(s, "opti.jar", "OptiFabric", Fabric("""{"id":"optifabric"}""")),
            Mod(s, "create.jar", "Create", Zip(("META-INF/mods.toml", Encoding.UTF8.GetBytes("[[mods]]\nmodId=\"create\"")))),
            Mod(s, "junk.jar", "Junk", [1, 2, 3]),
        ];
        var p = ModCheck.Run(mods, "Fabric");
        Assert.Equal(["TurnedOff Mod Menu is turned off", "Missing “cloth-config” is missing", "Duplicate More than one copy of Sodium", "WrongLoader Create is for a different loader",
            "Conflict Sodium does not work with OptiFabric"], p.OrderBy(x => x.Kind switch { ModProblemKind.TurnedOff => -1, _ => (int)x.Kind }).Select(x => $"{x.Kind} {x.Title}"));
        Assert.Contains("A, B", p.Single(x => x.Kind == ModProblemKind.Missing).Text);
        Assert.EndsWith("menu.jar.disabled", p.Single(x => x.Kind == ModProblemKind.TurnedOff).Files[0]);
    }

    [Fact]
    public void Mod_check_reads_forge_dependencies()
    {
        using var s = new Sandbox();
        var toml = """
            modLoader="javafml"
            [[mods]] # the mod
            modId="jei"
            [[dependencies.jei]]
                modId="forge"
                mandatory=true
            [[dependencies.jei]]
                modId="needed"
                mandatory=true
                side="BOTH"
            [[dependencies.jei]]
                modId="maybe"
                mandatory=false
            [[dependencies.jei]]
                modId = "soft"
                type = "optional"
            [[dependencies.jei]]
                modId = "hard"
                type = "required"
            """;
        var p = ModCheck.Run([Mod(s, "jei.jar", "JEI", Zip(("META-INF/mods.toml", Encoding.UTF8.GetBytes(toml))))], "Forge");
        Assert.Equal(["hard", "needed"], p.Select(x => x.Search!).Order());
    }

    [Fact]
    public void Packs_in_zips_and_folders()
    {
        using var s = new Sandbox();
        s.Bytes(Zip(("pack.mcmeta", Encoding.UTF8.GetBytes("""{"pack":{"pack_format":34,"description":[{"text":"§aSoft "},"look"]}}"""))), "rp", "§bFresh.zip");
        s.File("""{"pack":{"description":"Plain"}}""", "rp", "Alpha", "pack.mcmeta");
        s.File("x", "rp", ".index", "a.toml");
        s.Bytes([1, 2], "rp", "Broken.zip");
        s.File("{\"pack\":5}", "rp", "Odd", "pack.mcmeta");
        Assert.Equal([("Alpha", "Plain"), ("Broken", null), ("Fresh", "Soft look"), ("Odd", (string?)null)], Packs.Read(Path.Combine(s.Root, "rp")).Select(p => (p.Name, p.Description)));
        Assert.Empty(Packs.Read(Path.Combine(s.Root, "none")));
    }

    [Fact]
    public void Mod_sets_follow_updated_files()
    {
        using var s = new Sandbox();
        var sets = new ModSets(new Database(Path.Combine(s.Root, "g.db")));
        MinecraftMod M(string file, string name) => new(Path.Combine(s.Root, file), name, null, file.EndsWith(".jar"), 1);
        sets.Save(s.Root, "Light", [M("sodium-1.jar", "Sodium"), M("iris.jar.disabled", "Iris"), M("gone.jar", "Gone"), M("gone2.jar.disabled", "Gone2")]);
        sets.Save(s.Root, "light", [M("sodium-1.jar", "Sodium"), M("iris.jar.disabled", "Iris"), M("gone.jar", "Gone"), M("gone2.jar.disabled", "Gone2")]);
        var set = Assert.Single(sets.All(s.Root + "/"));
        Assert.Empty(sets.All(s.Root + "x"));
        var plan = ModSets.Plan(set, [M("sodium-2.jar.disabled", "Sodium"), M("iris.jar", "Iris"), M("new.jar", "New")]);
        Assert.Equal("Sodium", Assert.Single(plan.TurnOn).Name);
        Assert.Equal("Iris", Assert.Single(plan.TurnOff).Name);
        Assert.Equal(["Gone"], plan.Missing);
        Assert.Equal(1, plan.NotInSet);
        sets.Remove(set.Id);
        Assert.Empty(sets.All(s.Root));
    }
}
