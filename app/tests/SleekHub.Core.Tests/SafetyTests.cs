using System.Text.Json;
using SleekHub.Core.Changes;
using SleekHub.Core.Cleanup;
using SleekHub.Core.Data;

namespace SleekHub.Core.Tests;

public class DriverSafetyTests
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly SafetyContext Ctx = new("/backup", "/machine-backup", "/startup", "/common-startup");

    [Theory]
    [InlineData("NVIDIA GeForce Experience")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation\NvContainer\nvcontainer.exe")]
    [InlineData("AMDNoiseSuppression")]
    [InlineData(@"C:\Program Files\AMD\CNext\CNext\RadeonSoftware.exe")]
    [InlineData("igfxEM.exe")]
    [InlineData("AppUp.IntelGraphicsExperience_8j3eq9eme6ctt")]
    [InlineData("NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj")]
    [InlineData("AdvancedMicroDevicesInc-2.AMDRadeonSoftware")]
    [InlineData("RtkAudUService")]
    [InlineData(@"C:\Windows\System32\drivers\foo.sys")]
    [InlineData(@"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf\x.dll")]
    [InlineData("DTS Audio")]
    public void Driver_software_is_recognised(string text) => Assert.True(SafetyPolicy.IsDriverRelated(text));

    [Theory]
    [InlineData("Discord")] [InlineData("Spotify")] [InlineData("Steam")] [InlineData("EpicGamesLauncher")] [InlineData("com.squirrel.Teams.Teams")] [InlineData("Microsoft.BingNews")]
    public void Normal_software_is_not_mistaken_for_a_driver(string text) => Assert.Null(SafetyPolicy.ProtectedReason(text));

    public static TheoryData<string> Denied => new(Ops.Keys);

    private static readonly Dictionary<string, ChangeOp> Ops = new()
    {
        ["nvidia startup"] = new RegistryValueOp(RegRoot.LocalMachine, Run, "NvBackend", RegData.Missing),
        ["amd startup"] = new RegistryValueOp(RegRoot.CurrentUser, Run, "AMDNoiseSuppression", RegData.Missing),
        ["realtek startup"] = new RegistryValueOp(RegRoot.LocalMachine, Run, "RtkAudUService", RegData.Missing),
        ["defender tray"] = new RegistryValueOp(RegRoot.LocalMachine, Run, "SecurityHealth", RegData.Missing),
        ["add startup"] = new RegistryValueOp(RegRoot.CurrentUser, Run, "x", new RegData(true, Text: "calc.exe")),
        ["nvidia service"] = new ServiceStartOp("NVDisplay.ContainerLocalSystem", ServiceStart.Manual),
        ["nvidia kernel driver"] = new ServiceStartOp("nvlddmkm", ServiceStart.Disabled),
        ["amd kernel driver"] = new ServiceStartOp("amdkmdag", ServiceStart.Manual),
        ["defender service"] = new ServiceStartOp("WinDefend", ServiceStart.Disabled),
        ["firewall service"] = new ServiceStartOp("mpssvc", ServiceStart.Manual),
        ["update service"] = new ServiceStartOp("wuauserv", ServiceStart.Disabled),
        ["allowed service, wrong mode"] = new ServiceStartOp("Fax", ServiceStart.Disabled),
        ["driver update policy"] = new RegistryValueOp(RegRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", RegData.Dword(1)),
        ["gpu scheduling"] = new RegistryValueOp(RegRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", RegData.Dword(2)),
        ["defender policy"] = new RegistryValueOp(RegRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware", RegData.Dword(1)),
        ["nvidia panel app"] = new RemoveAppOp("NVIDIACorp.NVIDIAControlPanel_1_x64__56jybvy8sckqj", "NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj", "NVIDIACorp.NVIDIAControlPanel"),
        ["store"] = new RemoveAppOp("Microsoft.WindowsStore_1_x64__8wekyb3d8bbwe", "Microsoft.WindowsStore_8wekyb3d8bbwe", "Microsoft.WindowsStore"),
        ["name mismatch"] = new RemoveAppOp("Microsoft.WindowsStore_1_x64__8wekyb3d8bbwe", "Microsoft.BingNews_8wekyb3d8bbwe", "Microsoft.BingNews"),
        ["feature"] = new OptionalFeatureOp("Windows-Defender-Default-Definitions"),
        ["feature injection"] = new OptionalFeatureOp("TFTP /Remove"),
        ["background deny nvidia"] = new RegistryListOp(RegRoot.LocalMachine, SafetyPolicy.AppPrivacyKey, SafetyPolicy.BackgroundDenyList, "NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj"),
        ["shortcut elsewhere"] = new StartupShortcutOp("/Windows/System32/kernel32.dll", "/backup/x", false),
        ["shortcut nvidia"] = new StartupShortcutOp("/startup/NVIDIA Broadcast.lnk", "/backup/x", false),
        ["all-users shortcut into a user folder"] = new StartupShortcutOp("/common-startup/a.lnk", "/backup/a.lnk", true),
        ["shortcut backup escape"] = new StartupShortcutOp("/startup/a.lnk", "/backup/../etc/x", false),
    };

    [Theory, MemberData(nameof(Denied))]
    public void Is_refused(string name) => Assert.Throws<SafetyException>(() => SafetyPolicy.Validate(Ops[name], Ctx));

    [Fact]
    public void Allowed_changes_pass()
    {
        ChangeOp[] ok = [new RegistryValueOp(RegRoot.CurrentUser, Run, "Discord", RegData.Missing), new ServiceStartOp("MapsBroker", ServiceStart.Manual), new OptionalFeatureOp("SMB1Protocol"),
            new RemoveAppOp("Microsoft.BingNews_1_x64__8wekyb3d8bbwe", "Microsoft.BingNews_8wekyb3d8bbwe", "Microsoft.BingNews"), new StartupShortcutOp("/startup/a.lnk", "/backup/a.lnk", false),
            .. SafetyPolicy.Policies.Select(p => new RegistryValueOp(p.Root, p.Key, p.Name, RegData.Dword(1)))];
        foreach (var o in ok) SafetyPolicy.Validate(o, Ctx);
    }

    [Fact]
    public void No_policy_or_service_on_the_allowlists_touches_drivers_updates_or_security()
    {
        string[] bad = ["WindowsUpdate", "Defender", "Firewall", "GraphicsDrivers", "DriverSearching", "DeviceInstall"];
        Assert.All(SafetyPolicy.Policies, p => Assert.DoesNotContain(bad, b => p.Key.Contains(b, StringComparison.OrdinalIgnoreCase)));
        Assert.All(SafetyPolicy.OptionalServices, s => Assert.Null(SafetyPolicy.ProtectedReason(s.Key, s.Value.Name)));
        Assert.All(SafetyPolicy.RemovableApps.Where(a => !a.NeverOffer), a => Assert.False(SafetyPolicy.IsDriverRelated(a.Package)));
    }
}

public class CleanupTests
{
    [Fact]
    public void Cleans_old_temp_files_but_not_new_ones_links_or_driver_caches()
    {
        using var s = new Sandbox();
        string[] t = ["Users", "me", "AppData", "Local", "Temp"];
        var old = s.File(new string('x', 1000), [.. t, "a", "old.tmp"]);
        var fresh = s.File("x", [.. t, "new.tmp"]);
        var driver = s.File("x", [.. t, "NVIDIA", "installer.exe"]);
        var doc = s.File("precious", "Users", "me", "Documents", "thesis.docx");
        s.File("x", "Users", "me", "AppData", "Local", "NVIDIA", "DXCache", "shader.bin");
        s.File("x", "Users", "me", "AppData", "Local", "D3DSCache", "shader.bin");
        Directory.CreateSymbolicLink(Path.Combine(s.Paths.Temp, "link"), Path.GetDirectoryName(doc)!);
        foreach (var f in new[] { old, driver, doc }) { File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-9)); }
        var c = new Cleaner(s.Paths);
        Assert.DoesNotContain(c.Targets().SelectMany(x => x.Roots), r => r.Contains("NVIDIA") || r.Contains("D3DSCache"));
        Assert.False(c.IsAllowedRoot(Path.Combine(s.Paths.LocalAppData, "D3DSCache")));

        // Creation time cannot be back-dated on Linux, so age is tested through the write time alone there.
        var target = c.Targets().Single(x => x.Id == "temp") with { MinAge = TimeSpan.Zero };
        Assert.DoesNotContain(c.Scan(c.Targets().Single(x => x.Id == "temp"), default).Files, f => f.Path == fresh);
        var scan = c.Scan(target, default);
        Assert.DoesNotContain(scan.Files, f => f.Path == driver || f.Path.Contains("thesis"));
        var r = c.Clean(scan, null, default);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(doc) && File.Exists(driver));
        Assert.True(r.FreedBytes >= 1000);
    }

    [Fact]
    public void Refuses_roots_outside_app_data_and_odd_temp_folders()
    {
        using var s = new Sandbox();
        Assert.False(new Cleaner(s.Paths).IsAllowedRoot(s.Dir("Users", "me", "Documents")));
        var odd = new Cleaner(s.Paths with { Temp = s.Dir("Users", "me", "Documents") });
        Assert.DoesNotContain(odd.Targets(), t => t.Id == "temp");
    }

    [Fact]
    public void Will_not_delete_through_a_folder_swapped_for_a_link()
    {
        using var s = new Sandbox();
        string[] t = ["Users", "me", "AppData", "Local", "Temp"];
        var victim = s.File("keep", "Users", "me", "Documents", "x.txt");
        s.File("junk", [.. t, "d", "x.txt"]);
        var c = new Cleaner(s.Paths);
        var scan = c.Scan(c.Targets().Single(x => x.Id == "temp") with { MinAge = TimeSpan.Zero }, default);
        Directory.Delete(Path.Combine(s.Paths.Temp, "d"), true);
        Directory.CreateSymbolicLink(Path.Combine(s.Paths.Temp, "d"), Path.GetDirectoryName(victim)!);
        var r = c.Clean(scan, null, default);
        Assert.True(File.Exists(victim));
        Assert.Equal(1, r.Skipped);
    }

    [Fact]
    public void Storage_scan_adds_up_and_protects_system_files()
    {
        using var s = new Sandbox();
        s.File(new string('a', 100), "D", "one", "a.bin");
        s.File(new string('a', 50), "D", "one", "deep", "b.bin");
        s.File(new string('a', 7), "D", "c.bin");
        var a = new StorageAnalyzer(s.Paths);
        var r = a.Scan(Path.Combine(s.Root, "D"), null, default);
        Assert.Equal((157, 3), (r.Root.TotalBytes, r.Root.FileCount));
        Assert.Equal(150, r.Root.Children[0].TotalBytes);
        Assert.NotNull(a.DeleteBlocked(Path.Combine(s.Paths.WindowsDir, "x.dll")));
        Assert.NotNull(a.DeleteBlocked(Path.Combine(s.Root, "NVIDIA", "DisplayDriver", "setup.exe")));
        Assert.Null(a.DeleteBlocked(Path.Combine(s.Paths.UserProfile, "Videos", "clip.mp4")));
    }
}

public class ChangeEngineTests
{
    private sealed class FakeOps : ISystemOps
    {
        public Dictionary<string, RegData> Reg = [];
        public bool FailApply, Throw, LoseReport;
        public int Runs;
        public WorkBatch? Last;
        public string CurrentUserSid => "S-1-5-21-1";
        private static string K(ChangeOp o) => ((RegistryValueOp)o).Key + "|" + ((RegistryValueOp)o).Name;
        public string Capture(ChangeOp op) => JsonSerializer.Serialize(Reg.GetValueOrDefault(K(op), RegData.Missing));
        public bool IsApplied(ChangeOp op) => Reg.GetValueOrDefault(K(op), RegData.Missing).Same(((RegistryValueOp)op).New);
        public Task<WorkReport> RunAsync(WorkBatch b, CancellationToken ct)
        {
            Last = b;
            Runs++;
            if (Throw) throw new InvalidOperationException("The administrator prompt was declined.");
            var res = new List<WorkResult>();
            foreach (var i in b.Items)
            {
                if (FailApply) { res.Add(new(i.Id, false, "denied")); continue; }
                Reg[K(i.Op)] = i.Kind == WorkKind.Apply ? ((RegistryValueOp)i.Op).New : JsonSerializer.Deserialize<RegData>(i.Before!)!;
                res.Add(new(i.Id, true));
            }
            if (LoseReport) throw new IOException("The administrator helper stopped before reporting a result.");
            return Task.FromResult(new WorkReport(res, "point"));
        }
    }

    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static ChangeRequest Startup(string name) => new("Stop " + name, "d", "Startup", RiskLevel.Low, new RegistryValueOp(RegRoot.CurrentUser, Run, name, RegData.Missing));

    private static (Sandbox, FakeOps, ChangeEngine, Database) Setup()
    {
        var s = new Sandbox();
        var db = new Database(Path.Combine(s.Root, "t.db"));
        var ops = new FakeOps();
        ops.Reg[Run + "|Discord"] = new RegData(true, RegKind.String, "\"C:\\Discord.exe\" --start");
        return (s, ops, new ChangeEngine(db, ops, new SettingsStore(db), new NullLog(), new SafetyContext("/b", "/m", "/s", "/c")), db);
    }

    [Fact]
    public async Task Apply_then_undo_restores_the_exact_original_value()
    {
        var (s, ops, e, _) = Setup(); using var _s = s;
        var before = ops.Reg[Run + "|Discord"];
        var r = Assert.Single(await e.ApplyAsync([Startup("Discord")]));
        Assert.Equal(ChangeStatus.Applied, r.Status);
        Assert.True(r.CanUndo && !e.HasDrifted(r));
        Assert.False(ops.Reg[Run + "|Discord"].Exists);
        var u = Assert.Single(await e.UndoAsync([r]));
        Assert.Equal(ChangeStatus.Undone, u.Status);
        Assert.False(u.CanUndo);
        Assert.True(before.Same(ops.Reg[Run + "|Discord"]));
    }

    [Fact]
    public async Task Refused_and_failed_changes_are_recorded_and_not_undoable()
    {
        var (s, ops, e, _) = Setup(); using var _s = s;
        var r = await e.ApplyAsync([Startup("NvBackend"), Startup("Discord")]);
        Assert.Equal([ChangeStatus.Failed, ChangeStatus.Applied], r.Select(x => x.Status));
        Assert.Contains("driver", r[0].Error);
        Assert.False(r[0].CanUndo);
        Assert.Single(ops.Last!.Items);
        ops.Throw = true;
        var d = Assert.Single(await e.ApplyAsync([Startup("Spotify")]));
        Assert.Equal(ChangeStatus.Failed, d.Status);
        Assert.Contains("declined", d.Error);
    }

    [Fact]
    public async Task Failed_undo_can_be_retried_and_drift_is_noticed()
    {
        var (s, ops, e, _) = Setup(); using var _s = s;
        var r = (await e.ApplyAsync([Startup("Discord")]))[0];
        ops.Reg[Run + "|Discord"] = new RegData(true, RegKind.String, "someone else");
        Assert.True(e.HasDrifted(r));
        ops.FailApply = true;
        r = (await e.UndoAsync([r]))[0];
        Assert.Equal(ChangeStatus.UndoFailed, r.Status);
        Assert.True(r.CanUndo);
        ops.FailApply = false;
        Assert.Equal(ChangeStatus.Undone, (await e.UndoAsync([r]))[0].Status);
    }

    [Fact]
    public async Task Interrupted_changes_are_resolved_against_the_real_system()
    {
        var (s, ops, e, db) = Setup(); using var _s = s;
        await e.ApplyAsync([Startup("Discord"), Startup("Spotify")]);
        using (var c = db.Open()) Database.Exec(c, "UPDATE changes SET status='Pending'");
        ops.Reg[Run + "|Spotify"] = new RegData(true, RegKind.String, "still here");
        Assert.Equal(2, e.ResolveInterrupted());
        var h = e.History();
        Assert.True(h.Single(x => x.Title == "Stop Discord").CanUndo);
        Assert.Equal(ChangeStatus.Failed, h.Single(x => x.Title == "Stop Spotify").Status);
    }

    [Fact]
    public async Task A_change_that_went_through_before_the_helper_was_lost_can_still_be_undone()
    {
        var (s, ops, e, _) = Setup(); using var _s = s;
        ops.LoseReport = true;
        var r = await e.ApplyAsync([Startup("Discord"), Startup("NotThere")]);
        Assert.Equal([ChangeStatus.Applied, ChangeStatus.Failed], r.Select(x => x.Status)); // the second one changed nothing
        Assert.True(r[0].CanUndo);
        ops.LoseReport = false;
        Assert.Equal(ChangeStatus.Undone, (await e.UndoAsync([r[0]]))[0].Status);
        Assert.True(ops.Reg[Run + "|Discord"].Exists);
    }

    [Fact]
    public async Task Undoing_twice_from_an_old_list_leaves_later_values_alone()
    {
        var (s, ops, e, _) = Setup(); using var _s = s;
        var r = (await e.ApplyAsync([Startup("Discord")]))[0];
        await e.UndoAsync([r]);
        var runs = ops.Runs;
        ops.Reg[Run + "|Discord"] = new RegData(true, RegKind.String, "newer");
        Assert.Empty(await e.UndoAsync([r]));
        Assert.Equal((runs, "newer"), (ops.Runs, ops.Reg[Run + "|Discord"].Text));
    }

    [Fact]
    public void The_saved_original_is_checked_before_an_undo()
    {
        var fax = new ServiceStartOp("Fax", ServiceStart.Manual);
        SafetyPolicy.ValidateUndo(fax, """{"Start":2,"Delayed":true}""");
        foreach (var bad in new[] { """{"Start":0,"Delayed":false}""", """{"Start":9}""", "{}", "nonsense", "[]" }) Assert.Throws<SafetyException>(() => SafetyPolicy.ValidateUndo(fax, bad));
        var run = Startup("Discord").Op;
        SafetyPolicy.ValidateUndo(run, JsonSerializer.Serialize(new RegData(true, RegKind.ExpandString, "%x%")));
        SafetyPolicy.ValidateUndo(run, JsonSerializer.Serialize(RegData.Missing));
        Assert.Throws<SafetyException>(() => SafetyPolicy.ValidateUndo(run, JsonSerializer.Serialize(RegData.Dword(1))));
        Assert.Throws<SafetyException>(() => SafetyPolicy.ValidateUndo(new RegistryListOp(RegRoot.LocalMachine, "k", "n", "i"), JsonSerializer.Serialize(RegData.Dword(1))));
    }

    [Fact]
    public void App_removal_never_claims_to_be_reversible() =>
        Assert.False(new ChangeRecord { Title = "", Description = "", Category = "", Status = ChangeStatus.Applied, Before = "{}", Op = new RemoveAppOp("a", "b", "c") }.CanUndo);

    [Fact]
    public void Every_operation_survives_storage()
    {
        ChangeOp[] all = [new RegistryValueOp(RegRoot.LocalMachine, "k", "n", RegData.Dword(2)), new RegistryListOp(RegRoot.LocalMachine, "k", "n", "i"), new ServiceStartOp("Fax", ServiceStart.Manual),
            new PowerSchemeOp(Guid.NewGuid(), "x"), new OptionalFeatureOp("f"), new StartupShortcutOp("a", "b", true), new RemoveAppOp("a", "b", "c")];
        foreach (var o in all) Assert.Equal(o, JsonSerializer.Deserialize<ChangeOp>(JsonSerializer.Serialize(o)));
    }
}
