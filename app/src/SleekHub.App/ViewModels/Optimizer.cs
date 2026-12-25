using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Changes;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

/// <summary>Scan, group by risk, let the user pick, confirm, apply, report. Nothing is changed before the confirmation.</summary>
public sealed partial class QuickOptimizeViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Quick Optimize";
    public override string Section { get; } = shell.Page?.Section ?? "Home";
    public FindingList List { get; } = new(shell.S);
    [ObservableProperty] public partial bool Scanning { get; private set; } = true;
    [ObservableProperty] public partial string Step { get; private set; } = "";
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? Problems { get; private set; }
    [ObservableProperty] public partial bool Clean { get; private set; }
    private bool _started;

    public override void Enter()
    {
        if (_started) return;
        _started = true;
        List.Applied = ScanAsync;
        _ = ScanAsync();
    }

    [RelayCommand] private Task Rescan() => ScanAsync();
    [RelayCommand] private void SelectLowRisk() => List.Select(f => f is { Recommended: true, Risk: RiskLevel.Low } && (f.Reversible || f.Cleanup is not null));

    private async Task ScanAsync()
    {
        Scanning = true;
        Clean = false;
        var scan = S.NewFindingScanner();
        var all = new List<Finding>();
        foreach (var (step, run) in new (string, Func<IReadOnlyList<Finding>>)[]
        {
            ("Looking at startup apps…", scan.StartupFindings), ("Checking the power plan…", scan.PowerFindings), ("Checking promotions and suggestions…", scan.SuggestionFindings),
            ("Checking optional services…", scan.ServiceFindings), ("Checking optional Windows features…", scan.FeatureFindings), ("Looking for unused preinstalled apps…", () => [.. scan.AppFindings().Where(f => f.Recommended)]),
            ("Measuring temporary files…", () => scan.CleanupFindings(S.Cleaner, default)),
        })
        {
            Step = step;
            all.AddRange(await Task.Run(run));
        }
        List.Load(all, f => f.Risk switch
        {
            RiskLevel.Low => ("Low risk", "Easy to live with. Anything that cannot be undone says so.", 0),
            RiskLevel.Moderate => ("Some trade-offs", "Each of these turns something off. Read what it does before choosing it.", 1),
            _ => ("Higher risk", "Only for people who know they need it.", 2),
        });
        Problems = scan.Problems.Count > 0 ? string.Join(" ", scan.Problems) : null;
        Summary = $"{Format.Count(all.Count, "suggestion")}. Pick what you want. Nothing changes until you confirm.";
        Clean = all.Count == 0;
        Scanning = false;
    }
}

public sealed partial class StartupItem(StartupEntry e, StartupViewModel owner) : ObservableObject
{
    public StartupEntry Entry => e;
    public string Name => e.Name;
    public string? Icon => e.ExePath;
    public string Details => string.Join("  ·  ", new[] { e.Publisher, e.Location, e.FileMissing ? "Its file is missing" : null }.Where(s => !string.IsNullOrEmpty(s)));
    public string? Command => e.Command;
    public string? Locked => e.ProtectedReason;
    public bool CanStop => e.ProtectedReason is null && e.EnabledInWindows;
    public string State => e.ProtectedReason ?? (e.EnabledInWindows ? "Starts with Windows" : "Turned off in Task Manager");
    [RelayCommand] private Task Stop() => owner.StopAsync(e);
}

public sealed partial class StoppedItem(ChangeRecord r, StartupViewModel owner) : ObservableObject
{
    public string Name => r.Title;
    public string Details => $"Stopped by you {Format.Ago(r.CreatedUtc)}";
    [RelayCommand] private Task Restore() => owner.RestoreAsync(r);
}

public sealed partial class StartupViewModel(AppServices s) : ObservableObject
{
    [ObservableProperty] public partial IReadOnlyList<StartupItem> Items { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<StoppedItem> Stopped { get; private set; } = [];
    [ObservableProperty] public partial bool Loading { get; private set; } = true;
    [ObservableProperty] public partial string? Problem { get; private set; }

    public async Task LoadAsync()
    {
        try
        {
            var list = await Task.Run(() => s.Startup.List());
            Items = [.. list.OrderBy(e => e.ProtectedReason is not null).ThenBy(e => !e.EnabledInWindows).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).Select(e => new StartupItem(e, this))];
            Stopped = [.. s.Changes.History().Where(h => h.CanUndo && h.Category == FindingScanner.Startup).Select(h => new StoppedItem(h, this))];
            Problem = null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { s.Log.Error("Startup list", e); Problem = "The startup list could not be read: " + e.Message; }
        Loading = false;
    }

    public async Task StopAsync(StartupEntry e)
    {
        var f = new Finding
        {
            Id = "startup:" + e.Name, Category = FindingScanner.Startup, Name = e.Name, Description = $"Stop {e.Name} from opening when Windows starts.", Status = "Starts with Windows", Why = "", Benefit = "You can still start it yourself.",
            Risk = RiskLevel.Low, Op = e.Op,
        };
        if (await s.Dialogs.ShowAsync(new ChangesDialog(s, [f]))) await LoadAsync();
    }

    public async Task RestoreAsync(ChangeRecord r) { await RestoreViewModel.UndoAsync(s, [r]); await LoadAsync(); }
    [RelayCommand] private void OpenWindowsList() { try { GameLauncher.OpenUri("ms-settings:startupapps"); } catch (LaunchException e) { s.Toasts.Error("Settings did not open", e); } }
}

public sealed partial class SettingsLink(Finding f, ShellViewModel shell) : ObservableObject
{
    public string Name => f.Name;
    public string Description => f.Description;
    [RelayCommand] private void Open() => shell.Actions.Try(() => GameLauncher.OpenUri(f.SettingsUri!), "Windows Settings did not open");
}

public sealed partial class PowerPlanItem(PowerPlan p, OptimizerViewModel owner) : ObservableObject
{
    public string Name => p.Name;
    public bool Active => p.Active;
    public string Note => p.Id == Power.Balanced ? "Speeds up when needed and saves power when idle. Right for most PCs." : p.Id == Power.HighPerformance ? "Keeps the processor from slowing down. Uses more power and runs warmer. Gains in games are usually small." : p.Id == Power.PowerSaver ? "Slower, for longer battery life." : "Added by you or your PC's maker.";
    [RelayCommand] private Task Use() => owner.UsePlanAsync(p);
}

public sealed partial class OptimizerViewModel : PageViewModel
{
    public override string Title => "PC Optimizer";
    public override string Section => "Optimizer";
    private readonly GameItems _cache;
    private IDisposable? _lease;
    [ObservableProperty] public partial string Tab { get; set; } = "Overview";
    public FindingList List { get; }
    public FindingList BackgroundList { get; }
    public StartupViewModel Startup { get; }
    public ObservableCollection<HeavyAppItem> Heavy { get; } = [];
    public IReadOnlyList<SettingsLink> Links { get; }
    [ObservableProperty] public partial bool Scanning { get; private set; }
    [ObservableProperty] public partial string? Problems { get; private set; }
    [ObservableProperty] public partial string HeavySummary { get; private set; } = "Measuring…";
    [ObservableProperty] public partial bool HeavyLoading { get; private set; }
    [ObservableProperty] public partial bool BackgroundLoading { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<PowerPlanItem> Plans { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<GameItem> Profiled { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<GameItem> Unprofiled { get; private set; } = [];
    [ObservableProperty] public partial GameItem? ProfilePick { get; set; }

    public OptimizerViewModel(ShellViewModel shell) : base(shell)
    {
        _cache = new GameItems(shell);
        List = new FindingList(S) { Applied = LoadOverviewAsync };
        BackgroundList = new FindingList(S) { Applied = LoadBackgroundAsync };
        Startup = new StartupViewModel(S);
        Links = [.. FindingScanner.SettingsLinks().Select(f => new SettingsLink(f, shell))];
    }

    public override void Enter() => _ = LoadTabAsync();
    public override void Leave() { _lease?.Dispose(); _lease = null; }
    partial void OnTabChanged(string value) { if (Shell.Page == this) _ = LoadTabAsync(); }

    private async Task LoadTabAsync()
    {
        if (Tab == "Background") _lease ??= S.Monitor.NeedProcesses(); else { _lease?.Dispose(); _lease = null; }
        switch (Tab)
        {
            case "Startup": await Startup.LoadAsync(); break;
            case "Background": await Task.WhenAll(LoadHeavyAsync(), LoadBackgroundAsync()); break;
            case "Gaming": await LoadGamingAsync(); break;
            default: if (!List.All.Any()) await LoadOverviewAsync(); break;
        }
    }

    [RelayCommand] private void QuickOptimize() => Shell.Open(new QuickOptimizeViewModel(Shell));
    [RelayCommand] private Task Rescan() => LoadOverviewAsync();

    private async Task LoadOverviewAsync()
    {
        Scanning = true;
        var scan = S.NewFindingScanner();
        var all = await Task.WhenAll(Task.Run(scan.PowerFindings), Task.Run(scan.ServiceFindings), Task.Run(() => scan.CleanupFindings(S.Cleaner, default)));
        List.Load(all.SelectMany(x => x), f => (f.Category, f.Category switch
        {
            FindingScanner.PowerCat => "How Windows balances speed and power use.",
            FindingScanner.ServicesCat => "Services Microsoft documents as optional. SleekHub sets them to start on demand and never disables security, updates or drivers.",
            _ => "Files nothing needs any more.",
        }, f.Category == FindingScanner.PowerCat ? 0 : f.Category == FindingScanner.CleanupCat ? 1 : 2));
        Problems = scan.Problems.Count > 0 ? string.Join(" ", scan.Problems) : null;
        Scanning = false;
    }

    [RelayCommand]
    private async Task LoadHeavyAsync()
    {
        HeavyLoading = true;
        for (var i = 0; i < 12 && S.Monitor.Processes.Count == 0; i++) await Task.Delay(400);
        var samples = S.Monitor.Processes;
        var games = S.Library.Running.SelectMany(r => r.Pids).ToHashSet();
        var list = await Task.Run(() => FindingScanner.HeavyApps(samples, games, S.Paths.WindowsDir));
        Heavy.Clear();
        foreach (var a in list)
        {
            HeavyAppItem? item = null;
            item = new HeavyAppItem(a, S, () => Heavy.Remove(item!));
            Heavy.Add(item);
        }
        HeavySummary = list.Count == 0 ? "No background app is using a lot of memory or processor time right now." : $"{Format.Count(list.Count, "app")} using {Format.Bytes(list.Sum(a => (double)a.MemoryBytes))} of memory together.";
        HeavyLoading = false;
    }

    private async Task LoadBackgroundAsync()
    {
        BackgroundLoading = true;
        var scan = S.NewFindingScanner();
        var f = await Task.Run(scan.BackgroundFindings);
        BackgroundList.Load(f, _ => ("Store apps in the background", "Stops an app from running while it is closed, using the policy Microsoft documents for this.", 0));
        Problems = scan.Problems.Count > 0 ? string.Join(" ", scan.Problems) : null;
        BackgroundLoading = false;
    }

    private async Task LoadGamingAsync()
    {
        try { Plans = [.. (await Task.Run(Power.Plans)).Select(p => new PowerPlanItem(p, this))]; }
        catch (System.ComponentModel.Win32Exception e) { S.Log.Error("Power plans", e); }
        var with = S.Games.GamesWithProfiles();
        var games = S.Library.Games.Where(g => !g.Hidden && g.Installed).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ToList();
        Profiled = _cache.For(games.Where(g => with.Contains(g.Id)));
        Unprofiled = _cache.For(games.Where(g => !with.Contains(g.Id)).OrderBy(g => g.Title));
        ProfilePick = null;
    }

    partial void OnProfilePickChanged(GameItem? value) { if (value is not null) OpenProfile(value); }
    [RelayCommand] private void OpenProfile(GameItem g) => Shell.Open(new GameDetailViewModel(Shell, g.Game) { Tab = "Profile" });

    public async Task UsePlanAsync(PowerPlan p)
    {
        if (p.Active) return;
        var f = new Finding { Id = "plan", Category = FindingScanner.PowerCat, Name = $"Use the {p.Name} power plan", Description = $"Makes {p.Name} the active power plan.", Status = "", Why = "You chose it.", Benefit = "", Risk = RiskLevel.Low, Op = new PowerSchemeOp(p.Id, p.Name) };
        if (await S.Dialogs.ShowAsync(new ChangesDialog(S, [f]))) await LoadGamingAsync();
    }
}

public sealed partial class DebloaterViewModel : PageViewModel
{
    public override string Title => "Windows Debloater";
    public override string Section => "Debloater";
    public FindingList List { get; }
    [ObservableProperty] public partial bool Scanning { get; private set; }
    [ObservableProperty] public partial string? Problems { get; private set; }
    [ObservableProperty] public partial string Filter { get; set; } = "All";
    private IReadOnlyList<Finding> _all = [];

    public DebloaterViewModel(ShellViewModel shell) : base(shell) => List = new FindingList(S) { Applied = LoadAsync };
    public override void Enter() { if (_all.Count == 0 && !Scanning) _ = LoadAsync(); }

    [RelayCommand]
    private async Task LoadAsync()
    {
        Scanning = true;
        var scan = S.NewFindingScanner();
        var r = await Task.WhenAll(Task.Run(scan.AppFindings), Task.Run(scan.SuggestionFindings), Task.Run(scan.FeatureFindings), Task.Run(scan.StartupFindings), Task.Run(scan.BackgroundFindings), Task.Run(scan.ServiceFindings));
        _all = [.. r.SelectMany(x => x)];
        Problems = scan.Problems.Count > 0 ? string.Join(" ", scan.Problems) : null;
        Show();
        Scanning = false;
    }

    partial void OnFilterChanged(string value) => Show();
    private void Show() => List.Load(_all.Where(f => Filter == "All" || f.Category == Filter), f => f.Category switch
    {
        FindingScanner.Apps => (f.Category, "Apps that came with Windows. The Store, Defender, drivers and shared components are never listed.", 0),
        FindingScanner.Suggestions => (f.Category, "Adverts, tips and feeds, turned off with settings Microsoft documents.", 1),
        FindingScanner.Startup => (f.Category, "Programs that open when you sign in.", 2),
        FindingScanner.Background => (f.Category, "Store apps that may run while closed.", 3),
        FindingScanner.Features => (f.Category, "Older Windows parts most people no longer need.", 4),
        _ => (f.Category, "Services Microsoft documents as optional.", 5),
    });

    // Presets only tick boxes. The review step still lists everything before anything happens.
    [RelayCommand]
    private void Preset(string name)
    {
        Filter = "All";
        List.Select(name switch
        {
            "Recommended" => f => f.Recommended && f.Risk == RiskLevel.Low,
            "Promotions" => f => f.Category == FindingScanner.Suggestions && f.Risk == RiskLevel.Low,
            "Reversible" => f => f.Recommended && f.Reversible,
            _ => _ => false,
        });
    }
    [RelayCommand] private void OpenRestore() => Shell.Navigate("Restore");
}
