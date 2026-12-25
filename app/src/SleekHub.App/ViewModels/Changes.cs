using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Changes;
using SleekHub.Core.Cleanup;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class FindingItem(Finding f, Action changed, AppServices s) : ObservableObject
{
    public Finding Finding => f;
    public string Name => f.Name;
    public string Description => f.Description;
    public string Status => f.Status;
    public string Why => f.Why;
    public string Benefit => f.Benefit;
    public string RiskText => RiskName(f.Risk);
    public RiskLevel Risk => f.Risk;
    public string ReversibleText => f.ReversibleText;
    public bool Reversible => f.Reversible;
    public bool Recommended => f.Recommended;
    public bool HasDocs => f.DocsUrl is not null;
    public string? Technical => f.Op?.Technical ?? f.Cleanup?.Target.Roots.Aggregate((a, b) => a + Environment.NewLine + b);
    [ObservableProperty] public partial bool Selected { get; set; }
    [ObservableProperty] public partial bool Expanded { get; set; }
    partial void OnSelectedChanged(bool value) => changed();
    [RelayCommand] private void ToggleDetails() => Expanded = !Expanded;
    [RelayCommand] private void Docs() { try { GameLauncher.OpenUri(f.DocsUrl!); } catch (LaunchException e) { s.Toasts.Error("The page did not open", e); } }

    public static string RiskName(RiskLevel r) => r switch { RiskLevel.Low => "Low risk", RiskLevel.Moderate => "Some trade-offs", _ => "Higher risk" };
}

public sealed record FindingGroup(string Name, string Description, IReadOnlyList<FindingItem> Items)
{
    public string Count => Format.Count(Items.Count, "item");
}

/// <summary>A selectable list of findings with one Apply button. Used by the optimizer, the debloater and Quick Optimize.</summary>
public sealed partial class FindingList(AppServices s) : ObservableObject
{
    [ObservableProperty] public partial IReadOnlyList<FindingGroup> Groups { get; private set; } = [];
    [ObservableProperty] public partial string SelectionText { get; private set; } = "Nothing selected";
    [ObservableProperty] public partial bool HasSelection { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    private bool _quiet;
    public IEnumerable<FindingItem> All => Groups.SelectMany(g => g.Items);
    /// <summary>Runs after changes were applied, so the page can rescan.</summary>
    public Func<Task>? Applied { get; set; }

    public void Load(IEnumerable<Finding> findings, Func<Finding, (string Name, string Description, int Order)> group)
    {
        var keep = All.Where(i => i.Selected).Select(i => i.Finding.Id).ToHashSet();
        _quiet = true;
        Groups = [.. findings.GroupBy(group).OrderBy(g => g.Key.Order).Select(g => new FindingGroup(g.Key.Name, g.Key.Description,
            [.. g.Select(f => new FindingItem(f, Changed, s) { Selected = keep.Contains(f.Id) })]))];
        _quiet = false;
        IsEmpty = Groups.Count == 0;
        Changed();
    }

    public void Select(Func<Finding, bool> which)
    {
        _quiet = true;
        foreach (var i in All) i.Selected = which(i.Finding);
        _quiet = false;
        Changed();
    }

    private void Changed()
    {
        if (_quiet) return;
        var n = All.Count(i => i.Selected);
        HasSelection = n > 0;
        var bytes = All.Where(i => i.Selected).Sum(i => i.Finding.Cleanup?.TotalBytes ?? 0);
        SelectionText = n == 0 ? "Nothing selected" : $"{n} selected" + (bytes > 0 ? $", up to {Format.Bytes(bytes)} to free" : "");
    }

    [RelayCommand] private void Clear() => Select(_ => false);

    [RelayCommand]
    private async Task Review()
    {
        var picked = All.Where(i => i.Selected).Select(i => i.Finding).ToList();
        if (picked.Count == 0) return;
        if (await s.Dialogs.ShowAsync(new ChangesDialog(s, picked)) && Applied is { } a) await a();
    }
}

public enum ChangesStage { Confirm, Working, Done }
public sealed record ConfirmGroup(string Name, RiskLevel Risk, IReadOnlyList<Finding> Items);
public sealed record ChangeResultRow(string Name, bool Ok, string Text);

/// <summary>The one place changes are confirmed: shows exactly what will happen, does it, then reports each item separately.</summary>
public sealed partial class ChangesDialog : DialogBase
{
    private readonly AppServices _s;
    private readonly IReadOnlyList<Finding> _items;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title), nameof(CanDismiss))] public partial ChangesStage Stage { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<ChangeResultRow> Results { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? RestoreNote { get; private set; }
    [ObservableProperty] public partial bool NeedsRestart { get; private set; }
    [ObservableProperty] public partial string Progress { get; private set; } = "";
    [ObservableProperty] public partial bool ShowTechnical { get; set; }

    public ChangesDialog(AppServices s, IReadOnlyList<Finding> items)
    {
        (_s, _items) = (s, items);
        Groups = [.. items.GroupBy(i => i.Risk).OrderBy(g => g.Key).Select(g => new ConfirmGroup(FindingItem.RiskName(g.Key), g.Key, [.. g]))];
        NeedsAdmin = items.Any(i => i.Op?.RequiresAdmin == true) && !SystemOps.IsElevated;
        MakesRestorePoint = items.Any(i => i.Op?.RequiresAdmin == true) && s.Settings.Current.CreateRestorePoints;
        var final = items.Count(i => !i.Reversible);
        FinalText = final == 0 ? null : final == items.Count ? OnlyFiles ? "They are deleted for good, not moved to the Recycle Bin." : "This cannot be undone from SleekHub." : $"{final} of these cannot be undone from SleekHub: {string.Join(", ", items.Where(i => !i.Reversible).Select(i => i.Name))}.";
        Technical = string.Join(Environment.NewLine, items.Select(i => i.Op?.Technical ?? $"Delete {i.Cleanup!.Files.Count:N0} files in {string.Join(", ", i.Cleanup.Target.Roots)}"));
    }

    public IReadOnlyList<ConfirmGroup> Groups { get; }
    public bool NeedsAdmin { get; }
    public bool MakesRestorePoint { get; }
    public string? FinalText { get; }
    public string Technical { get; }
    private bool OnlyFiles => _items.All(i => i.Op is null);
    public string ApplyText => OnlyFiles ? $"Delete {Format.Bytes(_items.Sum(i => i.Cleanup!.TotalBytes))}" : _items.Count == 1 ? "Apply" : $"Apply {_items.Count} changes";
    public override string Title => Stage switch { ChangesStage.Confirm => OnlyFiles ? "Delete these files?" : _items.Count == 1 ? "Apply this change?" : $"Apply these {_items.Count} changes?", ChangesStage.Working => "Working…", _ => Results.All(r => r.Ok) ? "Done" : "Finished, with problems" };
    public override double Width => 620;
    public override bool CanDismiss => Stage != ChangesStage.Working;
    [RelayCommand] private void ToggleTechnical() => ShowTechnical = !ShowTechnical;
    [RelayCommand] private void Close() => Finish(true);

    [RelayCommand]
    private async Task Apply()
    {
        if (Stage != ChangesStage.Confirm) return;
        Stage = ChangesStage.Working;
        var rows = new List<ChangeResultRow>();
        long freed = 0;
        var declined = false;
        try
        {
            var changes = _items.Where(i => i.Request is not null).ToList();
            if (changes.Count > 0)
            {
                Progress = NeedsAdmin ? "Windows will ask for permission. Say no to leave everything as it is." : "Applying changes…";
                var done = await _s.Changes.ApplyAsync([.. changes.Select(c => c.Request!)]);
                foreach (var r in done)
                {
                    var ok = r.Status is ChangeStatus.Applied or ChangeStatus.AppliedNeedsRestart;
                    rows.Add(new ChangeResultRow(r.Title, ok, ok ? r.Status == ChangeStatus.AppliedNeedsRestart ? "Applied. Restart Windows to finish." : "Applied and checked." : r.Error ?? "Failed."));
                }
                declined = done.Any(r => r.Error == PromptDeclinedException.Text);
                NeedsRestart = done.Any(r => r.Status == ChangeStatus.AppliedNeedsRestart);
                RestoreNote = done.Select(r => r.Note).FirstOrDefault(n => n is not null);
            }
            foreach (var c in _items.Where(i => i.Cleanup is not null))
            {
                if (declined) { rows.Add(new ChangeResultRow(c.Name, false, "Not cleaned, because the administrator prompt was declined.")); continue; }
                Progress = $"Cleaning {c.Name}…";
                var (row, bytes) = await CleanAsync(_s, c.Cleanup!, null);
                rows.Add(row);
                freed += bytes;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _s.Log.Error("Applying changes", e);
            rows.Add(new ChangeResultRow("Stopped early", false, e.Message + " Open the Restore Center to see what was done."));
        }
        Results = rows;
        var good = rows.Count(r => r.Ok);
        Summary = (good == rows.Count ? $"{Format.Count(good, "item")} finished." : $"{good} finished, {rows.Count - good} did not.") + (freed > 0 ? $" {Format.Bytes(freed)} freed." : "");
        Stage = ChangesStage.Done;
    }

    /// <summary>Runs one cleanup and writes it to the history, including what was skipped.</summary>
    public static async Task<(ChangeResultRow Row, long Freed)> CleanAsync(AppServices s, CleanupScan scan, IProgress<double>? progress)
    {
        try
        {
            var o = await Task.Run(() => s.Cleaner.Clean(scan, progress, default));
            var text = $"{Format.Bytes(o.FreedBytes)} freed from {Format.Count(o.Deleted, "file")}." + (o.Skipped > 0 ? $" {Format.Count(o.Skipped, "file")} skipped because they are in use or changed." : "");
            s.Changes.RecordAction("Cleaned " + scan.Target.Name, text, FindingScanner.CleanupCat, true);
            return (new ChangeResultRow(scan.Target.Name, o.Deleted > 0 || o.Skipped == 0, text), o.FreedBytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            s.Changes.RecordAction("Cleaned " + scan.Target.Name, "Stopped by an error.", FindingScanner.CleanupCat, false, e.Message);
            return (new ChangeResultRow(scan.Target.Name, false, e.Message), 0);
        }
    }
}
