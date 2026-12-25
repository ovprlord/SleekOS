using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Controls;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Cleanup;
using SleekHub.Core.Data;
using SleekHub.Core.Monitoring;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class PinItem(Pin pin, ShellViewModel shell, Action changed) : ObservableObject
{
    public Pin Pin => pin;
    public string Title => pin.Title;
    public string? Icon => pin.IconPath;
    public string Hint => pin.IsWebsite ? $"Open {(Uri.TryCreate(pin.Launch.Target, UriKind.Absolute, out var u) ? u.Host : pin.Title)} in your browser" : $"Open {pin.Title}";
    [RelayCommand] private void Open() => shell.Actions.Start(pin.Launch, pin.Title);
    [RelayCommand] private void Remove() { shell.S.Pins.Remove(pin.Id); changed(); }
    [RelayCommand] private async Task Rename()
    {
        var d = new RenameDialog($"Rename {pin.Title}", pin.Title);
        if (await shell.S.Dialogs.ShowAsync(d)) { shell.S.Pins.Rename(pin.Id, d.Value.Trim()); changed(); }
    }
    [RelayCommand] private void MoveLeft() => Move(-1);
    [RelayCommand] private void MoveRight() => Move(1);
    private void Move(int by)
    {
        var ids = shell.S.Pins.All().Select(p => p.Id).ToList();
        var i = ids.IndexOf(pin.Id);
        if (i < 0 || i + by < 0 || i + by >= ids.Count) return;
        (ids[i], ids[i + by]) = (ids[i + by], ids[i]);
        shell.S.Pins.Reorder(ids);
        changed();
    }
}

/// <summary>The pinned websites and apps, shown on Home and in the launcher.</summary>
public sealed partial class PinsViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    [ObservableProperty] public partial IReadOnlyList<PinItem> Items { get; private set; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    public PinsViewModel(ShellViewModel shell) { _shell = shell; AddPinDialog.PinsChanged += () => System.Windows.Application.Current?.Dispatcher.InvokeAsync(Refresh); Refresh(); }
    public void Refresh() { Items = [.. _shell.S.Pins.All().Select(p => new PinItem(p, _shell, Refresh))]; IsEmpty = Items.Count == 0; }
    [RelayCommand] private async Task Add() { if (await _shell.S.Dialogs.ShowAsync(new AddPinDialog(_shell.S))) Refresh(); }
}

/// <summary>One reading on the dashboard. Value is null when Windows gives none, and Hint then says why.</summary>
public sealed partial class Vital(string key, string label, string icon, double max) : ObservableObject
{
    public string Key => key;
    public string Label => label;
    public string Icon => icon;
    public double Max => max;
    [ObservableProperty] public partial string? Value { get; set; }
    [ObservableProperty] public partial string? Detail { get; set; }
    [ObservableProperty] public partial string? Hint { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ChartSeries>? Series { get; set; }
}

public sealed record HealthRow(string Icon, string State, string Title, string Text, string? Action, IRelayCommand? Command);
public sealed record DriveRow(string Name, string Text, double Percent, bool Low);

public sealed partial class HomeViewModel : PageViewModel
{
    public override string Title => "Home";
    public override string Section => "Home";
    private readonly GameItems _cache;
    public PinsViewModel Pins { get; }
    [ObservableProperty] public partial GameItem? Hero { get; private set; }
    [ObservableProperty] public partial string HeroLabel { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<GameItem> Recent { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<GameItem> Added { get; private set; } = [];
    [ObservableProperty] public partial bool HasGames { get; private set; }
    [ObservableProperty] public partial bool Scanning { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<Vital> Vitals { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DriveRow> Drives { get; private set; } = [];
    [ObservableProperty] public partial bool Checking { get; private set; }
    [ObservableProperty] public partial string HealthSummary { get; private set; } = "Checking your PC…";
    public ObservableCollection<HealthRow> Health { get; } = [];
    private DateTime _checked;
    private bool _open;
    private IDisposable? _glance;
    public override void Rest() => Leave();
    public override void Wake() => Enter();

    private readonly Vital[] _all =
    [
        new("Cpu", "Processor", "cpu", 100), new("Gpu", "Graphics", "microchip", 100), new("Ram", "Memory", "memory-stick", 100),
        new("CpuTemp", "CPU temperature", "thermometer", 100), new("GpuTemp", "GPU temperature", "thermometer", 100), new("Network", "Network", "network", 0),
    ];

    public HomeViewModel(ShellViewModel shell) : base(shell) { _cache = new GameItems(shell); Pins = new PinsViewModel(shell); }

    public override void Enter()
    {
        if (_open) return;
        _open = true;
        _glance = S.Monitor.Glance();
        S.Library.Changed += Queue; S.Library.RunningChanged += Queue; S.Monitor.Sampled += OnSample; S.Settings.Changed += QueueMetrics; S.Changes.HistoryChanged += Stale;
        Pins.Refresh();
        RefreshGames();
        PickMetrics();
        if (S.Monitor.Latest is { } m) Show(m);
        if (DateTime.UtcNow - _checked > TimeSpan.FromMinutes(5)) _ = CheckAsync();
    }
    public override void Leave()
    {
        _open = false;
        _glance?.Dispose();
        S.Library.Changed -= Queue; S.Library.RunningChanged -= Queue; S.Monitor.Sampled -= OnSample; S.Settings.Changed -= QueueMetrics; S.Changes.HistoryChanged -= Stale;
    }
    private void Stale() => _checked = default;
    private void Queue() => OnUi(RefreshGames);
    private void QueueMetrics() => OnUi(PickMetrics);
    private void OnSample(MetricsSnapshot m) => OnUi(() => { if (_open) Show(m); });
    private void PickMetrics()
    {
        var on = S.Settings.Current.DashboardMetrics;
        Vital[] next = [.. _all.Where(v => on.Contains(v.Key))];
        if (!next.SequenceEqual(Vitals)) Vitals = next;
        ReadDrives();
    }

    private void RefreshGames()
    {
        var games = S.Library.Games.Where(g => !g.Hidden && g.Installed).ToList();
        HasGames = games.Count > 0;
        Scanning = S.Library.Scanning;
        var running = S.Library.Running.Select(r => r.Game.Id).ToHashSet();
        var played = games.Where(g => g.LastPlayedUtc is not null || running.Contains(g.Id)).OrderByDescending(g => running.Contains(g.Id)).ThenByDescending(g => g.LastPlayedUtc).ToList();
        var hero = played.FirstOrDefault() ?? games.OrderByDescending(g => g.Favorite).ThenByDescending(g => g.AddedUtc).FirstOrDefault();
        Hero = hero is null ? null : _cache.For(hero);
        HeroLabel = Hero is null ? "" : Hero.Running ? "Playing now" : played.Count > 0 ? "Continue playing" : "Ready to play";
        var recent = _cache.For(played.Skip(1).Take(6));
        if (!recent.SequenceEqual(Recent)) Recent = recent;
        var seen = recent.Append(Hero).ToHashSet();
        var added = _cache.For(games.OrderByDescending(g => g.AddedUtc).Take(12)).Where(g => !seen.Contains(g)).Take(6).ToList();
        if (!added.SequenceEqual(Added)) Added = added;
    }

    private void Show(MetricsSnapshot m)
    {
        var h = S.Monitor.History.Last(130);
        void Set(string key, string? value, string? detail, string? hint, Func<MetricsSnapshot, double?> get)
        {
            var v = _all.First(x => x.Key == key);
            (v.Value, v.Detail, v.Hint) = (value, detail, value is null ? hint : null);
            if (value is not null) v.Series = [new ChartSeries(v.Label, Resample.Even(h, get, m.TimeUtc, 120, 60, 25))];
        }
        var i = S.Monitor.Info;
        Set("Cpu", Pct(m.CpuPercent), i?.CpuName, "No reading yet", x => x.CpuPercent);
        Set("Gpu", Pct(m.GpuPercent), i?.GpuName, "Windows reports no GPU usage counters on this PC.", x => x.GpuPercent);
        Set("Ram", Pct(m.RamPercent), $"{Format.Bytes(m.RamUsed)} of {Format.Bytes(m.RamTotal)}", "No reading yet", x => x.RamPercent);
        Set("CpuTemp", Deg(m.CpuTemp), null, S.Monitor.CpuTempHint, x => x.CpuTemp);
        Set("GpuTemp", Deg(m.GpuTemp), null, "The graphics driver does not report a temperature to Windows.", x => x.GpuTemp);
        Set("Network", m.NetDownBytes is { } d ? Format.Rate(d) : null, m.NetUpBytes is { } u ? $"{Format.Rate(u)} up" : null, "No active network connection.", x => x.NetDownBytes);
        static string? Pct(double? v) => v is { } x ? $"{x:0}%" : null;
        static string? Deg(double? v) => v is { } x ? $"{x:0} °C" : null;
    }

    private void ReadDrives()
    {
        if (!S.Settings.Current.DashboardMetrics.Contains("Storage")) { Drives = []; return; }
        Drives = [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0).Select(d => new DriveRow(
            $"{(string.IsNullOrEmpty(d.VolumeLabel) ? "Local disk" : d.VolumeLabel)} ({d.Name.TrimEnd('\\')})", $"{Format.Bytes(d.AvailableFreeSpace)} free of {Format.Bytes(d.TotalSize)}",
            100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize, d.AvailableFreeSpace < d.TotalSize / 10))];
    }

    /// <summary>A list of real checks, each with its own result. There is deliberately no single "health score".</summary>
    [RelayCommand]
    private async Task CheckAsync()
    {
        if (Checking) return;
        Checking = true;
        _checked = DateTime.UtcNow;
        try
        {
            var scan = S.NewFindingScanner();
            var startup = Task.Run(scan.StartupFindings);
            var power = Task.Run(scan.PowerFindings);
            var clean = Task.Run(() => scan.CleanupFindings(S.Cleaner, default));
            var bin = Task.Run(() => { try { return Platform.Shell.RecycleBin(); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException) { return null; } });
            await Task.WhenAll(startup, power, clean, bin);
            ReadDrives();
            var rows = new List<HealthRow>();
            foreach (var d in Drives) if (d.Low) rows.Add(new HealthRow("hard-drive", "Warn", $"{d.Name} is almost full", $"{d.Text}. Windows and game updates need free space.", "See what is using it", new RelayCommand(() => Shell.Navigate<CleanupViewModel>("Cleanup", c => c.Tab = "Storage"))));
            var n = startup.Result.Count;
            rows.Add(new HealthRow("power", n > 6 ? "Warn" : "Ok", n == 1 ? "1 app starts with Windows" : $"{n} apps start with Windows", n == 0 ? "Nothing optional opens at sign-in." : n > 6 ? "Each one uses memory from the moment you sign in." : "A reasonable number.", n == 0 ? null : "Review", new RelayCommand(() => Shell.Navigate<OptimizerViewModel>("Optimizer", o => o.Tab = "Startup"))));
            var bytes = clean.Result.Sum(c => c.Cleanup!.TotalBytes) + (bin.Result?.Bytes ?? 0);
            rows.Add(new HealthRow("brush-cleaning", bytes > 2L << 30 ? "Warn" : "Ok", bytes == 0 ? "Little to clean up" : $"{Format.Bytes(bytes)} can be cleaned", bytes == 0 ? "No large temporary files were found." : "Temporary files and the Recycle Bin.", bytes == 0 ? null : "Open Cleanup", new RelayCommand(() => Shell.Navigate("Cleanup"))));
            if (S.Monitor.Latest?.RamPercent is { } ram) rows.Add(new HealthRow("memory-stick", ram > 88 ? "Warn" : "Ok", ram > 88 ? "Memory is nearly full" : "Memory has room", $"{ram:0}% in use right now.", ram > 88 ? "See what is using it" : null, new RelayCommand(() => Shell.Navigate<OptimizerViewModel>("Optimizer", o => o.Tab = "Background"))));
            foreach (var p in power.Result) rows.Add(new HealthRow("battery-charging", "Warn", "Power saver is on", p.Why, "Review", new RelayCommand(() => Shell.Navigate("Optimizer"))));
            Health.Clear();
            foreach (var r in rows.OrderBy(r => r.State == "Ok")) Health.Add(r);
            var warn = rows.Count(r => r.State == "Warn");
            HealthSummary = scan.Problems.Count > 0 ? "Some checks could not run: " + string.Join(" ", scan.Problems) : warn == 0 ? "Everything checked looks fine." : $"{Format.Count(warn, "thing")} worth a look.";
        }
        catch (Exception e) when (e is not OutOfMemoryException) { S.Log.Error("Health check", e); HealthSummary = "The check did not finish: " + e.Message; }
        finally { Checking = false; }
    }

    [RelayCommand] private void QuickOptimize() => Shell.Open(new QuickOptimizeViewModel(Shell));
    [RelayCommand] private void OpenLibrary() => Shell.Navigate("Library");
    [RelayCommand] private void OpenMonitor() => Shell.Navigate("Monitor");
    [RelayCommand] private Task AddGame() => Shell.Actions.AddAsync();
}
