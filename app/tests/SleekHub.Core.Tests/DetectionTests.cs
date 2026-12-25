using System.Text;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Text;

namespace SleekHub.Core.Tests;

public class DetectionTests
{
    [Fact]
    public void Vdf_handles_escapes_comments_and_truncation()
    {
        var n = Vdf.Parse("\"a\" // note\n{ \"path\" \"C:\\\\Games \\\"x\\\"\" plain 5 \"b\" { \"c\" \"1\" ");
        Assert.Equal("C:\\Games \"x\"", n["A"]!.Str("path"));
        Assert.Equal("5", n["a"]!.Str("plain"));
        Assert.Equal("1", n.Path("a", "b", "c")!.Value);
    }

    [Fact]
    public void Steam_reads_every_library_and_skips_tools_and_partial_downloads()
    {
        using var s = new Sandbox();
        var steam = s.Dir("Steam");
        var lib2 = s.Dir("D", "SteamLibrary");
        s.File($"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{Esc(steam)}\" }} \"1\" {{ \"path\" \"{Esc(lib2)}\" }} \"2\" {{ \"path\" \"/nope\" }} }}", "Steam", "steamapps", "libraryfolders.vdf");
        s.File(Acf("730", "Counter-Strike 2", 4), "Steam", "steamapps", "appmanifest_730.acf");
        s.File(Acf("228980", "Steamworks Common Redistributables", 4), "Steam", "steamapps", "appmanifest_228980.acf");
        s.File(Acf("1145360", "Hades", 6), "D", "SteamLibrary", "steamapps", "appmanifest_1145360.acf");
        s.File(Acf("99", "Half downloaded", 1026), "D", "SteamLibrary", "steamapps", "appmanifest_99.acf");
        s.File("garbage {{{", "D", "SteamLibrary", "steamapps", "appmanifest_5.acf");
        s.File("x", "Steam", "appcache", "librarycache", "730", "abcdef", "library_600x900.jpg");
        s.File("\"UserLocalConfigStore\" { \"Software\" { \"valve\" { \"Steam\" { \"apps\" { \"730\" { \"LastPlayed\" \"1700000000\" \"Playtime\" \"90\" } } } } } }", "Steam", "userdata", "1", "config", "localconfig.vdf");
        var reg = new FakeRegistry().Set(RegRoot.CurrentUser, @"Software\Valve\Steam", "SteamPath", steam);

        var r = new SteamScanner(reg, s.Paths).Scan(default);

        Assert.Equal(["1145360", "730"], r.Games.Select(g => g.PlatformId).Order(StringComparer.Ordinal));
        var cs = r.Games.Single(g => g.PlatformId == "730");
        Assert.Equal("steam://rungameid/730", cs.Launch.Target);
        Assert.Equal(TimeSpan.FromMinutes(90), cs.LauncherPlaytime);
        Assert.Equal(2023, cs.LastPlayedUtc!.Value.Year);
        Assert.EndsWith("library_600x900.jpg", cs.CoverPath);
        Assert.NotNull(r.Launcher);
        static string Acf(string id, string name, int flags) => $"\"AppState\" {{ \"appid\" \"{id}\" \"name\" \"{name}\" \"StateFlags\" \"{flags}\" \"installdir\" \"{id}\" \"SizeOnDisk\" \"123\" }}";
        static string Esc(string p) => p.Replace("\\", "\\\\");
    }

    [Fact]
    public void Epic_skips_dlc_engines_and_damaged_manifests_and_finds_art()
    {
        using var s = new Sandbox();
        var dir = s.Dir("Epic", "Fortnite");
        string J(string app, string main, string cat) => $$"""{"AppName":"{{app}}","MainGameAppName":"{{main}}","DisplayName":"{{app}} title","InstallLocation":{{System.Text.Json.JsonSerializer.Serialize(dir)}},"LaunchExecutable":"Bin/Game.exe","CatalogNamespace":"ns","CatalogItemId":"item-{{app}}","AppCategories":["public","{{cat}}"],"InstallSize":42}""";
        string[] m = ["ProgramData", "Epic", "EpicGamesLauncher", "Data", "Manifests"];
        s.File(J("Fortnite", "Fortnite", "games"), [.. m, "a.item"]);
        s.File(J("DLC", "Fortnite", "games"), [.. m, "b.item"]);
        s.File(J("UE_5", "UE_5", "engines"), [.. m, "c.item"]);
        s.File("{ broken", [.. m, "d.item"]);
        var cat = """[{"id":"item-Fortnite","keyImages":[{"type":"Thumbnail","url":"https://x/t.jpg"},{"type":"DieselGameBoxTall","url":"https://x/tall.jpg"}]}]""";
        s.File(Convert.ToBase64String(Encoding.UTF8.GetBytes(cat)), "ProgramData", "Epic", "EpicGamesLauncher", "Data", "Catalog", "catcache.bin");

        var r = new EpicScanner(new FakeRegistry(), s.Paths).Scan(default);

        var g = Assert.Single(r.Games);
        Assert.Equal("com.epicgames.launcher://apps/ns%3Aitem-Fortnite%3AFortnite?action=launch&silent=true", g.Launch.Target);
        Assert.Equal("https://x/tall.jpg", g.CoverUrl);
        Assert.Contains("1 Epic manifest", r.Warning);
    }

    [Fact]
    public void Other_launchers_are_found_from_their_own_records()
    {
        using var s = new Sandbox();
        var exe = s.File("", "GOG", "Witcher", "w3.exe");
        var ubi = s.Dir("Ubi", "Anno");
        var ea = s.Dir("EA", "Apex");
        s.File("<x><filePath>[HKEY_LOCAL_MACHINE\\SOFTWARE\\x\\Install Dir]bin\\apex.exe</filePath></x>", "EA", "Apex", "__Installer", "installerdata.xml");
        s.File("", "EA", "Apex", "bin", "apex.exe");
        var client = s.File("", "Riot", "RiotClientServices.exe");
        s.File($$"""{"rc_default":{{System.Text.Json.JsonSerializer.Serialize(client)}}}""", "ProgramData", "Riot Games", "RiotClientInstalls.json");
        s.File($"product_install_full_path: \"{s.Dir("Riot", "VALORANT")}\"\n", "ProgramData", "Riot Games", "Metadata", "valorant.live", "valorant.live.product_settings.yaml");
        s.File("", "Users", "me", "AppData", "Local", "Roblox", "Versions", "version-1", "RobloxPlayerBeta.exe");
        var reg = new FakeRegistry()
            .Set(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games\1207", "gameName", "The Witcher 3").Set(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games\1207", "exe", exe)
            .Set(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games\9", "gameName", "DLC").Set(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games\9", "exe", exe).Set(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games\9", "dependsOn", "1207")
            .Set(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\4553", "InstallDir", ubi)
            .Set(RegRoot.LocalMachine, @"SOFTWARE\WOW6432Node\EA Games\Apex", "Install Dir", ea);

        Assert.Equal("The Witcher 3", Assert.Single(new GogScanner(reg, s.Paths).Scan(default).Games).Title);
        Assert.Equal("uplay://launch/4553/0", Assert.Single(new UbisoftScanner(reg).Scan(default).Games).Launch.Target);
        Assert.EndsWith("apex.exe", Assert.Single(new EaScanner(reg, s.Paths).Scan(default).Games).ExePath);
        var riot = Assert.Single(new RiotScanner(s.Paths).Scan(default).Games);
        Assert.Equal(["--launch-product=valorant", "--launch-patchline=live"], riot.Launch.Args);
        Assert.Equal("Roblox", Assert.Single(new RobloxScanner(reg, s.Paths).Scan(default).Games).Title);
    }

    [Fact]
    public void Scanners_return_nothing_on_a_clean_pc()
    {
        using var s = new Sandbox();
        var reg = new FakeRegistry();
        IGameScanner[] all = [new SteamScanner(reg, s.Paths), new EpicScanner(reg, s.Paths), new GogScanner(reg, s.Paths), new UbisoftScanner(reg), new EaScanner(reg, s.Paths),
            new BattleNetScanner(reg), new RiotScanner(s.Paths), new RockstarScanner(reg, s.Paths), new AmazonScanner(s.Paths), new ItchScanner(s.Paths), new RobloxScanner(reg, s.Paths),
            new PrismScanner(new PrismService(reg, s.Paths)), new MinecraftScanner(s.Paths, _ => null), new WindowsKnownGamesScanner(reg, s.Paths, _ => null)];
        foreach (var x in all) { var r = x.Scan(default); Assert.Empty(r.Games); Assert.Null(r.Warning); Assert.Empty(x.WatchFolders); }
    }

    [Fact]
    public void Command_lines_split_and_join()
    {
        Assert.Equal(["-a", "b c", "d\"e", ""], CommandLine.Split("-a \"b c\" d\\\"e \"\""));
        Assert.Equal("-a \"b c\"", CommandLine.Join(["-a", "b c"]));
        Assert.Equal(@"C:\P F\a.exe", CommandLine.Executable("\"C:\\P F\\a.exe\" \"%1\""));
        Assert.Equal(@"C:\P F\a.exe", CommandLine.Executable(@"C:\P F\a.exe %1"));
    }
}

public class PrismTests
{
    private static (Sandbox, PrismService) Setup()
    {
        var s = new Sandbox();
        s.File("", "Users", "me", "AppData", "Local", "Programs", "PrismLauncher", "prismlauncher.exe");
        string[] d = ["Users", "me", "AppData", "Roaming", "PrismLauncher"];
        s.File("[General]\nInstanceDir=instances\nIconsDir=icons\n", [.. d, "prismlauncher.cfg"]);
        s.File("[General]\nConfigVersion=1.2\nname=\"All the Mods 9\"\niconKey=atm9\nnotes=line1\\nline2\ntotalTimePlayed=7200\nlastLaunchTime=1700000000000\nManagedPackName=ATM9\n[UI]\nname=wrong\n", [.. d, "instances", "ATM9", "instance.cfg"]);
        s.File("""{"components":[{"uid":"net.minecraft","version":"1.20.1"},{"uid":"net.minecraftforge","version":"47.2.0"}],"formatVersion":1}""", [.. d, "instances", "ATM9", "mmc-pack.json"]);
        s.File("InstanceType=OneSix\nname=Fabric Test\n", [.. d, "instances", "fab", "instance.cfg"]);
        s.File("""{"components":[{"uid":"net.minecraft","version":"26.1"},{"uid":"net.fabricmc.fabric-loader","cachedVersion":"0.16"}]}""", [.. d, "instances", "fab", "mmc-pack.json"]);
        s.File("x", [.. d, "instances", ".tmp", "instance.cfg"]);
        s.Dir([.. d, "instances", "not-an-instance"]);
        s.File("""{"formatVersion":"1","groups":{"Modpacks":{"hidden":false,"instances":["ATM9"]}}}""", [.. d, "instances", "instgroups.json"]);
        s.File("png", [.. d, "icons", "atm9.png"]);
        return (s, new PrismService(new FakeRegistry(), s.Paths));
    }

    [Fact]
    public void Reads_instances_with_loader_group_icon_and_playtime()
    {
        var (s, p) = Setup();
        using var _ = s;
        var inst = Assert.Single(p.FindInstalls());
        var all = PrismService.ReadInstances(inst);
        Assert.Equal(2, all.Count);
        var atm = all.Single(i => i.Id == "ATM9");
        Assert.Equal("All the Mods 9", atm.Name);
        Assert.Equal("Forge 1.20.1", atm.VersionLabel);
        Assert.Equal("Modpacks", atm.Group);
        Assert.Equal(TimeSpan.FromHours(2), atm.TotalPlayed);
        Assert.Equal("line1\nline2", atm.Notes);
        Assert.EndsWith("atm9.png", atm.IconPath);
        Assert.Equal("Fabric 26.1", all.Single(i => i.Id == "fab").VersionLabel);

        var scan = new PrismScanner(p).Scan(default);
        Assert.Equal(["--launch", "ATM9"], scan.Games.Single(g => g.PlatformId == "prism:ATM9").Launch.Args);
        Assert.Equal("Prism Launcher", scan.Launcher!.Name);
        Assert.Single(new PrismScanner(p).WatchFolders);
    }

    [Fact]
    public void Honours_a_moved_instance_folder_and_portable_copies()
    {
        var (s, p) = Setup();
        using var _ = s;
        var moved = s.Dir("D", "MC");
        s.File("InstanceDir=" + moved.Replace("\\", "/"), "Users", "me", "AppData", "Roaming", "PrismLauncher", "prismlauncher.cfg");
        Assert.Equal(moved, p.FindInstalls()[0].InstancesDir);

        var exe = s.File("", "Games", "Prism-portable", "prismlauncher.exe");
        s.File("", "Games", "Prism-portable", "portable.txt");
        var portable = new PrismService(new FakeRegistry(), s.Paths, () => exe).FindInstalls()[0];
        Assert.Equal(Path.GetDirectoryName(exe), portable.DataDir);
    }

    [Fact]
    public void Reads_worlds_servers_and_mods()
    {
        var (s, p) = Setup();
        using var _ = s;
        string[] g = ["Users", "me", "AppData", "Roaming", "PrismLauncher", "instances", "fab", "minecraft"];
        s.Bytes(new NbtWriter().Compound("Data").String("LevelName", "§aMy World").Int("GameType", 1).Long("LastPlayed", 1700000000000).Byte("hardcore", 0)
            .Compound("Version").String("Name", "26.1").End().End().DoneGzip(), [.. g, "saves", "New World", "level.dat"]);
        s.Bytes([1, 2, 3], [.. g, "saves", "broken", "level.dat"]);
        s.Bytes(new NbtWriter().CompoundList("servers", 3).String("name", "Hypixel").String("ip", "mc.hypixel.net").End().String("name", "evil").String("ip", "--dir").End()
            .String("name", "hidden").String("ip", "a.b").Byte("hidden", 1).End().Done(), [.. g, "servers.dat"]);
        var jar = s.File("", [.. g, "mods", "sodium-fabric-0.6.jar"]);
        File.Delete(jar);
        using (var z = System.IO.Compression.ZipFile.Open(jar, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("fabric.mod.json").Open())) w.Write("""{"id":"sodium","name":"Sodium","version":"0.6.0"}""");
        s.File("not a zip", [.. g, "mods", "lithium-1.2.jar.disabled"]);

        var i = PrismService.ReadInstances(p.FindInstalls()[0]).Single(x => x.Id == "fab");
        var d = PrismService.ReadDetails(i);

        var world = Assert.Single(d.Worlds);
        Assert.Equal(("My World", "New World", "Creative"), (world.Name, world.FolderName, world.GameMode));
        Assert.Equal("mc.hypixel.net", Assert.Single(d.Servers).Address);
        Assert.Equal(["lithium", "Sodium"], d.Mods.Select(m => m.Name));
        Assert.False(d.Mods[0].Enabled);

        var off = PrismService.SetModEnabled(d.Mods[1], false);
        Assert.True(File.Exists(jar + ".disabled") && !File.Exists(jar));
        PrismService.SetModEnabled(off, true);
        Assert.True(File.Exists(jar));
    }

    [Fact]
    public void Join_commands_are_safe_and_version_aware()
    {
        var (s, p) = Setup();
        using var _ = s;
        var i = p.FindInstalls()[0];
        Assert.Equal(["--launch", "ATM9", "--server", "play.example.com:25565"], PrismService.JoinServer(i, "ATM9", "play.example.com:25565").Args);
        Assert.Throws<ArgumentException>(() => PrismService.JoinServer(i, "ATM9", "--dir"));
        Assert.Throws<ArgumentException>(() => PrismService.JoinServer(i, "ATM9", "a b"));
        Assert.True(PrismService.AtLeast("1.20.1", 1, 20) && PrismService.AtLeast("26.1", 1, 20) && !PrismService.AtLeast("1.19.4", 1, 20) && !PrismService.AtLeast(null, 1, 20));
    }

    [Fact]
    public void Never_opens_the_accounts_file()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "src", "SleekHub.Core", "Minecraft", "PrismService.cs"));
        Assert.DoesNotContain("\"accounts.json\"", src);
    }

    private static string RepoRoot()
    {
        var d = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(d, "src", "SleekHub.Core"))) d = Path.GetDirectoryName(d)!;
        return d;
    }
}
