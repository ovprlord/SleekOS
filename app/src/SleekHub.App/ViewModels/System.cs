using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Controls;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Changes;
using SleekHub.Core.Cleanup;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Monitoring;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class MetricChart(string title, double max, Func<double, string> fmt, (string Name, string Brush, Func<MetricsSnapshot, double?> Get)[] series) : ObservableObject
{
    public string Title => title;
    public double Max => max;
    public Func<double, string> Formatter => fmt;
    public bool HasLegend => series.Length > 1;
    public IReadOnlyList<LegendRow> Legend { get; } = [.. series.Select(s => new LegendRow(s.Name, s.Brush == "Series2"))];
    [ObservableProperty] public partial string? Value { get; set; }
    [ObservableProperty] public partial string? Detail { get; set; }
    [ObservableProperty] public partial string? Unavailable { get; set; }
    [ObservableProperty] public partial string Range { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ChartSeries>? Series { get; set; }
    [ObservableProperty] public partial int Capacity { get; set; } = 60;
    [ObservableProperty] public partial double SecondsPerPoint { get; set; } = 1;

    /// <param name="seconds">How far back the chart reaches.</param>
    /// <param name="maxGap">Readings further apart than this are not joined, because SleekHub was not measuring in between.</param>
    public void Update(MetricsSnapshot[] h, DateTime end, double seconds, int slots, double maxGap)
    {
        Series = [.. series.Select(s => new ChartSeries(s.Name, Resample.Even(h, s.Get, end, seconds, slots, maxGap), s.Brush))];
        Capacity = slots;
        SecondsPerPoint = seconds / (slots - 1);
        var v = h.Select(series[0].Get).OfType<double>().ToList();
        Value = h.Length > 0 && series[0].Get(h[^1]) is { } now ? fmt(now) : null;
        Range = v.Count == 0 ? "" : $"Average {fmt(v.Average())}, highest {fmt(v.Max())}";
    }
}
public sealed record LegendRow(string Name, bool Second);
public sealed record ProcessRow(string Name, string Cpu, string Memory, string Gpu, string Count);

public sealed partial class MonitorViewModel : PageViewModel
{
    public override string Title => "Performance Monitor";
    public override string Section => "Monitor";
    private IDisposable? _lease, _live;
    private readonly MetricChart _cpu, _gpu, _ram, _cpuT, _gpuT, _disk, _net;
    public IReadOnlyList<MetricChart> Charts { get; }
    [ObservableProperty] public partial string Range { get; set; } = "1";
    [ObservableProperty] public partial string SortBy { get; set; } = "Cpu";
    [ObservableProperty] public partial IReadOnlyList<ProcessRow> Processes { get; private set; } = [];
    [ObservableProperty] public partial string Hardware { get; private set; } = "";
    [ObservableProperty] public partial string? Playing { get; private set; }

    public MonitorViewModel(ShellViewModel shell) : base(shell)
    {
        static string Pct(double v) => $"{v:0}%";
        static string Deg(double v) => $"{v:0} °C";
        _cpu = new("Processor", 100, Pct, [("Processor", "Series1", m => m.CpuPercent)]);
        _gpu = new("Graphics", 100, Pct, [("Graphics", "Series1", m => m.GpuPercent)]) { Unavailable = "Windows reports no GPU usage counters on this PC." };
        _ram = new("Memory", 100, Pct, [("Memory", "Series1", m => m.RamPercent)]);
        _net = new("Network", 0, Format.Rate, [("Down", "Series1", m => m.NetDownBytes), ("Up", "Series2", m => m.NetUpBytes)]) { Unavailable = "No active network connection." };
        _disk = new("Disk activity", 100, Pct, [("Busy", "Series1", m => m.DiskPercent)]) { Unavailable = "Windows reports no disk counters on this PC." };
        _cpuT = new("CPU temperature", 110, Deg, [("CPU", "Series1", m => m.CpuTemp)]);
        _gpuT = new("GPU temperature", 110, Deg, [("GPU", "Series1", m => m.GpuTemp)]) { Unavailable = "The graphics driver does not report a temperature to Windows." };
        Charts = [_cpu, _gpu, _ram, _net, _disk, _gpuT, _cpuT];
    }

    public override void Enter() { if (_lease is not null) return; _lease = S.Monitor.NeedProcesses(); _live = S.Monitor.WatchClosely(); S.Monitor.Sampled += OnSample; if (S.Monitor.Latest is { } m) Show(m); }
    public override void Leave() { S.Monitor.Sampled -= OnSample; _lease?.Dispose(); _live?.Dispose(); _lease = _live = null; }
    public override void Rest() => Leave();
    public override void Wake() => Enter();
    private void OnSample(MetricsSnapshot m) => OnUi(() => { if (_lease is not null) Show(m); });
    partial void OnRangeChanged(string value) { if (S.Monitor.Latest is { } m) Show(m); }
    partial void OnSortByChanged(string value) => ShowProcesses();

    private void Show(MetricsSnapshot m)
    {
        var sec = S.Settings.Current.MonitorIntervalMs / 1000.0;
        var span = int.Parse(Range) * 60.0;
        var from = m.TimeUtc.AddSeconds(-span);
        var h = S.Monitor.History.Last(S.Monitor.History.Capacity);
        h = h[Math.Max(0, Array.FindIndex(h, x => x.TimeUtc >= from))..];
        var slots = (int)Math.Clamp(span / sec, 30, 240) + 1;
        _cpuT.Unavailable = S.Monitor.CpuTempHint;
        foreach (var c in Charts) c.Update(h, m.TimeUtc, span, slots, 25);
        var i = S.Monitor.Info;
        _cpu.Detail = i is null ? null : $"{i.CpuName}, {i.LogicalCores} threads";
        _gpu.Detail = m.GpuMemoryUsed is { } vm ? $"{(i?.GpuName is { Length: > 0 } gn ? gn + ", " : "")}{Format.Bytes(vm)}{(i?.GpuMemoryTotal is > 0 and var vt ? $" of {Format.Bytes(vt)}" : "")} video memory" : i?.GpuName;
        _ram.Detail = $"{Format.Bytes(m.RamUsed)} of {Format.Bytes(m.RamTotal)}";
        _disk.Detail = m.DiskReadBytes is { } r ? $"{Format.Rate(r)} read, {Format.Rate(m.DiskWriteBytes ?? 0)} written" : null;
        _net.Detail = m.NetUpBytes is { } u ? $"{Format.Rate(u)} up" : null;
        Playing = S.Library.Running.FirstOrDefault() is { } g ? $"{g.Game.Title} has been running for {Format.Playtime(g.Played)}" : null;
        ShowProcesses();
    }

    private void ShowProcesses()
    {
        var groups = S.Monitor.Processes.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, Cpu: g.Sum(p => p.CpuPercent), Mem: g.Sum(p => (double)p.MemoryBytes), Gpu: g.Any(p => p.GpuPercent is not null) ? g.Sum(p => p.GpuPercent ?? 0) : (double?)null, N: g.Count()));
        groups = SortBy switch { "Memory" => groups.OrderByDescending(g => g.Mem), "Gpu" => groups.OrderByDescending(g => g.Gpu ?? -1).ThenByDescending(g => g.Cpu), "Name" => groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase), _ => groups.OrderByDescending(g => g.Cpu).ThenByDescending(g => g.Mem) };
        Processes = [.. groups.Take(40).Select(g => new ProcessRow(g.Name, $"{g.Cpu:0.0}%", Format.Bytes(g.Mem), g.Gpu is { } v ? $"{v:0.0}%" : "n/a", g.N > 1 ? $"{g.N} processes" : ""))];
    }
}

public sealed partial class CleanupItem(CleanupScan scan, bool busy, Action changed) : ObservableObject
{
    public CleanupScan Scan => scan;
    public string Name => scan.Target.Name;
    public string Description => scan.Target.Description;
    public string Size => scan.TotalBytes == 0 ? "Empty" : Format.Bytes(scan.TotalBytes);
    public string Count => scan.Files.Count == 0 ? "" : Format.Count(scan.Files.Count, "file");
    public bool HasFiles => scan.Files.Count > 0;
    public string? Note => busy ? "It is open now. Files it is using will be skipped." : null;
    public string Where => string.Join(Environment.NewLine, scan.Target.Roots);
    [ObservableProperty] public partial bool Selected { get; set; } = scan.Target.Recommended && scan.Files.Count > 0;
    partial void OnSelectedChanged(bool value) => changed();
}

public sealed partial class LargeFileItem(LargeFile f, CleanupViewModel owner) : ObservableObject
{
    public LargeFile File => f;
    public string Name => f.Name;
    public string Folder => Path.GetDirectoryName(f.Path) ?? "";
    public string Size => Format.Bytes(f.Size);
    public string Changed => "Changed " + Format.Ago(f.ModifiedUtc);
    public string? Locked => f.LockedReason;
    public bool CanDelete => f.LockedReason is null;
    [RelayCommand] private void Show() => owner.ShowFile(f);
    [RelayCommand] private Task Delete() => owner.DeleteAsync(f);
}
public sealed partial class CrumbItem(FolderNode n, Action<FolderNode> open) : ObservableObject { public string Name => n.Name; [RelayCommand] private void Open() => open(n); }
public sealed record FolderRow(string Name, string Size, double Percent, FolderNode? Node);

public sealed partial class CleanupViewModel : PageViewModel
{
    public override string Title => "Cleanup Center";
    public override string Section => "Cleanup";
    private CancellationTokenSource? _scan;
    [ObservableProperty] public partial string Tab { get; set; } = "Clean";
    public DuplicatesViewModel Duplicates { get; }
    public GameSpaceViewModel GameSpace { get; }
    partial void OnTabChanged(string value) { if (value == "Games") _ = GameSpace.LoadAsync(); else GameSpace.Stop(); }
    public override void Leave() => GameSpace.Stop();
    [RelayCommand] private Task FindDuplicates() => Root is null ? Task.CompletedTask : Duplicates.ScanAsync(Root);
    [RelayCommand] private void StopDuplicates() => Duplicates.Stop();

    [ObservableProperty] public partial IReadOnlyList<CleanupItem> Items { get; private set; } = [];
    [ObservableProperty] public partial bool Scanning { get; private set; }
    [ObservableProperty] public partial string SelectedText { get; private set; } = "0 B";
    [ObservableProperty] public partial bool CanClean { get; private set; }
    [ObservableProperty] public partial string BinText { get; private set; } = "";
    [ObservableProperty] public partial bool BinHasFiles { get; private set; }

    public IReadOnlyList<string> Roots { get; private set; } = [];
    [ObservableProperty] public partial string? Root { get; set; }
    [ObservableProperty] public partial bool Analyzing { get; private set; }
    [ObservableProperty] public partial string Progress { get; private set; } = "";
    [ObservableProperty] public partial FolderNode? Node { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<CrumbItem> Crumbs { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<FolderRow> Folders { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LargeFileItem> LargeFiles { get; private set; } = [];
    [ObservableProperty] public partial bool HasScan { get; private set; }
    [ObservableProperty] public partial string ScanSummary { get; private set; } = "";
    [ObservableProperty] public partial bool ListView { get; set; }

    public CleanupViewModel(ShellViewModel shell) : base(shell)
    {
        Roots = [.. S.Paths.FixedDriveRoots, S.Paths.UserProfile];
        Root = Roots.FirstOrDefault();
        Duplicates = new DuplicatesViewModel(shell, ReadBin);
        GameSpace = new GameSpaceViewModel(shell);
    }

    public override void Enter() { if (Items.Count == 0 && !Scanning) _ = RescanAsync(); else ReadBin(); if (Tab == "Games") _ = GameSpace.LoadAsync(); }

    [RelayCommand]
    private async Task RescanAsync()
    {
        Scanning = true;
        ReadBin();
        try
        {
            var scans = await Task.Run(() =>
            {
                var names = ProcessList.Read().Select(p => Path.GetFileNameWithoutExtension(p.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return S.Cleaner.Targets().AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(t => (Scan: S.Cleaner.Scan(t, default), Busy: t.BusyProcess is { } b && names.Contains(b))).ToList();
            });
            Items = [.. scans.Select(s => new CleanupItem(s.Scan, s.Busy, Sum))];
            Sum();
        }
        catch (AggregateException e) { S.Log.Error("Cleanup scan", e); S.Toasts.Error("The scan did not finish", e.InnerException ?? e); }
        Scanning = false;
    }

    private void Sum()
    {
        var sel = Items.Where(i => i.Selected).ToList();
        SelectedText = Format.Bytes(sel.Sum(i => i.Scan.TotalBytes));
        CanClean = sel.Any(i => i.HasFiles);
    }

    private async void ReadBin()
    {
        try
        {
            var b = await Task.Run(Platform.Shell.RecycleBin); // Windows counts every file, which can take seconds
            BinHasFiles = b is { Count: > 0 };
            BinText = b is null ? "Its size could not be read." : b.Value.Count == 0 ? "Empty" : $"{Format.Bytes(b.Value.Bytes)} in {Format.Count((int)Math.Min(int.MaxValue, b.Value.Count), "item")}";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException) { BinHasFiles = false; BinText = "Its size could not be read."; }
    }

    [RelayCommand]
    private async Task Clean()
    {
        var sel = Items.Where(i => i.Selected && i.HasFiles).Select(i => new Finding
        {
            Id = "clean:" + i.Scan.Target.Id, Category = FindingScanner.CleanupCat, Name = i.Name, Description = i.Description, Status = "", Why = "", Benefit = $"Frees up to {i.Size}.", Risk = RiskLevel.Low, Cleanup = i.Scan,
        }).ToList();
        if (sel.Count > 0 && await S.Dialogs.ShowAsync(new ChangesDialog(S, sel))) await RescanAsync();
    }

    [RelayCommand]
    private async Task EmptyBin()
    {
        if (!await S.Dialogs.ConfirmAsync("Empty the Recycle Bin?", $"This permanently deletes what is in it: {BinText}. It cannot be undone, so check for anything you still want first.", "Delete permanently", danger: true)) return;
        var before = BinText;
        try
        {
            await Task.Run(Platform.Shell.EmptyRecycleBin);
            S.Changes.RecordAction("Emptied the Recycle Bin", before, FindingScanner.CleanupCat, true);
            S.Toasts.Show("Recycle Bin emptied", before, ToastKind.Success);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException || SafeIo.IsExpected(e))
        {
            S.Changes.RecordAction("Emptied the Recycle Bin", before, FindingScanner.CleanupCat, false, e.Message);
            S.Toasts.Error("The Recycle Bin was not emptied", e);
        }
        ReadBin();
    }
    [RelayCommand] private void OpenBin() => Shell.Actions.Try(Platform.Shell.OpenRecycleBin, "The Recycle Bin did not open");

    [RelayCommand]
    private async Task Analyze()
    {
        if (Root is null) return;
        _scan?.Cancel();
        var cts = _scan = new CancellationTokenSource();
        Analyzing = true;
        Progress = "Starting…";
        try
        {
            var p = new Progress<StorageProgress>(x => { if (_scan == cts) Progress = $"{x.Files:N0} files, {Format.Bytes(x.Bytes)}"; });
            var r = await Task.Run(() => S.Storage.Scan(Root, p, cts.Token), cts.Token);
            HasScan = true;
            Open(r.Root);
            LargeFiles = [.. r.LargestFiles.Select(f => new LargeFileItem(f, this))];
            ScanSummary = $"{Format.Bytes(r.Root.TotalBytes)} in {r.Root.FileCount:N0} files" + (r.InaccessibleFolders > 0 ? $". {Format.Count(r.InaccessibleFolders, "protected folder")} could not be read, so they are not counted" : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("The scan stopped", e); }
        finally { if (_scan == cts) Analyzing = false; }
    }
    [RelayCommand] private void StopAnalyze() => _scan?.Cancel();

    [RelayCommand]
    private void Open(FolderNode n)
    {
        Node = n;
        var c = new List<CrumbItem>();
        for (var x = n; x is not null; x = x.Parent) c.Insert(0, new CrumbItem(x, Open));
        Crumbs = c;
        var rows = n.Children.OrderByDescending(x => x.TotalBytes).Take(100).Select(x => new FolderRow(x.Name, Format.Bytes(x.TotalBytes), 100.0 * x.TotalBytes / Math.Max(1, n.TotalBytes), x)).ToList();
        if (n.OwnBytes > 0) rows.Add(new FolderRow("Files in this folder", Format.Bytes(n.OwnBytes), 100.0 * n.OwnBytes / Math.Max(1, n.TotalBytes), null));
        Folders = [.. rows.OrderByDescending(r => r.Percent)];
    }
    [RelayCommand] private void OpenRow(FolderRow r) { if (r.Node is { } n) Open(n); }
    [RelayCommand] private void ShowNode() { if (Node is { } n) Shell.Actions.Try(() => Platform.Shell.OpenFolder(n.Path), "The folder did not open"); }

    public void ShowFile(LargeFile f) => Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(f.Path), "The folder did not open");

    public async Task DeleteAsync(LargeFile f)
    {
        // Checked again here, not only when the list was made.
        if (S.Storage.DeleteBlocked(f.Path) is { } why) { S.Toasts.Show("SleekHub will not delete this", why, ToastKind.Error); return; }
        if (!await S.Dialogs.ConfirmAsync($"Move {f.Name} to the Recycle Bin?", $"{Format.Bytes(f.Size)}, in {Path.GetDirectoryName(f.Path)}. Space is freed once the Recycle Bin is emptied.", "Move to Recycle Bin", danger: true)) return;
        try
        {
            await Task.Run(() => Platform.Shell.MoveToRecycleBin(f.Path));
            S.Changes.RecordAction($"Moved {f.Name} to the Recycle Bin", $"{f.Path}, {Format.Bytes(f.Size)}", FindingScanner.CleanupCat, true);
            LargeFiles = [.. LargeFiles.Where(x => x.File != f)];
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            S.Changes.RecordAction($"Moved {f.Name} to the Recycle Bin", f.Path, FindingScanner.CleanupCat, false, e.Message);
            S.Toasts.Error($"{f.Name} was not moved", e);
        }
        ReadBin();
    }
}

public sealed partial class HistoryItem(ChangeRecord r, RestoreViewModel owner) : ObservableObject
{
    public ChangeRecord Record => r;
    public string Title => r.Title;
    public string Description => r.Description;
    public string When => $"{r.CreatedUtc.ToLocalTime():HH:mm}";
    public string Category => r.Category;
    public string? Technical => r.Op?.Technical;
    public string? Note => r.Note;
    public string? Error => r.Error;
    public bool CanUndo => r.CanUndo;
    public string State => r.Status switch { ChangeStatus.Failed => "Danger", ChangeStatus.UndoFailed => "Danger", ChangeStatus.Undone or ChangeStatus.UndoneNeedsRestart => "Muted", _ => "Ok" };
    public string StatusText => r.Status switch
    {
        ChangeStatus.Applied => "Applied", ChangeStatus.AppliedNeedsRestart => "Applied, restart Windows to finish", ChangeStatus.Failed => "Failed, nothing changed", ChangeStatus.Undone => "Undone",
        ChangeStatus.UndoneNeedsRestart => "Undone, restart Windows to finish", ChangeStatus.UndoFailed => "Could not be undone", _ => "In progress",
    };
    public string? UndoNote => r.IsActive && !r.CanUndo ? r.Op is RemoveAppOp ? "Reinstall it from the Microsoft Store to get it back" : "Cannot be undone from SleekHub" : null;
    public bool CanReinstall => r.IsActive && r.Op is RemoveAppOp;
    [ObservableProperty] public partial bool Expanded { get; set; }
    [RelayCommand] private void Toggle() => Expanded = !Expanded;
    [RelayCommand] private Task Undo() => owner.UndoOneAsync(r);
    [RelayCommand] private Task Reinstall() => owner.ReinstallAsync((RemoveAppOp)r.Op!, r.Title);
}
public sealed record HistoryDay(string Name, IReadOnlyList<HistoryItem> Items);

public sealed partial class RestoreViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Restore Center";
    public override string Section => "Restore";
    [ObservableProperty] public partial string Filter { get; set; } = "All";
    [ObservableProperty] public partial IReadOnlyList<HistoryDay> Days { get; private set; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial int UndoCount { get; private set; }
    [ObservableProperty] public partial bool Busy { get; private set; }

    public override void Enter() { S.Changes.HistoryChanged += Queue; Refresh(); }
    public override void Leave() => S.Changes.HistoryChanged -= Queue;
    private void Queue() => OnUi(Refresh);
    partial void OnFilterChanged(string value) => Refresh();

    private void Refresh()
    {
        var all = S.Changes.History();
        UndoCount = all.Count(r => r.CanUndo);
        var failed = all.Count(r => r.Status is ChangeStatus.Failed or ChangeStatus.UndoFailed);
        Summary = all.Count == 0 ? "" : $"{Format.Count(all.Count, "entry", "entries")}, {UndoCount} can be undone" + (failed > 0 ? $", {failed} failed" : "");
        var show = all.Where(r => Filter switch { "Undo" => r.CanUndo, "Failed" => r.Status is ChangeStatus.Failed or ChangeStatus.UndoFailed, _ => true });
        var today = DateTime.Now.Date;
        Days = [.. show.GroupBy(r => r.CreatedUtc.ToLocalTime().Date).OrderByDescending(g => g.Key).Select(g => new HistoryDay(g.Key == today ? "Today" : g.Key == today.AddDays(-1) ? "Yesterday" : $"{g.Key:d MMMM yyyy}", [.. g.Select(r => new HistoryItem(r, this))]))];
        IsEmpty = Days.Count == 0;
    }

    public async Task UndoOneAsync(ChangeRecord r) { Busy = true; try { await UndoAsync(S, [r]); } finally { Busy = false; } }

    [RelayCommand]
    private async Task UndoAll()
    {
        var all = S.Changes.History().Where(r => r.CanUndo).ToList();
        if (all.Count == 0) return;
        Busy = true;
        try { await UndoAsync(S, all); } finally { Busy = false; }
    }

    /// <summary>Confirms, warns when something else changed the setting since, undoes, and says what happened.</summary>
    public static async Task UndoAsync(AppServices s, IReadOnlyList<ChangeRecord> records)
    {
        var drifted = await Task.Run(() => records.Where(r => { try { return s.Changes.HasDrifted(r); } catch (Exception e) when (e is not OutOfMemoryException) { return false; } }).ToList());
        var note = drifted.Count == 0 ? null : $"Changed again since, by you or another program: {string.Join(", ", drifted.Select(d => d.Title))}. Undoing replaces that newer setting with the original.{(drifted.Any(d => d.Op is StartupShortcutOp) ? " A newer shortcut is left alone." : "")}";
        if (!await s.Dialogs.ConfirmAsync(records.Count == 1 ? $"Undo “{records[0].Title}”?" : $"Undo {records.Count} changes?", "This puts back the exact setting SleekHub saved before changing it." + (records.Any(r => r.Op!.RequiresAdmin) && !SystemOps.IsElevated ? " Windows will ask for permission." : ""), "Undo",
            items: records.Count == 1 ? null : [.. records.Select(r => r.Title)], note: note)) return;
        var done = await s.Changes.UndoAsync(records);
        var bad = done.Where(r => r.Status == ChangeStatus.UndoFailed).ToList();
        var restart = done.Any(r => r.Status == ChangeStatus.UndoneNeedsRestart);
        if (bad.Count > 0) s.Toasts.Show($"{done.Count - bad.Count} undone, {bad.Count} not", string.Join(" ", bad.Select(b => $"{b.Title}: {b.Error}")), ToastKind.Error);
        else s.Toasts.Show(done.Count == 1 ? "Undone" : $"{done.Count} changes undone", restart ? "Restart Windows to finish." : null, ToastKind.Success);
    }

    public async Task ReinstallAsync(RemoveAppOp op, string title)
    {
        Busy = true;
        try
        {
            if (await StoreApps.TryReinstallAsync(op.PackageFamilyName)) S.Toasts.Show($"{title} is back", "Windows still had a copy of the app. Its old data is not restored.", ToastKind.Success);
            else Shell.Actions.Try(() => GameLauncher.OpenUri("ms-windows-store://pdp/?PFN=" + Uri.EscapeDataString(op.PackageFamilyName)), "The Store did not open");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { S.Toasts.Error("It could not be reinstalled", e); }
        finally { Busy = false; }
    }

    [RelayCommand] private void OpenSystemRestore() => Shell.Actions.Try(() => GameLauncher.Launch(new LaunchSpec(LaunchKind.Executable, Path.Combine(Environment.SystemDirectory, "rstrui.exe"))), "System Restore did not open");
    [RelayCommand] private void OpenLog() => Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(S.Log.FilePath), "The log did not open");
}
