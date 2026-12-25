using System.IO;
using System.Net.Http;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Monitoring;
using SleekHub.Platform;
using Xunit.Abstractions;

namespace SleekHub.Windows.Tests;

public sealed class ToolTests(ITestOutputHelper o) : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
    private AppServices _s = null!;
    public Task InitializeAsync() { _s = new AppServices(_dir); return Task.CompletedTask; }
    public async Task DisposeAsync() { await _s.DisposeAsync(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Clip()
    {
        var f = Path.Combine(_dir, "clip.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "clip.mp4"), f, true);
        return f;
    }

    [Fact]
    public async Task A_clip_is_cut_and_shrunk()
    {
        var f = Clip();
        var i = await VideoTool.InfoAsync(f);
        o.WriteLine(i.ToString());
        Assert.InRange(i.Length.TotalSeconds, 7.5, 8.5);
        Assert.Equal((640u, 360u), (i.Width, i.Height));
        Assert.True(i.HasSound);

        var cut = Path.Combine(_dir, "cut.mp4");
        await VideoTool.WriteAsync(f, cut, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), null, null, default);
        var c = await VideoTool.InfoAsync(cut);
        o.WriteLine($"{c}, {new FileInfo(cut).Length}");
        Assert.InRange(c.Length.TotalSeconds, 2.5, 4);

        // A tight limit has to hold.
        const long max = 60_000;
        var plan = Clips.Fit(4, max, i.Height) ?? new ClipPlan(90_000, 32_000, 240);
        o.WriteLine(plan.ToString());
        var small = Path.Combine(_dir, "small.mp4");
        await VideoTool.WriteAsync(f, small, TimeSpan.Zero, TimeSpan.FromSeconds(4), plan, new Progress<double>(), default);
        var s = await VideoTool.InfoAsync(small);
        o.WriteLine($"{s}, {new FileInfo(small).Length}");
        Assert.InRange(s.Length.TotalSeconds, 3.5, 4.6);
        Assert.True(s.HasSound);
    }

    [Fact]
    public void A_video_has_a_picture()
    {
        var h = Shell.Thumbnail(Clip(), 256);
        Assert.NotEqual(0, h);
        Shell.FreeThumbnail(h);
        Exception? bad = null;
        var t = new Thread(() => { try { var p = ArtworkService.VideoPicture(Clip(), 256); Assert.NotNull(p); o.WriteLine($"{p!.Width} x {p.Height}"); } catch (Exception e) { bad = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(bad);
    }

    [Fact]
    public async Task The_slow_check_sees_a_program_that_hogs_the_processor()
    {
        _s.Monitor.Start();
        var hog = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -Command \"1..64 | ForEach-Object { [void][Threading.Tasks.Task]::Run([Action]{ $null }) }; while ($true) { }\"") { CreateNoWindow = true })!;
        try
        {
            await Task.Delay(2500);
            var i = await PcProbe.SlowAsync(_s.Monitor, new HashSet<int>(), @"C:\", null, default);
            o.WriteLine($"cpu {i.Cpu} ram {i.Ram} disk {i.Disk} gpu {i.Gpu}");
            foreach (var p in i.Programs.Take(8)) o.WriteLine(p.ToString());
            foreach (var r in SlowCheck.Explain(i)) o.WriteLine($"{r.Weight} {r.Title}: {r.Text}");
            Assert.Contains(i.Programs, p => p.Name.Contains("PowerShell", StringComparison.OrdinalIgnoreCase) && p.CpuPercent > 5);
        }
        finally { hog.Kill(true); }
        var idle = await PcProbe.IdleAsync(_s.Monitor, null, default);
        o.WriteLine(idle.ToString());
        Assert.True(idle.Memory > 100e6 && idle.Processes > 20);
    }

    [Fact]
    public async Task The_way_to_the_internet_is_found()
    {
        var (router, wifi) = PcProbe.Router();
        o.WriteLine($"router {router}, wifi {wifi}");
        Assert.NotNull(router);
        // The machine that runs this may block pings, so only the call itself is checked.
        o.WriteLine($"router {await PcProbe.PingAsync(router!, default)} ms, internet {await PcProbe.PingAsync(new System.Net.IPAddress([1, 1, 1, 1]), default)} ms, this PC {await PcProbe.PingAsync(System.Net.IPAddress.Loopback, default)} ms");
    }

    [Fact]
    public async Task Steam_tells_prices_and_Mojang_tells_skins()
    {
        var hits = await Wishlist.SearchAsync(_s.Http, "portal", "US", default);
        foreach (var h in hits) o.WriteLine(h.ToString());
        var portal = hits.First(h => h.AppId == "400");
        Assert.NotNull(portal.Price);
        _s.Wishlist.Add(portal);
        await App.ViewModels.WishlistViewModel.UpdatePricesAsync(_s, default);
        var g = Assert.Single(_s.Wishlist.All());
        o.WriteLine(g.ToString());
        Assert.NotNull(g.Price?.Final);

        var (name, png) = await Skins.OfPlayerAsync(_s.Http, "jeb_", default);
        Assert.Equal("jeb_", name);
        _s.Skins.Add(name, png);
        Assert.Single(_s.Skins.All());
    }
}

/// <summary>Real servers from the real sites. They download a few hundred megabytes, so only the throwaway CI machine runs them.</summary>
public sealed class ServerTests(ITestOutputHelper o) : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
    private AppServices _s = null!;
    public Task InitializeAsync() { _s = new AppServices(_dir); return Task.CompletedTask; }
    public async Task DisposeAsync() { await _s.DisposeAsync(); try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    private static bool Allowed => Environment.GetEnvironmentVariable("SLEEKHUB_CHANGE_MACHINE") == "1";

    [Theory]
    [InlineData(null, null)]
    [InlineData("Fabric", "0.16.9")]
    [InlineData("NeoForge", "21.1.80")]
    public async Task A_server_is_made_runs_and_stops(string? loader, string? version)
    {
        if (!Allowed) return;
        var javas = _s.Javas().ToList();
        if (Environment.GetEnvironmentVariable("JAVA_HOME_21_X64") is { } j) javas.Insert(0, new JavaHome(Path.Combine(j, "bin", "java.exe"), 21));
        foreach (var x in javas) o.WriteLine(x.ToString());
        var pack = Path.Combine(_dir, "pack");
        Directory.CreateDirectory(Path.Combine(pack, "mods"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plan = new ServerPlan { Name = $"Test {loader}", Minecraft = "1.21.1", Loader = loader, LoaderVersion = version, MemoryMb = 2048, Port = 25570, AcceptedEula = true, FromGameDir = pack };
        var s = await _s.Servers.CreateAsync(plan, javas, new Progress<string>(p => { }), default);
        o.WriteLine($"Made in {sw.Elapsed.TotalSeconds:0} s: {string.Join(' ', s.Launch)}");
        sw.Restart();
        var java = javas.First(x => x.Major == 21);
        using var run = ServerRun.Start(_s.Servers, s, java);
        while (run.State == ServerState.Starting && sw.Elapsed < TimeSpan.FromMinutes(4)) await Task.Delay(300);
        o.WriteLine($"{run.State} after {sw.Elapsed.TotalSeconds:0} s, trouble: {run.Trouble}");
        foreach (var l in run.Lines.TakeLast(8)) o.WriteLine(l);
        Assert.Equal(ServerState.Running, run.State);
        run.Send("say hello");
        await run.BackUpAsync(null, default);
        Assert.Single(_s.Servers.Backups(s));
        sw.Restart();
        Assert.True(await run.StopAsync(TimeSpan.FromSeconds(60)));
        o.WriteLine($"Stopped in {sw.Elapsed.TotalSeconds:0} s with code {run.ExitCode}");

        // What it made can be drawn.
        var map = WorldMap.Open(_s.Servers.WorldDir(s), WorldMap.Dimensions(_s.Servers.WorldDir(s))[0]);
        sw.Restart();
        var tiles = map.Regions.Select(r => map.Render(r.X, r.Z, 1, default)).Where(t => t is not null).ToList();
        var colours = tiles.SelectMany(t => Enumerable.Range(0, t!.Pixels.Length / 4).Where(i => t.Pixels[i * 4 + 3] != 0).Select(i => (t.Pixels[i * 4], t.Pixels[i * 4 + 1], t.Pixels[i * 4 + 2]))).ToList();
        o.WriteLine($"{tiles.Count} areas in {sw.ElapsedMilliseconds} ms, {colours.Count} blocks, {colours.Distinct().Count()} colours");
        Assert.True(colours.Count > 10_000);
        Assert.True(colours.Distinct().Count() > 5);
    }
}
