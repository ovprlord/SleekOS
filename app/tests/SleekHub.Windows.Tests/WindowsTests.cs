using System.IO;
using System.Net.Http;
using Microsoft.Win32;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Changes;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;
using SleekHub.Platform;
using Xunit.Abstractions;

namespace SleekHub.Windows.Tests;

/// <summary>
/// Runs against real Windows. Tests in the "Changes" class really change the machine and put it back, so they only run where
/// SLEEKHUB_CHANGE_MACHINE=1 is set (the throwaway CI machine).
/// </summary>
public sealed class ReadOnlyTests(ITestOutputHelper o) : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
    private AppServices _s = null!;
    public Task InitializeAsync() { _s = new AppServices(_dir); return Task.CompletedTask; }
    public async Task DisposeAsync() { await _s.DisposeAsync(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>A program that runs already when its game is added has to be noticed, and a launcher that is turned off keeps its games to itself.</summary>
    [Fact]
    public async Task A_game_added_while_it_runs_is_tracked()
    {
        var exe = Path.Combine(_dir, "Late Game.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "-n 90 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            _s.Settings.Update(s => (s.ScanOnStartup, s.WatchLibraries) = (false, false));
            _s.Library.Start();
            await Task.Delay(9000); // two looks at the running programs, neither of which knows the game
            Assert.Empty(_s.Library.Running);
            _s.Games.AddManual("Late Game", new(LaunchKind.Executable, exe), null, []);
            _s.Library.Reload();
            for (var i = 0; i < 60 && _s.Library.Running.Count == 0; i++) await Task.Delay(250);
            var r = Assert.Single(_s.Library.Running);
            Assert.InRange(r.Played, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(60));
            var before = Awake.Now;
            await Task.Delay(500);
            Assert.InRange(Awake.Now - before, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(10));
            _s.Library.SetPlatform(GamePlatform.Manual, false);
            Assert.Empty(_s.Library.Games);
            _s.Library.SetPlatform(GamePlatform.Manual, true);
            Assert.Single(_s.Library.Games);
        }
        finally { p.Kill(); await p.WaitForExitAsync(); }
    }

    [Fact]
    public void Every_scan_can_read_this_PC()
    {
        var f = _s.NewFindingScanner();
        var all = f.StartupFindings().Concat(f.PowerFindings()).Concat(f.SuggestionFindings()).Concat(f.ServiceFindings()).Concat(f.FeatureFindings()).Concat(f.AppFindings()).Concat(f.BackgroundFindings()).Concat(f.CleanupFindings(_s.Cleaner, default)).ToList();
        foreach (var x in all) o.WriteLine($"{x.Category} | {x.Name} | {x.Status}");
        Assert.Empty(f.Problems);
        Assert.NotEmpty(all);
        var safety = SafetyContext.FromSystem();
        Assert.All(all.Where(x => x.Op is not null), x => SafetyPolicy.Validate(x.Op!, safety)); // everything offered is something the policy allows
    }

    [Fact]
    public void Store_apps_power_plans_and_startup_are_readable()
    {
        var apps = _s.StoreApps.List();
        o.WriteLine($"{apps.Count} Store apps");
        Assert.NotEmpty(apps);
        var plans = Power.Plans();
        foreach (var p in plans) o.WriteLine($"{p.Name} {p.Active}");
        Assert.Single(plans, p => p.Active);
        Assert.All(plans, p => Assert.False(string.IsNullOrWhiteSpace(p.Name)));
        foreach (var e in _s.Startup.List()) o.WriteLine($"{e.Name} | {e.ProtectedReason ?? "can stop"} | {e.Command}");
        Assert.All(_s.Startup.List().Where(e => e.Name == "SecurityHealth"), e => Assert.NotNull(e.ProtectedReason));
    }

    [Fact]
    public async Task Sensors_report_plausible_numbers()
    {
        using var lease = _s.Monitor.NeedProcesses();
        _s.Monitor.Start();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 240 && (_s.Monitor.History.Count < 4 || _s.Monitor.Processes.Count == 0); i++) await Task.Delay(250);
        o.WriteLine($"Ready after {sw.ElapsedMilliseconds} ms");
        var m = _s.Monitor.Latest!;
        o.WriteLine(m.ToString());
        o.WriteLine(_s.Monitor.Info!.ToString());
        Assert.InRange(m.CpuPercent!.Value, 0, 100);
        Assert.InRange(m.RamPercent!.Value, 1, 100);
        Assert.NotNull(m.DiskPercent);
        Assert.NotNull(m.NetDownBytes);
        Assert.Contains(_s.Monitor.Processes, p => p.Pid == Environment.ProcessId);
    }

    [Fact]
    public void CurseForge_key_is_stored_encrypted()
    {
        _s.CurseForgeKey = "not-a-real-key";
        Assert.Equal("not-a-real-key", _s.CurseForgeKey);
        Assert.DoesNotContain("not-a-real-key", _s.Settings.Current.CurseForgeKeyProtected);
    }
}

[Trait("Kind", "Live")]
public sealed class LiveModrinthTests(ITestOutputHelper o)
{
    [Fact]
    public async Task Search_install_with_dependencies_identify_update_and_roll_back()
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SleekHub/" + AppServices.Version);
        var dir = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
        var log = new FileLog(Path.Combine(dir, "log.txt"));
        var source = new ModrinthSource(http);
        var mods = new ModManager([source], http, Path.Combine(dir, "backups"), log);
        var target = new MinecraftTarget("Test", Path.Combine(dir, "game"), "1.21.1", "Fabric", false);

        var found = await source.SearchAsync("sodium", ContentKind.Mod, target, 0, default);
        var sodium = Assert.Single(found, p => p.Slug == "sodium");
        var menu = (await source.SearchAsync("mod menu", ContentKind.Mod, target, 0, default)).First(p => p.Slug == "modmenu");
        var plan = await mods.PlanAsync(menu, ContentKind.Mod, target, [], true, default);
        foreach (var s in plan.Steps) o.WriteLine($"{s.Project.Title} {s.File.VersionName} dependency={s.IsDependency}");
        Assert.True(plan.Steps.Count > 1, "Mod Menu needs Fabric API");
        Assert.Empty(plan.Problems);
        await mods.InstallAsync(plan, target, null, default);

        // An older Sodium, so there is something to update.
        var files = await source.FilesAsync(sodium.Id, ContentKind.Mod, target, default);
        Assert.True(files.Count > 1);
        var tmp = await mods.DownloadAsync(files[^1], target.Folder(ContentKind.Mod), default);
        File.Move(tmp, Path.Combine(target.Folder(ContentKind.Mod), files[^1].FileName));
        var jars = Directory.GetFiles(target.Folder(ContentKind.Mod), "*.jar");
        var inv = await mods.IdentifyAsync(jars, default);
        Assert.Equal(jars.Length, inv.Known.Count);
        var (updates, problems) = await mods.FindUpdatesAsync(inv.Known, target, true, default);
        Assert.Empty(problems);
        var u = Assert.Single(updates, x => x.Current.ProjectId == sodium.Id);
        o.WriteLine($"{u.Title}: {u.Current.VersionName} -> {u.New.VersionName}");
        var r = await mods.UpdateAsync([u], target, null, default);
        Assert.Equal((1, 0), (r.Updated, r.Failures.Count));
        Assert.False(File.Exists(u.Path));
        Assert.Empty(mods.RollBack(r.Batch!));
        Assert.True(File.Exists(u.Path));
        Directory.Delete(dir, true);
    }
}

[Trait("Kind", "Changes")]
public sealed class ChangesTests(ITestOutputHelper o)
{
    private static bool Allowed => Environment.GetEnvironmentVariable("SLEEKHUB_CHANGE_MACHINE") == "1";

    [Fact]
    public async Task Registry_service_startup_and_power_changes_apply_and_undo_exactly()
    {
        if (!Allowed) return;
        var dir = Path.Combine(Path.GetTempPath(), "sleekhub-" + Guid.NewGuid().ToString("N"));
        await using var s = new AppServices(dir);
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using (var k = Registry.CurrentUser.CreateSubKey(run)) k.SetValue("SleekHubTestEntry", @"%windir%\notepad.exe /x", RegistryValueKind.ExpandString);

        var f = s.NewFindingScanner();
        var picks = f.StartupFindings().Where(x => x.Name == "SleekHubTestEntry").Concat(f.SuggestionFindings()).Concat(f.ServiceFindings().Take(2)).ToList();
        var other = Power.Plans().FirstOrDefault(p => !p.Active);
        var requests = picks.Select(x => x.Request!).ToList();
        if (other is not null) requests.Add(new ChangeRequest("Plan", "", "Power", RiskLevel.Low, new PowerSchemeOp(other.Id, other.Name)));
        var before = requests.Select(r => Capture(r.Op)).ToList();

        var done = await s.Changes.ApplyAsync(requests);
        foreach (var d in done) o.WriteLine($"{d.Title}: {d.Status} {d.Error} {d.Note}");
        Assert.All(done, d => Assert.True(d.IsActive, d.Title + ": " + d.Error));
        using (var k = Registry.CurrentUser.OpenSubKey(run)!) Assert.Null(k.GetValue("SleekHubTestEntry"));

        var undone = await s.Changes.UndoAsync(done);
        foreach (var d in undone) o.WriteLine($"{d.Title}: {d.Status} {d.Error}");
        Assert.All(undone, d => Assert.Equal(ChangeStatus.Undone, d.Status));
        Assert.Equal(before, requests.Select(r => Capture(r.Op)).ToList());
        using (var k = Registry.CurrentUser.OpenSubKey(run, true)!)
        {
            Assert.Equal(RegistryValueKind.ExpandString, k.GetValueKind("SleekHubTestEntry"));
            Assert.Equal(@"%windir%\notepad.exe /x", k.GetValue("SleekHubTestEntry", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            k.DeleteValue("SleekHubTestEntry");
        }
        string Capture(ChangeOp op) => new SystemOps(SafetyContext.FromSystem(), s.Log).Capture(op);
    }

    /// <summary>The real helper process, over the real pipe. This account is already an administrator, so Windows shows no prompt here.</summary>
    [Fact]
    public async Task Administrator_helper_applies_a_batch_and_refuses_what_policy_forbids()
    {
        if (!Allowed) return;
        var exe = Path.Combine(AppContext.BaseDirectory, "SleekHub.exe");
        var ops = new SystemOps(SafetyContext.FromSystem(), new FileLog(Path.Combine(Path.GetTempPath(), "sleekhub-test.log")));
        var good = new FindingScanner(null!, null!, new FileLog(Path.Combine(Path.GetTempPath(), "sleekhub-test.log"))).SuggestionFindings().First(f => f.Op!.RequiresAdmin).Op!;
        var bad = new ServiceStartOp("WinDefend", ServiceStart.Disabled);
        var was = ops.Capture(good);
        var r = await SystemOps.RunElevatedAsync(new WorkBatch([new WorkItem(1, WorkKind.Apply, good, null), new WorkItem(2, WorkKind.Apply, bad, null)], false, ops.CurrentUserSid, ""), exe, default);
        foreach (var x in r.Results) o.WriteLine($"{x.Id} {x.Ok} {x.Error}");
        Assert.True(r.Results.Single(x => x.Id == 1).Ok);
        Assert.False(r.Results.Single(x => x.Id == 2).Ok);
        Assert.True(ops.IsApplied(good));
        r = await SystemOps.RunElevatedAsync(new WorkBatch([new WorkItem(3, WorkKind.Undo, good, was)], false, ops.CurrentUserSid, ""), exe, default);
        Assert.True(r.Results.Single().Ok, r.Results.Single().Error);
        Assert.Equal(was, ops.Capture(good));
    }
}
