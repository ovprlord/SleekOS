using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

/// <summary>One on/off row bound straight to a setting.</summary>
public sealed partial class Toggle(string name, string text, Func<bool> get, Action<bool> set) : ObservableObject
{
    public string Name => name;
    public string Text => text;
    public void Refresh() => OnPropertyChanged(nameof(On));
    public bool On { get => get(); set { set(value); OnPropertyChanged(); } }
}

public sealed partial class SettingsViewModel : PageViewModel
{
    public override string Title => "Settings";
    public override string Section => "Settings";
    [ObservableProperty] public partial string Tab { get; set; } = "General";
    private AppSettings C => S.Settings.Current;

    public static IReadOnlyList<KeyValuePair<string, int>> Breaks { get; } = [new("Off", 0), new("Every 45 minutes", 45), new("Every hour", 60), new("Every 90 minutes", 90), new("Every 2 hours", 120), new("Every 3 hours", 180)];
    public int BreakReminder { get => C.BreakReminderMinutes; set { S.Settings.Update(s => s.BreakReminderMinutes = value); OnPropertyChanged(); } }
    public static IReadOnlyList<KeyValuePair<string, int>> Heats { get; } = [new("Off", 0), new("Above 80°", 80), new("Above 85°", 85), new("Above 90°", 90), new("Above 95°", 95)];
    public int HeatWarning { get => C.WarnAboveDegrees; set { S.Settings.Update(s => s.WarnAboveDegrees = value); OnPropertyChanged(); } }
    public string? SearchHotkey { get => C.SearchHotkey; set { S.Settings.Update(s => s.SearchHotkey = value); OnPropertyChanged(); } }
    public IReadOnlyList<Toggle> Lighter { get; }
    public IReadOnlyList<Toggle> Worlds { get; }
    public IReadOnlyList<Toggle> Packs { get; }
    public IReadOnlyList<Toggle> General { get; }
    public IReadOnlyList<Toggle> Startup { get; }
    public IReadOnlyList<Toggle> Notifications { get; }
    public IReadOnlyList<Toggle> Library { get; }
    public IReadOnlyList<Toggle> Platforms { get; }
    public IReadOnlyList<Toggle> Metrics { get; }
    public IReadOnlyList<Toggle> Monitoring { get; }
    public IReadOnlyList<Toggle> Mods { get; }
    public IReadOnlyList<Toggle> Safety { get; }
    public IReadOnlyList<Toggle> Updates { get; }
    public static IReadOnlyList<KeyValuePair<string, int>> Intervals { get; } = [new("Twice a second", 500), new("Every second", 1000), new("Every 2 seconds", 2000), new("Every 5 seconds", 5000)];
    public IReadOnlyList<KeyValuePair<string, string>> StartPages { get; } = [.. ShellViewModel.Sections.Select(x => new KeyValuePair<string, string>(x.Label, x.Key))];

    [ObservableProperty] public partial string DataSize { get; private set; } = "";
    [ObservableProperty] public partial string UpdateText { get; private set; } = "";
    [ObservableProperty] public partial bool HasKey { get; private set; }
    [ObservableProperty] public partial string KeyInput { get; set; } = "";
    [ObservableProperty] public partial string? KeyStatus { get; private set; }
    [ObservableProperty] public partial bool Checking { get; private set; }
    [ObservableProperty] public partial string PrismPath { get; private set; } = "";
    [ObservableProperty] public partial Release? Update { get; private set; }

    public string Version => AppServices.Version;
    public string DataDir => S.DataDir;
    public string SystemInfo => $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim()}, {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}";
    public AppTheme Theme { get => C.Theme; set { S.Settings.Update(s => s.Theme = value); OnPropertyChanged(); } }
    public int Interval { get => C.MonitorIntervalMs; set { S.Settings.Update(s => s.MonitorIntervalMs = value); OnPropertyChanged(); } }
    public string StartPage { get => C.StartPage; set { S.Settings.Update(s => s.StartPage = value); OnPropertyChanged(); } }
    public string LhmPort
    {
        get => C.LibreHardwareMonitorPort.ToString();
        set { if (int.TryParse(value, out var p) && p is > 0 and < 65536) S.Settings.Update(s => s.LibreHardwareMonitorPort = p); OnPropertyChanged(); }
    }

    public SettingsViewModel(ShellViewModel shell) : base(shell)
    {
        Toggle T(string n, string t, Func<AppSettings, bool> get, Action<AppSettings, bool> set) => new(n, t, () => get(C), v => S.Settings.Update(s => set(s, v)));
        Lighter = [T("Use fewer resources", "Reads sensors half as often, turns off animation, keeps fewer pictures in memory and rests sooner when hidden.", s => s.SaveResources, (s, v) => s.SaveResources = v)];
        Worlds = [T("Back up worlds after playing", "When a Minecraft session ends, SleekHub copies the worlds you played. It keeps the newest five of each and never removes backups you made yourself.", s => s.BackUpWorldsAfterPlaying, (s, v) => s.BackUpWorldsAfterPlaying = v)];
        Packs = [new("Put Sleek Host into every modpack", "New packs and the ones you have get the mod for playing with friends. Take it out of a pack and it stays out.", () => C.SleekHostInPacks, v => { S.Settings.Update(s => s.SleekHostInPacks = v); if (v) _ = Task.Run(S.FillPacks); })];
        General = [T("Reduce motion", "Turns off page and hover animations.", s => s.ReduceMotion, (s, v) => s.ReduceMotion = v),
            T("Use a controller", "Xbox-style controllers, while SleekHub is in front. The menu button opens the full-screen view; F11 does too.", s => s.UseController, (s, v) => s.UseController = v),
            T("Keep running in the notification area", "Closing the window hides SleekHub instead of quitting, so playtime keeps being tracked.", s => s.CloseToTray, (s, v) => s.CloseToTray = v)];
        Startup = [new("Start with Windows", "Off by default. SleekHub opens quietly in the notification area.", () => AppServices.StartsWithWindows, v =>
            {
                try { AppServices.StartsWithWindows = v; } catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("Windows did not allow this", e); }
            }),
            T("Start minimised", "Applies when you open SleekHub yourself.", s => s.StartMinimized, (s, v) => s.StartMinimized = v)];
        Notifications = [T("Session summaries", "After a game closes, show how long you played.", s => s.NotifyGameSessions, (s, v) => s.NotifyGameSessions = v),
            T("New games", "When a newly installed game is added.", s => s.NotifyNewGames, (s, v) => s.NotifyNewGames = v),
            T("Low disk space", "When a drive has less than about 10 GB left. Looked at every half hour.", s => s.NotifyLowSpace, (s, v) => s.NotifyLowSpace = v),
            T("Free games", "When Epic or Steam gives a game away, and again on its last day. Asks both shops twice a day while SleekHub runs.", s => s.NotifyFreeGames, (s, v) => s.NotifyFreeGames = v),
            T("SleekHub updates", "When the update check finds a newer version.", s => s.NotifyUpdates, (s, v) => s.NotifyUpdates = v)];
        Library = [T("Scan when SleekHub opens", "", s => s.ScanOnStartup, (s, v) => s.ScanOnStartup = v),
            new("Watch for new games", "Notices installs and removals while SleekHub is open.", () => C.WatchLibraries, v => { S.Settings.Update(s => s.WatchLibraries = v); S.Library.RestartWatching(); }),
            T("Track playtime", "Kept on this PC only.", s => s.TrackPlaytime, (s, v) => s.TrackPlaytime = v),
            T("Download covers and website icons", "Asks Steam, Epic, GOG and the pinned site itself. Turn this off and SleekHub uses only pictures already on this PC.", s => s.DownloadArtwork, (s, v) => s.DownloadArtwork = v)];
        Platforms = [.. Enum.GetValues<GamePlatform>().Where(p => p != GamePlatform.Manual).Select(p => new Toggle(p == GamePlatform.Other ? "Other games Windows knows about" : PlatformInfo.Name(p), "", () => !C.DisabledPlatforms.Contains(p.ToString()), v => S.Library.SetPlatform(p, v)))];
        Metrics = [.. new[] { ("Cpu", "Processor"), ("Gpu", "Graphics"), ("Ram", "Memory"), ("CpuTemp", "CPU temperature"), ("GpuTemp", "GPU temperature"), ("Storage", "Storage"), ("Network", "Network") }
            .Select(m => T(m.Item2, "", s => s.DashboardMetrics.Contains(m.Item1), (s, v) => { if (v) s.DashboardMetrics.Add(m.Item1); else s.DashboardMetrics.Remove(m.Item1); }))];
        Monitoring = [T("Pause while hidden", "Stops reading sensors when the window is not visible.", s => s.PauseMonitoringWhenHidden, (s, v) => s.PauseMonitoringWhenHidden = v),
            T("Read CPU temperature from LibreHardwareMonitor", "Windows does not share CPU temperature with normal apps. If you run LibreHardwareMonitor with its web server on, SleekHub reads it from there. SleekHub never installs a driver.", s => s.ReadLibreHardwareMonitor, (s, v) => s.ReadLibreHardwareMonitor = v)];
        Mods = [T("Offer beta and alpha versions", "Off means only full releases, unless a mod has nothing else.", s => s.AllowBetaMods, (s, v) => s.AllowBetaMods = v)];
        Safety = [T("Create a restore point first", "Before changes that need administrator permission. Windows allows one every 24 hours and only if System Protection is on.", s => s.CreateRestorePoints, (s, v) => s.CreateRestorePoints = v)];
        Updates = [T("Look for new versions", "Asks GitHub when SleekHub opens and once a day. Nothing is downloaded until you press Update.", s => s.LookForUpdates, (s, v) => s.LookForUpdates = v)];
    }

    /// <summary>What SleekHub itself is using, so its own cost is never a guess.</summary>
    [ObservableProperty] public partial string OwnUse { get; private set; } = "Measuring…";
    private readonly System.Windows.Threading.DispatcherTimer _own = new(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private (TimeSpan Cpu, long At) _before;
    private void ReadOwnUse(object? sender, EventArgs e)
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        var (cpu, at) = (p.TotalProcessorTime, Environment.TickCount64);
        if (_before.At != 0 && at > _before.At) OwnUse = $"{100 * (cpu - _before.Cpu).TotalMilliseconds / (at - _before.At) / Environment.ProcessorCount:0.0}% of the processor{(p.PrivateMemorySize64 > 0 ? $" and {Format.Bytes(p.PrivateMemorySize64)} of memory" : "")} right now. Less while minimised or hidden.";
        _before = (cpu, at);
    }
    public override void Leave() { _own.Stop(); _before = default; }
    public override void Rest() => Leave();
    public override void Wake() => _own.Start();

    public override void Enter()
    {
        _own.Tick -= ReadOwnUse; _own.Tick += ReadOwnUse;
        OwnUse = "Measuring…";
        _own.Start(); // the first tick only sets the starting point, so opening this page is not counted
        HasKey = S.CurseForgeKey is not null;
        PrismPath = C.PrismPath ?? "Found automatically";
        RefreshUpdateText();
        foreach (var t in Startup) t.Refresh(); // may have been changed in Windows
        _ = Task.Run(() => { long n = 0; foreach (var f in new DirectoryInfo(S.DataDir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) n += f.Length; OnUi(() => DataSize = Format.Bytes(n)); });
    }

    private void RefreshUpdateText() { if (Installing) return; Update ??= S.FoundUpdate; UpdateText = Update is { } u ? $"Version {u.Version} is available." : $"You have version {Version}."; }

    [RelayCommand]
    private async Task CheckUpdates()
    {
        if (Checking || Installing) return;
        Checking = true;
        UpdateText = "Asking GitHub…";
        try { S.FoundUpdate = Update = await S.Updates.CheckAsync(AppServices.VersionNumber, default); UpdateText = Update is { } u ? $"Version {u.Version} is available." : $"Version {Version} is the newest."; }
        catch (Exception e) when (AppServices.IsUpdateProblem(e)) { UpdateText = e is OperationCanceledException ? "GitHub did not answer in time." : e is System.Net.Http.HttpRequestException ? "GitHub could not be reached. Check your connection." : e.Message; }
        finally { Checking = false; }
    }

    [ObservableProperty] public partial bool Installing { get; private set; }
    [RelayCommand]
    private async Task InstallUpdate()
    {
        if (Update is not { } u || Installing || Checking) return;
        if (!u.CanInstall) { OpenUpdate(); return; }
        if (S.WhyNotReplace() is { } no) { S.Toasts.Show("Not right now", no, ToastKind.Error); return; }
        if (!await S.Dialogs.ConfirmAsync($"Update to version {u.Version}?", $"SleekHub downloads {Format.Bytes(u.Size)} from its page on GitHub, checks that it arrived whole, puts it in place of this version and opens again. Your library and settings stay.", "Update")) return;
        Installing = true;
        try
        {
            await S.InstallUpdateAsync(u, new Progress<double>(p => { if (Installing) UpdateText = $"Downloading, {p * 100:0}%"; }), default);
            UpdateText = "Opening the new version…";
            S.Restart?.Invoke();
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || AppServices.IsUpdateProblem(e))
        {
            S.Log.Error("Update", e);
            UpdateText = $"Version {u.Version} is available.";
            S.Toasts.Error("SleekHub was not updated", e is UnauthorizedAccessException ? new IOException("Windows does not let SleekHub write to the folder it is in. Move SleekHub.exe to a folder of your own, or download the new version from the release page.") : e);
        }
        finally { Installing = false; }
    }
    [RelayCommand] private void OpenUpdate() { if (Update is { } u) Shell.Actions.Try(() => GameLauncher.OpenUri(u.PageUrl), "The page did not open"); }

    [ObservableProperty] public partial bool Moving { get; private set; }
    [RelayCommand]
    private async Task SaveBackup()
    {
        var d = new SaveFileDialog { Title = "Save a SleekHub backup", Filter = "SleekHub backup|*.sleekhub", FileName = $"SleekHub {DateTime.Now:yyyy-MM-dd}" };
        if (d.ShowDialog() != true) return;
        Moving = true;
        try { await Task.Run(() => new DataBackup(S.Database).Save(d.FileName)); S.Toasts.Show("Backup saved", d.FileName, ToastKind.Success); }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is Microsoft.Data.Sqlite.SqliteException) { S.Toasts.Error("The backup was not saved", e); }
        finally { Moving = false; }
    }

    [RelayCommand]
    private async Task RestoreBackup()
    {
        if (S.Library.Running.Count > 0) { S.Toasts.Show("Close your game first", "SleekHub is still counting its playtime.", ToastKind.Error); return; }
        var d = new OpenFileDialog { Title = "Choose a backup", Filter = "SleekHub backup|*.sleekhub;*.sleekos" };
        if (d.ShowDialog() != true) return;
        Moving = true;
        try
        {
            var b = await Task.Run(() => DataBackup.Check(d.FileName));
            if (!await S.Dialogs.ConfirmAsync("Replace what SleekHub knows with this backup?", $"It holds {Format.Count(b.Games, "game")}, {Format.Count(b.Sessions, "play session")} and {Format.Count(b.Pins, "pin")}. Your library, playtime, pins, mod sets and settings are replaced. Your games and the Restore Center's history stay as they are.", "Replace", danger: true,
                note: "What you have now is saved first as before-restore.sleekhub in SleekHub's data folder. Only use backups you made yourself: they decide what the Play buttons start.")) return;
            var db = new DataBackup(S.Database);
            await Task.Run(() => { db.Save(Path.Combine(S.DataDir, "before-restore.sleekhub")); db.Restore(d.FileName); });
            S.Settings.Reload();
            S.Library.Reload();
            S.Library.RestartWatching();
            OnPropertyChanged("");
            foreach (var t in General.Concat(Startup).Concat(Lighter).Concat(Worlds).Concat(Packs).Concat(Notifications).Concat(Library).Concat(Platforms).Concat(Metrics).Concat(Monitoring).Concat(Mods).Concat(Safety).Concat(Updates)) t.Refresh();
            S.Toasts.Show("Backup restored", null, ToastKind.Success);
            _ = S.Library.ScanAsync();
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException or Microsoft.Data.Sqlite.SqliteException) { S.Toasts.Error("Nothing was changed", e); }
        finally { Moving = false; }
    }

    [RelayCommand]
    private async Task SaveKey()
    {
        var key = KeyInput.Trim();
        if (key.Length < 20) { KeyStatus = "That is too short to be a CurseForge key."; return; }
        Checking = true;
        try
        {
            // Try it before saving, so a typo is caught here and not later in the middle of a search.
            var test = new CurseForgeSource(S.Http, () => key);
            await test.SearchAsync("", ContentKind.Mod, null, 0, default);
            S.CurseForgeKey = key;
            KeyInput = "";
            HasKey = true;
            KeyStatus = "CurseForge accepted the key.";
        }
        catch (ModException e) { KeyStatus = e.Message; }
        finally { Checking = false; }
    }
    [RelayCommand] private void RemoveKey() { S.CurseForgeKey = null; HasKey = false; KeyStatus = "Key removed from this PC."; }
    [RelayCommand] private void GetKey() => Shell.Actions.Try(() => GameLauncher.OpenUri("https://console.curseforge.com/"), "The page did not open");

    [RelayCommand]
    private async Task ChoosePrism()
    {
        var d = new OpenFileDialog { Title = "Choose Prism Launcher", Filter = "Prism Launcher|prismlauncher.exe;*.exe" };
        if (d.ShowDialog() != true) return;
        S.Settings.Update(s => s.PrismPath = d.FileName);
        PrismPath = d.FileName;
        await S.Library.ScanAsync(GamePlatform.Prism);
    }
    [RelayCommand] private void ResetPrism() { S.Settings.Update(s => s.PrismPath = null); PrismPath = "Found automatically"; }

    [RelayCommand]
    private void ShowRemoved()
    {
        var n = S.Games.RestoreHidden();
        S.Library.Reload();
        S.Toasts.Show(n == 0 ? "No removed games" : $"{Format.Count(n, "game")} back in the library", null, ToastKind.Success);
    }
    [RelayCommand] private void OpenData() => Shell.Actions.Try(() => Platform.Shell.OpenFolder(S.DataDir), "The folder did not open");
    [RelayCommand] private void OpenLog() => Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(S.Log.FilePath), "The log did not open");
}
