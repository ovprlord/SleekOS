using System.Buffers.Binary;
using System.Text;
using SleekHub.Core.CounterStrike;
using SleekHub.Core.Data;
using SleekHub.Core.Games;

namespace SleekHub.Core.Tests;

public sealed class CounterStrikeTests
{
    // The expected values come from the csgo-sharecode library, not from this code.
    private const string New1 = "CSvbPubOq37zTGqtsPTP5QTrp5CB4xFXiKRLfzJsm49ZRe", New2 = "CSEmvxAcDp7PGaDJFJCVYURMLnU83T8cfwMAwr7oaCcBrC";
    private static readonly Crosshair First = new()
    {
        Style = 2, Dot = true, Red = 255, Green = 0, Blue = 0, Gap = 0, Length = 5, Thickness = 1, SpreadLimit = 181, SplitDistance = 3, InnerSplitAlpha = 100, OuterSplitAlpha = 35, SplitRatio = 0, ScreenHeight = 768,
    };
    private static readonly Crosshair Second = First with
    {
        Style = 4, Dot = false, FollowRecoil = true, TStyle = true, Outline = 1, Red = 12, Green = 250, Blue = 99, Alpha = 200, OutlineAlpha = 128, Gap = -3, Length = 12, Thickness = 3, SplitDistance = 9,
        ScreenHeight = 1440, ScopeDotScale = 150, ScopeDotUsesColor = true,
    };

    [Fact]
    public void TodaysCodesAreReadAndWritten()
    {
        Assert.Equal(new ReadCrosshair(First, false, false), CrosshairCode.Read(New1));
        Assert.Equal(new ReadCrosshair(Second, false, false), CrosshairCode.Read($"  {New2}\r\n"));
        Assert.Equal(New1, CrosshairCode.Write(First));
        Assert.Equal(New2, CrosshairCode.Write(Second));
    }

    [Fact]
    public void OldCodesBecomeNewOnes()
    {
        var pixels = Second with { Gap = 4, OuterSplitAlpha = 50, OutlineAlpha = 255, ScopeDotScale = 100, ScopeDotUsesColor = false };
        Assert.Equal(new ReadCrosshair(pixels, true, false), CrosshairCode.Read("CSGO-fhpmJ-yDpdh-Ry9Om-6n4Tq-taZXC"));
        Assert.Equal(new ReadCrosshair(pixels with { Outline = 2 }, true, false), CrosshairCode.Read("CSGO-Fwy6V-jtRZ8-pGN7Q-BFMk9-yrBbC"));
        var go = CrosshairCode.Read("CSGO-jvnbx-S3xFK-iEJXD-Y27Nd-AO6FP")!;
        Assert.True(go.Old && go.Rough);
        // Colour 2 is the old yellow, whatever the custom colour says. Size 2 is 4.5 pixels on a 1080 screen.
        Assert.Equal((250, 250, 50, 250), (go.Crosshair.Red, go.Crosshair.Green, go.Crosshair.Blue, go.Crosshair.Alpha));
        Assert.Equal((4, 5, 2, 2, 1, false, false), (go.Crosshair.Style, go.Crosshair.Length, go.Crosshair.Thickness, go.Crosshair.Gap, go.Crosshair.Outline, go.Crosshair.Dot, go.Crosshair.TStyle));
        Assert.Equal(go.Crosshair, CrosshairCode.Read(CrosshairCode.Write(go.Crosshair))!.Crosshair);
    }

    [Theory]
    [InlineData(null), InlineData(""), InlineData("CS"), InlineData("hello"), InlineData("CSGO-aaaaa-aaaaa-aaaaa-aaaaa-aaaaa"), InlineData("CSvbPubOq37zTGqtsPTP5QTrp5CB4xFXiKRLfzJsm49ZRf"),
     InlineData("CS99999999999999999999999999999999999999999999"), InlineData("CSvbPubOq37zTGqtsPTP5QTrp5CB4xFXiKRLfzJsm49ZR!")]
    public void OtherTextIsNotACrosshair(string? s) => Assert.Null(CrosshairCode.Read(s));

    [Fact]
    public void ACrosshairAsCommands()
    {
        var c = Second.Commands();
        Assert.Contains("cl_crosshair_gap -3;", c);
        Assert.Contains("cl_crosshair_dynamic_splitalpha_outermod 0.35;", c);
        Assert.Contains("cl_ironsight_dot_scale 1.5;", c);
        Assert.DoesNotContain("\n", c);
    }

    [Fact]
    public void SavedCrosshairs()
    {
        using var b = new Sandbox();
        var s = new CrosshairStore(new Database(Path.Combine(b.Root, "t.db")));
        var id = s.Add("  ", New1);
        s.Add("a", New2);
        s.Rename(id, "Best");
        s.Change(id, New2);
        var best = s.All().Last();
        Assert.Equal((id, "Best", New2), (best.Id, best.Name, best.Code));
        s.Remove(id);
        Assert.Single(s.All());
        s.Restore(best);
        Assert.Equal(best, s.All().Last());
    }

    [Fact]
    public void PracticeCommands()
    {
        var l = new Practice { Ammo = false, Bots = PracticeBots.Standing }.Commands();
        Assert.Equal("sv_cheats 1", l[0]);
        Assert.Contains("bot_stop 1", l);
        Assert.DoesNotContain("sv_infinite_ammo 1", l);
        Assert.DoesNotContain("bot_kick", l);
        Assert.Equal("-console -novid -freq 240", LaunchChoices.Build(["novid", "console"], 240));
        Assert.Equal("", LaunchChoices.Build([], null));
    }

    private static CsFiles Pc(Sandbox b, bool game = true)
    {
        string[] steam = ["Program Files (x86)", "Steam"];
        b.File("\"libraryfolders\"{}", [.. steam, "steamapps", "libraryfolders.vdf"]);
        if (game)
        {
            b.File("\"AppState\"{\"appid\" \"730\" \"installdir\" \"Counter-Strike Global Offensive\"}", [.. steam, "steamapps", "appmanifest_730.acf"]);
            b.Dir([.. steam, "steamapps", "common", "Counter-Strike Global Offensive", "game", "csgo", "cfg"]);
            b.File("volume 1", [.. steam, "userdata", "42", "730", "local", "cfg", "cs2_user_convars_0_slot0.vcfg"]);
            b.File("keys", [.. steam, "userdata", "42", "730", "local", "cfg", "cs2_user_keys_0_slot0.vcfg"]);
            b.File("\"UserLocalConfigStore\"{\"friends\"{\"PersonaName\" \"Kim\"}\"Software\"{\"Valve\"{\"Steam\"{\"apps\"{\"730\"{\"LaunchOptions\" \"-novid +fps_max 0\"}}}}}}", [.. steam, "userdata", "42", "config", "localconfig.vdf"]);
        }
        return new CsFiles(new SteamScanner(new FakeRegistry(), b.Paths), Path.Combine(b.Root, "copies"));
    }

    [Fact]
    public void WithoutTheGame()
    {
        using var b = new Sandbox();
        var f = new CsFiles(new SteamScanner(new FakeRegistry(), b.Paths), Path.Combine(b.Root, "copies"));
        Assert.Null(f.Game());
        Assert.Empty(f.Accounts());
        Assert.Empty(f.LaunchOptions());
        Assert.Empty(f.Profiles());
        Assert.Null(Pc(b, false).Game());
    }

    [Fact]
    public void SettingsAreCopiedAndComeBack()
    {
        using var b = new Sandbox();
        var f = Pc(b);
        var a = Assert.Single(f.Accounts());
        Assert.Equal("Kim", a.Name);
        Assert.Equal(("Kim", "-novid +fps_max 0"), Assert.Single(f.LaunchOptions()));
        var p = f.Save(a, @"..\Ranked: main");
        Assert.Equal(("Ranked main", 2), (p.Name, p.Files));
        Assert.True(SafeIo.IsInside(p.Dir, Path.Combine(b.Root, "copies")));
        var live = Path.Combine(a.Dir, "cs2_user_convars_0_slot0.vcfg");
        File.WriteAllText(live, "volume 9");
        var kept = f.Load(p, a)!;
        Assert.Equal("volume 1", File.ReadAllText(live));
        Assert.Equal("volume 9", File.ReadAllText(Path.Combine(kept.Dir, "cs2_user_convars_0_slot0.vcfg")));
        Assert.Equal("Before Ranked main", kept.Name);
        Assert.Equal(["Ranked main", "Before Ranked main"], f.Profiles().Select(x => x.Name));
        f.Load(f.Profiles()[1], a);
        Assert.Equal("volume 9", File.ReadAllText(live));
        Assert.Equal("Old", f.Rename(kept, "Old").Name);
        Assert.Throws<IOException>(() => f.Load(p with { Dir = b.Root }, a));
    }

    [Fact]
    public void ThePracticeFileNeverReplacesSomeoneElses()
    {
        using var b = new Sandbox();
        var g = Pc(b).Game()!;
        CsFiles.WritePractice(g, new Practice());
        CsFiles.WritePractice(g, new Practice { Heal = true });
        Assert.Contains("sv_regeneration_force_on 1", File.ReadAllText(CsFiles.PracticePath(g)));
        File.WriteAllText(CsFiles.PracticePath(g), "mine");
        Assert.Throws<IOException>(() => CsFiles.WritePractice(g, new Practice()));
        Assert.Equal("mine", File.ReadAllText(CsFiles.PracticePath(g)));
    }

    private static byte[] DemoBytes(string map, float seconds)
    {
        static byte[] Str(int field, string s) { var b = Encoding.UTF8.GetBytes(s); return [(byte)(field << 3 | 2), (byte)b.Length, .. b]; }
        byte[] head = [.. Str(1, "PBDEMS2"), 0x10, 0x80, 0x71, .. Str(3, "Valve server"), .. Str(5, map)];
        var sec = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(sec, seconds);
        byte[] info = [0x0D, .. sec, 0x10, 0x40];
        byte[] first = [1, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, (byte)head.Length, .. head, 7, 0, 3, 1, 2, 3];
        var at = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(at, 16 + first.Length);
        return [.. "PBDEMS2\0"u8, .. at, .. first, 2, 0x40, (byte)info.Length, .. info];
    }

    [Fact]
    public void Recordings()
    {
        using var b = new Sandbox();
        var g = Pc(b).Game()!;
        Directory.CreateDirectory(Path.Combine(g, "replays"));
        var whole = DemoBytes("de_mirage", 2345.5f);
        File.WriteAllBytes(Path.Combine(g, "replays", "match730_1.dem"), whole);
        File.WriteAllText(Path.Combine(g, "replays", "match730_1.dem.info"), "x");
        File.WriteAllText(Path.Combine(g, "other.dem"), "not one");
        var l = CsFiles.Demos(g);
        Assert.Equal(2, l.Count);
        var d = l.Single(x => x.Info is not null);
        Assert.Equal(new DemoInfo("de_mirage", "Valve server", TimeSpan.FromSeconds(2345.5)), d.Info);
        Assert.Equal("playdemo \"replays/match730_1\"", d.Command);
        var f = CsFiles.RenameDemo(d, "Great / game");
        Assert.True(File.Exists(f) && File.Exists(f + ".info") && Path.GetFileName(f) == "Great  game.dem");
        Assert.Throws<IOException>(() => CsFiles.RenameDemo(l.Single(x => x.Info is null), "///"));
        // Cut off or damaged anywhere, it must never throw.
        for (var i = 0; i < whole.Length; i++)
        {
            DemoFile.Read(new MemoryStream(whole[..i]));
            var bad = whole.ToArray();
            bad[i] = 0xFF;
            DemoFile.Read(new MemoryStream(bad));
        }
        Assert.Equal(new DemoInfo("de_mirage", "Valve server", null), DemoFile.Read(new MemoryStream(whole[..^10])));
    }
}
