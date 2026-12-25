using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Monitoring;

namespace SleekHub.App.ViewModels;

/// <param name="Day">Set on the first row of a day only, where the heading goes.</param>
public sealed record ChangeRow(string? Day, string Icon, string Title, string Text, string Kind, bool Gone);

public sealed partial class WhatChangedViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    private sealed record Fact(DateTime AtUtc, PcKind Kind, string Icon, string Title, string Text, bool Gone);
    private static readonly (string Name, int Days)[] Spans = [("Last 7 days", 7), ("Last 30 days", 30), ("Last 3 months", 91), ("Last year", 365), ("Everything", 0)];

    public override string Title => "What changed?";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    public IReadOnlyList<string> Times { get; } = [.. Spans.Select(s => s.Name)];
    [ObservableProperty] public partial string Time { get; set; } = "Last 30 days";
    [ObservableProperty] public partial string Kind { get; set; } = "All";
    [ObservableProperty] public partial IReadOnlyList<ChangeRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial string? Nothing { get; private set; }
    [ObservableProperty] public partial string? Missing { get; private set; }
    [ObservableProperty] public partial string? Status { get; private set; }
    [ObservableProperty] public partial bool CanForget { get; private set; }
    public bool Watch
    {
        get => S.Settings.Current.WatchChanges;
        set { S.Settings.Update(x => x.WatchChanges = value); OnPropertyChanged(); if (value) _ = Check(); else Say(); }
    }
    partial void OnTimeChanged(string value) => Show();
    partial void OnKindChanged(string value) => Show();
    private List<Fact> _all = [];
    private HashSet<string> _silent = []; // kinds Windows did not tell about
    public override void Enter() => _ = Load(false);

    [RelayCommand] private Task Check() => Load(true);
    private async Task Load(bool compare)
    {
        if (Busy) return;
        Busy = true;
        Nothing = null;
        try
        {
            compare &= Watch;
            var had = S.PcChanges.LastCheck is not null;
            var (facts, silent, news) = await Task.Run(() =>
            {
                var now = S.Inventory.Read();
                var n = compare ? S.PcChanges.Compare(now, DateTime.UtcNow) : null;
                var updates = S.Inventory.UpdateHistory();
                var none = Enum.GetValues<PcKind>().Where(k => !now.ContainsKey(k) || k == PcKind.Windows && updates is null).Select(k => k.ToString()).ToHashSet();
                return (Facts(now, updates ?? [], S.PcChanges.Log(), S.PcChanges.Since), none, n);
            });
            (_all, _silent) = (facts, silent);
            if (news is not null && had) S.Toasts.Show(news.Count == 0 ? "Nothing changed since the last look" : Format.Count(news.Count, "change") + " since the last look", null, ToastKind.Success);
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is Microsoft.Data.Sqlite.SqliteException) { S.Toasts.Error("The list could not be read", e); }
        finally { Busy = false; }
        Say();
        Show();
    }

    /// <summary>What SleekHub noticed itself, together with the days Windows and installers wrote down.</summary>
    private static List<Fact> Facts(IReadOnlyDictionary<PcKind, IReadOnlyList<PcItem>> now, IReadOnlyList<PcItem> updates, IReadOnlyList<PcChange> log, DateTime? since)
    {
        var l = log.Select(c => new Fact(c.AtUtc, c.Kind, c.Removed ? "minus" : c.Added ? "plus" : "refresh-cw", c.Name, $"{c.Text}. Noticed at {c.AtUtc.ToLocalTime():HH:mm}", c.Removed)).ToList();
        // After the day SleekHub started looking, its own notes count. Nothing should be on the list twice.
        static DateTime Day(DateTime utc) => utc.ToLocalTime().Date;
        var noted = log.Select(c => (c.Kind, c.Key.ToLowerInvariant(), Day(c.AtUtc))).ToHashSet();
        l.AddRange(now.Values.SelectMany(v => v).Where(i => i.DateUtc is { } d && (since is not { } s || Day(d) <= Day(s)) && !noted.Contains((i.Kind, i.Key.ToLowerInvariant(), Day(d))))
            .Select(i => new Fact(i.DateUtc!.Value, i.Kind, "download", i.Name, i.Value is { Length: > 0 } v ? $"Installed or last updated on this day, version {v}" : "Installed or last updated on this day", false)));
        l.AddRange(updates.Select(u => new Fact(u.DateUtc!.Value, PcKind.Windows, "download", u.Name, "Installed by Windows Update", false)));
        return [.. l.OrderByDescending(f => f.AtUtc)];
    }

    private void Say()
    {
        var last = S.PcChanges.LastCheck;
        CanForget = last is not null;
        Status = last is null ? null : Watch ? $"Looked {Format.Ago(last)}. SleekHub looks once a day while it runs." : $"Off. The list from {Format.Ago(last)} is kept until you delete it.";
    }
    private void Show()
    {
        var days = Spans.First(s => s.Name == Time).Days;
        var from = days == 0 ? DateTime.MinValue : DateTime.Now.Date.AddDays(1 - days);
        DateTime? day = null;
        var l = new List<ChangeRow>();
        foreach (var f in _all.Where(f => Kind == "All" || f.Kind.ToString() == Kind))
        {
            var at = f.AtUtc.ToLocalTime();
            if (at < from) continue;
            string? head = null;
            if (day != at.Date) (day, head) = (at.Date, at.Date == DateTime.Now.Date ? "Today" : at.Date == DateTime.Now.Date.AddDays(-1) ? "Yesterday" : at.ToString(at.Year == DateTime.Now.Year ? "dddd, d MMMM" : "d MMMM yyyy"));
            l.Add(new(head, f.Icon, f.Title, f.Text, f.Kind switch { PcKind.Program => "Program", PcKind.StoreApp => "Store app", PcKind.Startup => "Startup", PcKind.Driver => "Graphics driver", _ => "Windows" }, f.Gone));
        }
        Rows = l;
        Missing = Busy ? null : Kind switch
        {
            "All" when _silent.Contains("StoreApp") && _silent.Contains("Windows") => "Windows did not hand out its Store apps and update history, so they are missing here.",
            "All" or "StoreApp" when _silent.Contains("StoreApp") => "Windows did not hand out the list of Store apps, so they are missing here.",
            "All" or "Windows" when _silent.Contains("Windows") => "Windows did not hand out its update history, so updates are missing here.",
            "Program" or "Startup" or "Driver" when _silent.Contains(Kind) => "Windows did not hand out this list.",
            _ => null,
        };
        Nothing = l.Count > 0 || Busy || Missing is not null ? null : Kind switch
        {
            "Startup" or "Driver" when !Watch => "Windows keeps no dates for these. Turn the switch on, and SleekHub notices changes from now on.",
            _ => "Nothing in this time.",
        };
    }

    [RelayCommand]
    private async Task Forget()
    {
        if (!await S.Dialogs.ConfirmAsync("Delete the list?", "SleekHub forgets what was installed and every change it noticed. Nothing on your PC changes.", "Delete", true)) return;
        S.Settings.Update(x => x.WatchChanges = false);
        OnPropertyChanged(nameof(Watch));
        await Task.Run(S.PcChanges.Forget);
        await Load(false);
    }
}
