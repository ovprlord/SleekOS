using SleekHub.Core;
using SleekHub.Core.Changes;
using SleekHub.Core.Cleanup;
using SleekHub.Core.Monitoring;

namespace SleekHub.Platform;

/// <summary>
/// One thing SleekHub noticed. Either it carries a <see cref="Request"/> SleekHub can apply, a <see cref="SettingsUri"/> where the user can
/// decide in Windows itself, or a cleanup scan. Text states what is known, never a promised speed-up.
/// </summary>
public sealed record Finding
{
    public required string Id { get; init; }
    public required string Category { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Status { get; init; }
    public required string Why { get; init; }
    public required string Benefit { get; init; }
    public RiskLevel Risk { get; init; }
    public bool Recommended { get; init; }
    public ChangeOp? Op { get; init; }
    public string? SettingsUri { get; init; }
    public CleanupScan? Cleanup { get; init; }
    public string? DocsUrl { get; init; }
    public bool Reversible => Op?.Reversible == true;
    public string ReversibleText => Op is null ? Cleanup is not null ? "Not reversible: files are deleted" : "You decide in Windows Settings" : Op.Reversible ? "Can be undone in the Restore Center" : "Not reversible: reinstall from the Microsoft Store";
    public ChangeRequest? Request => Op is null ? null : new ChangeRequest(Name, Description, Category, Risk, Op);
}

public sealed class FindingScanner(StartupApps startup, StoreApps store, IAppLog log)
{
    public const string Startup = "Startup apps", PowerCat = "Power", Suggestions = "Promotions and suggestions", ServicesCat = "Optional services", Features = "Optional Windows features",
        Apps = "Preinstalled apps", Background = "Background activity", CleanupCat = "Cleanup";

    /// <summary>Set when part of a scan could not run, so an empty list is never mistaken for "nothing found".</summary>
    public List<string> Problems { get; } = [];

    private IReadOnlyList<Finding> Try(string what, Func<IEnumerable<Finding>> f)
    {
        try { return [.. f()]; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Error($"Scanning {what}", e);
            lock (Problems) Problems.Add($"{what} could not be checked: {e.Message.Trim()}");
            return [];
        }
    }

    public IReadOnlyList<Finding> StartupFindings() => Try(Startup, () => startup.List().Where(e => e.EnabledInWindows && e.ProtectedReason is null).Select(e => new Finding
    {
        Id = "startup:" + e.Location + ":" + e.Name, Category = Startup, Name = e.Name, Description = $"Stop {e.Name} from opening when Windows starts.",
        Status = e.FileMissing ? "Starts with Windows, but its file is missing" : $"Starts with Windows ({e.Location.ToLowerInvariant()})",
        Why = e.FileMissing ? "The program it points to no longer exists." : "It uses memory from the moment you sign in, even if you do not open it.",
        Benefit = "Fewer programs opening at sign-in. You can still start it yourself.", Risk = RiskLevel.Low, Recommended = e.FileMissing, Op = e.Op,
    }));

    public IReadOnlyList<Finding> PowerFindings() => Try(PowerCat, () =>
    {
        var plans = Power.Plans();
        var active = plans.FirstOrDefault(p => p.Active);
        if (active is null || active.Id != Power.PowerSaver || plans.FirstOrDefault(p => p.Id == Power.Balanced) is not { } balanced) return [];
        return [new Finding
        {
            Id = "power", Category = PowerCat, Name = "Switch to the Balanced power plan", Description = "Changes the active power plan from Power saver to Balanced.", Status = "Power saver is active",
            Why = "Power saver holds the processor back even when a game needs it.", Benefit = Power.HasBattery() ? "Full processor speed when needed, at the cost of some battery life." : "Full processor speed when needed.",
            Risk = RiskLevel.Low, Recommended = Power.OnBattery() != true, Op = new PowerSchemeOp(balanced.Id, balanced.Name),
        }];
    });

    private sealed record PolicyText(string Name, string Title, string Description, string Why, string Benefit, long Value, RiskLevel Risk, bool Recommended, bool EnterpriseOnly = false);
    private static readonly PolicyText[] PolicyTexts =
    [
        new("DisableTailoredExperiencesWithDiagnosticData", "Tailored suggestions", "Stops Windows using diagnostic data to show personalised tips, adverts and recommendations.", "These are promotions based on how you use the PC.", "Fewer personalised promotions.", 1, RiskLevel.Low, true),
        new("DisabledByGroupPolicy", "Advertising ID", "Turns off the ID apps use to show you personalised adverts.", "It only serves advertising.", "Apps cannot link adverts to your account's ID. You may still see adverts.", 1, RiskLevel.Low, true),
        new("AllowNewsAndInterests", "Widgets board", "Turns off the widgets board and its news feed.", "It keeps browser processes in the background to refresh news.", "Frees the memory its background processes use. Removes the widgets button from the taskbar.", 0, RiskLevel.Moderate, false),
        new("DisableWindowsConsumerFeatures", "Automatically installed promotional apps", "Stops Windows adding suggested third-party apps to Start.", "Promoted apps can appear without you installing them.", "No new promotional apps.", 1, RiskLevel.Low, false, true),
        new("DisableThirdPartySuggestions", "Third-party suggestions in Spotlight", "Removes third-party app suggestions from Windows Spotlight.", "These are promotions.", "Fewer promotions on the lock screen.", 1, RiskLevel.Low, false, true),
        new("DisableSoftLanding", "Windows tips", "Stops Windows showing tips and tricks.", "Tips interrupt and are often about Microsoft products.", "Fewer notifications.", 1, RiskLevel.Low, false, true),
        new("AllowGameDVR", "Game recording", "Turns off Game Bar recording and broadcasting.", "Background recording uses the GPU's video encoder while you play.", "No recording overhead. You will not be able to record with Game Bar.", 0, RiskLevel.Moderate, false),
    ];

    /// <summary>Home, Pro, Enterprise and so on, from the documented EditionID value.</summary>
    public static string Edition() => new RegistryReader().GetString(RegRoot.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") ?? "";

    public IReadOnlyList<Finding> SuggestionFindings() => Try(Suggestions, () =>
    {
        var ed = Edition();
        var home = ed.StartsWith("Core", StringComparison.OrdinalIgnoreCase);
        var ent = ed.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase) || ed.StartsWith("Education", StringComparison.OrdinalIgnoreCase);
        var list = new List<Finding>();
        foreach (var t in PolicyTexts)
        {
            // Microsoft documents these as working on Enterprise and Education only; offering them elsewhere would be a button that does nothing.
            if (t.EnterpriseOnly && !ent) continue;
            var p = SafetyPolicy.Policies.Single(x => x.Name == t.Name);
            var op = new RegistryValueOp(p.Root, p.Key, p.Name, RegData.Dword(t.Value));
            if (RegistryValues.Read(p.Root, p.Key, p.Name).Same(op.New)) continue;
            list.Add(new Finding
            {
                Id = "policy:" + t.Name, Category = Suggestions, Name = "Turn off: " + t.Title, Description = t.Description, Status = "On", Why = t.Why,
                Benefit = t.Benefit + (home ? " Microsoft documents this setting for Windows Pro and above, so Windows Home may ignore it." : ""),
                Risk = t.Risk, Recommended = t.Recommended && !home, Op = op, DocsUrl = p.DocsUrl,
            });
        }
        return list;
    });

    public IReadOnlyList<Finding> ServiceFindings() => Try(ServicesCat, () => Services.Optional().Where(s => s.State.Start == 2).Select(s => new Finding
    {
        Id = "service:" + s.Id, Category = ServicesCat, Name = s.Name, Description = $"Set {s.Name} to start only when something needs it.", Status = s.Running ? "Starts automatically, running now" : "Starts automatically",
        Why = s.Why, Benefit = "One less service running all the time. Windows can still start it on demand.", Risk = RiskLevel.Moderate, Op = new ServiceStartOp(s.Id, ServiceStart.Manual),
    }));

    public IReadOnlyList<Finding> FeatureFindings() => Try(Features, () => OptionalFeatures.Read().Where(f => f.Value == OptionalFeatures.State.Enabled).Select(f =>
    {
        var (name, why) = SafetyPolicy.OptionalFeatures[f.Key];
        return new Finding
        {
            Id = "feature:" + f.Key, Category = Features, Name = name, Description = $"Turns off {name}. Its files stay on the PC so it can be turned on again.", Status = "Installed and turned on", Why = why,
            Benefit = f.Key == "SMB1Protocol" ? "Closes a known security weakness." : "Fewer legacy parts installed.", Risk = RiskLevel.Moderate, Recommended = f.Key == "SMB1Protocol", Op = new OptionalFeatureOp(f.Key),
        };
    }));

    public IReadOnlyList<Finding> AppFindings() => Try(Apps, () => store.List().Where(a => !a.IsSystem).Select(a => (App: a, Info: SafetyPolicy.FindRemovable(a.Name))).Where(x => x.Info is not null).Select(x => new Finding
    {
        Id = "app:" + x.App.Name, Category = Apps, Name = x.App.DisplayName.StartsWith("ms-resource", StringComparison.Ordinal) ? x.Info!.Name : x.App.DisplayName, Description = x.Info!.Description, Status = "Installed",
        Why = x.Info.Recommended ? "Most people never open it, and nothing else in Windows depends on it." : "Preinstalled. Only remove it if you do not use it.",
        Benefit = "Frees its disk space and removes it from Start. Any data stored only in the app is lost.", Risk = x.Info.Recommended ? RiskLevel.Low : RiskLevel.Moderate, Recommended = x.Info.Recommended,
        Op = new RemoveAppOp(x.App.FullName, x.App.FamilyName, x.App.Name),
    }).OrderBy(f => f.Name));

    /// <summary>Store apps that can be denied background activity through the documented per-app policy.</summary>
    public IReadOnlyList<Finding> BackgroundFindings() => Try(Background, () =>
    {
        var denied = RegistryValues.Read(RegRoot.LocalMachine, SafetyPolicy.AppPrivacyKey, SafetyPolicy.BackgroundDenyList).Items ?? [];
        var list = new List<Finding>();
        foreach (var a in store.List().Where(a => !a.IsSystem && !denied.Contains(a.FamilyName, StringComparer.OrdinalIgnoreCase)))
        {
            var op = new RegistryListOp(RegRoot.LocalMachine, SafetyPolicy.AppPrivacyKey, SafetyPolicy.BackgroundDenyList, a.FamilyName);
            try { SafetyPolicy.Validate(op, SafetyContext.FromSystem()); } catch (SafetyException) { continue; }
            if (SafetyPolicy.ProtectedReason(a.DisplayName, a.Publisher) is not null) continue;
            list.Add(new Finding
            {
                Id = "background:" + a.FamilyName, Category = Background, Name = a.DisplayName, Description = $"Do not let {a.DisplayName} run in the background.", Status = "Windows decides when it may run in the background",
                Why = "Store apps can refresh and send notifications while closed.", Benefit = "It only runs while open. Its notifications may stop.", Risk = RiskLevel.Low, Op = op, DocsUrl = SafetyPolicy.BackgroundDocs,
            });
        }
        return list.OrderBy(f => f.Name);
    });

    public IReadOnlyList<Finding> CleanupFindings(Cleaner cleaner, CancellationToken ct) => Try(CleanupCat, () => cleaner.Targets().Where(t => t.Recommended).Select(t => cleaner.Scan(t, ct)).Where(s => s.TotalBytes > 50 * 1024 * 1024).Select(s => new Finding
    {
        Id = "clean:" + s.Target.Id, Category = CleanupCat, Name = s.Target.Name, Description = s.Target.Description, Status = $"{Format.Bytes(s.TotalBytes)} in {Format.Count(s.Files.Count, "file")}",
        Why = "Nothing needs these files any more.", Benefit = $"Frees up to {Format.Bytes(s.TotalBytes)}.", Risk = RiskLevel.Low, Recommended = true, Cleanup = s,
    }));

    /// <summary>Things best decided in Windows itself, because there is no documented way for an app to set them.</summary>
    public static IReadOnlyList<Finding> SettingsLinks() =>
    [
        Link("gamemode", "Game Mode", "Holds back Windows Update installs and notifications while a game runs. On by default.", "ms-settings:gaming-gamemode"),
        Link("graphics", "Graphics settings", "Choose which GPU each game uses and turn on optimisations for windowed games.", "ms-settings:display-advancedgraphics"),
        Link("captures", "Background recording", "\"Record what happened\" keeps recording while you play. Turn it off if you do not use it.", "ms-settings:gaming-gamedvr"),
        Link("refresh", "Display refresh rate", "Check that Windows uses your monitor's full refresh rate. New monitors are often left at 60 Hz.", "ms-settings:display-advanced"),
        Link("startup", "Store apps that start with Windows", "Windows manages startup for Store apps itself.", "ms-settings:startupapps"),
    ];

    private static Finding Link(string id, string name, string desc, string uri) => new()
    {
        Id = "link:" + id, Category = "Windows settings", Name = name, Description = desc, Status = "", Why = "", Benefit = "", SettingsUri = uri,
    };

    /// <summary>Background programs using a lot right now. The current game, Windows, drivers and security software are left out.</summary>
    public static IReadOnlyList<BackgroundApp> HeavyApps(IReadOnlyList<ProcessSample> samples, IReadOnlySet<int> gamePids, string windowsDir)
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var list = new List<BackgroundApp>();
        foreach (var g in samples.Where(s => s.SessionId == me.SessionId && s.Pid != me.Id && !gamePids.Contains(s.Pid)).GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var mem = (ulong)g.Sum(p => (long)p.MemoryBytes);
            var cpu = g.Sum(p => p.CpuPercent);
            if (mem < 300UL * 1024 * 1024 && cpu < 5) continue;
            var path = g.Select(p => ProcessList.ImagePath(p.Pid)).FirstOrDefault(p => p is not null);
            if (path is null || SafeIo.IsInside(path, windowsDir) || SafetyPolicy.ProtectedReason(g.Key, path) is not null) continue;
            string? title = null;
            try { title = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription; } catch (Exception e) when (SafeIo.IsExpected(e)) { }
            list.Add(new BackgroundApp(g.Key, string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(g.Key) : title!, path, [.. g.Select(p => p.Pid)], cpu, mem));
        }
        return [.. list.OrderByDescending(a => a.MemoryBytes)];
    }
}

public sealed record BackgroundApp(string ProcessName, string Title, string Path, IReadOnlyList<int> Pids, double CpuPercent, ulong MemoryBytes);
