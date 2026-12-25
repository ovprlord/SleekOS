using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Cleanup;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class DuplicateItem(DuplicateFile f, DuplicateSet set) : ObservableObject
{
    public DuplicateFile File => f;
    public string Name => Path.GetFileName(f.Path);
    public string Folder => Path.GetDirectoryName(f.Path) ?? "";
    public string Changed => "Changed " + Format.Ago(f.ModifiedUtc);
    private bool _on;
    /// <summary>The last copy cannot be ticked.</summary>
    public bool Selected { get => _on; set { if (value == _on) return; _on = value; set.Changed(this); OnPropertyChanged(); } }
    internal void Set(bool on) { _on = on; OnPropertyChanged(nameof(Selected)); }
    [RelayCommand] private void Show() => set.Owner.Shell.Actions.Try(() => Shell.ShowInExplorer(f.Path), "The folder did not open");
}

public sealed class DuplicateSet : ObservableObject
{
    public DuplicateGroup Group { get; }
    public DuplicatesViewModel Owner { get; }
    public IReadOnlyList<DuplicateItem> Items { get; }
    public string Text => $"{Group.Files.Count} copies of {Format.Bytes(Group.Size)}";
    public DuplicateSet(DuplicateGroup g, DuplicatesViewModel owner) { (Group, Owner) = (g, owner); Items = [.. g.Files.Select(f => new DuplicateItem(f, this))]; }
    internal void Changed(DuplicateItem i)
    {
        if (Items.All(x => x.Selected)) { i.Set(false); Owner.Shell.Toasts.Show("One copy stays", "SleekHub always keeps at least one of each file."); }
        Owner.Sum();
    }
}

/// <summary>Nothing is ticked until the user ticks it, and everything goes to the Recycle Bin.</summary>
public sealed partial class DuplicatesViewModel(ShellViewModel shell, Action changed) : ObservableObject
{
    public ShellViewModel Shell => shell;
    private AppServices S => shell.S;
    private CancellationTokenSource? _cts;
    private const int Shown = 200;
    [ObservableProperty] public partial IReadOnlyList<DuplicateSet> Sets { get; private set; } = [];
    [ObservableProperty] public partial bool Scanned { get; private set; }
    [ObservableProperty] public partial bool Working { get; private set; }
    [ObservableProperty] public partial string Progress { get; private set; } = "";
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RemoveText), nameof(AnySelected))] public partial (int Count, long Bytes) Picked { get; private set; }
    public bool AnySelected => Picked.Count > 0;
    public string RemoveText => $"Move {Format.Count(Picked.Count, "file")} to the Recycle Bin ({Format.Bytes(Picked.Bytes)})";
    public void Sum() { var l = Sets.SelectMany(s => s.Items.Where(i => i.Selected).Select(_ => s.Group.Size)).ToList(); Picked = (l.Count, l.Sum()); }

    public void Stop() => _cts?.Cancel();
    public async Task ScanAsync(string root)
    {
        Stop();
        var cts = _cts = new CancellationTokenSource();
        (Working, Progress) = (true, "Starting…");
        try
        {
            var skip = S.Library.Games.Select(g => g.InstallDir).OfType<string>().Where(d => d.Length > 3).Concat([S.Paths.LocalAppData, S.Paths.RoamingAppData, S.DataDir]).ToList();
            var p = new Progress<string>(x => { if (_cts == cts) Progress = x; });
            var found = await Task.Run(() => Duplicates.Find(root, S.Storage.DeleteBlocked, skip, p, cts.Token), cts.Token);
            Sets = [.. found.Take(Shown).Select(g => new DuplicateSet(g, this))];
            Scanned = true;
            Summary = found.Count == 0 ? "No duplicates over 1 MB." : $"{Format.Count(found.Count, "file")} with extra copies, {Format.Bytes(found.Sum(g => g.Wasted))} in all{(found.Count > Shown ? $". Showing the {Shown} largest" : "")}. Copies with the same contents, whatever their names.";
            Sum();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("The scan stopped", e); }
        finally { if (_cts == cts) Working = false; }
    }

    [RelayCommand] private void KeepOldest() { foreach (var s in Sets) for (var i = 0; i < s.Items.Count; i++) s.Items[i].Set(i > 0); Sum(); }
    [RelayCommand] private void SelectNone() { foreach (var i in Sets.SelectMany(s => s.Items)) i.Set(false); Sum(); }

    [RelayCommand]
    private async Task Remove()
    {
        var sel = Sets.SelectMany(s => s.Items.Where(i => i.Selected).Select(i => (s.Group, i.File.Path))).ToList();
        if (sel.Count == 0) return;
        if (!await S.Dialogs.ConfirmAsync(RemoveText + "?", "At least one copy of each file stays. Space is freed once the Recycle Bin is emptied.", "Move to Recycle Bin", danger: true, items: [.. sel.Select(x => x.Path)])) return;
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bad = new List<string>();
        Working = true;
        Progress = "Moving…";
        await Task.Run(() =>
        {
            foreach (var g in sel.GroupBy(x => x.Group))
            {
                var paths = g.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (Duplicates.CannotRemove(g.Key, paths) is { } why) { bad.Add($"{Path.GetFileName(g.First().Path)}: {why}"); continue; }
                foreach (var p in paths)
                {
                    // Checked again here, not only when the list was made.
                    if (S.Storage.DeleteBlocked(p) is { } no) { bad.Add($"{Path.GetFileName(p)}: {no}"); continue; }
                    try { Platform.Shell.MoveToRecycleBin(p); gone.Add(p); S.Changes.RecordAction($"Moved {Path.GetFileName(p)} to the Recycle Bin", $"Duplicate, {p}, {Format.Bytes(g.Key.Size)}", FindingScanner.CleanupCat, true); }
                    catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException or System.ComponentModel.Win32Exception) { bad.Add($"{Path.GetFileName(p)}: {e.Message}"); }
                }
            }
        });
        Working = false;
        Sets = [.. Sets.Select(s => s.Group with { Files = [.. s.Group.Files.Where(f => !gone.Contains(f.Path))] }).Where(g => g.Files.Count > 1).Select(g => new DuplicateSet(g, this))];
        Sum();
        S.Toasts.Show($"{Format.Count(gone.Count, "file")} moved to the Recycle Bin", bad.Count > 0 ? $"{bad.Count} stayed. " + string.Join(" ", bad.Take(3)) : null, bad.Count > 0 ? ToastKind.Error : ToastKind.Success);
        changed();
    }
}
