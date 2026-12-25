using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;

namespace SleekHub.App.ViewModels;

public sealed partial class LimitItem(long id, string title, string? picture, PlayLimitsViewModel owner) : ObservableObject
{
    public long Id => id;
    public string Title => title;
    public string? Picture => picture;
    public int Minutes { get; private set; }
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial string Limit { get; private set; } = "";
    [ObservableProperty] public partial string Played { get; private set; } = "";
    [ObservableProperty] public partial string Left { get; private set; } = "";
    [ObservableProperty] public partial bool Reached { get; private set; }
    public string LessLabel => $"Less time for {title}";
    public string MoreLabel => $"More time for {title}";
    public string RemoveLabel => $"Remove the limit for {title}";
    public void Show(PlayLimit l)
    {
        Minutes = (int)l.Limit.TotalMinutes;
        Percent = l.Percent;
        Limit = PlayLimits.Say(l.Limit);
        Played = $"{PlayLimits.Say(l.Played)} of {PlayLimits.Say(l.Limit)}";
        Reached = l.Reached;
        var d = l.Limit - l.Played;
        Left = !l.Reached ? (d.TotalMinutes < 1 ? "Under a minute left" : $"{PlayLimits.Say(d)} left") : -d < TimeSpan.FromMinutes(1) ? "Reached" : $"Reached, {PlayLimits.Say(-d)} over";
    }
    [RelayCommand] private void Less() => owner.Set(id, PlayLimits.Step(Minutes, false));
    [RelayCommand] private void More() => owner.Set(id, PlayLimits.Step(Minutes, true));
    [RelayCommand] private void Remove() => owner.Remove(this);
}
public sealed record LimitChoice(string Title, string? Picture, string Details, IRelayCommand Add) { public string Label => $"Set a limit for {Title}"; }

public sealed partial class PlayLimitsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    private const int FirstLimit = 5 * 60, FirstTotal = 10 * 60;
    public override string Title => "Play limits";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial LimitItem? All { get; private set; }
    [ObservableProperty] public partial bool NoTotal { get; private set; }
    [ObservableProperty] public partial string TotalText { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<LimitItem> Items { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LimitChoice> Choices { get; private set; } = [];
    [ObservableProperty] public partial string ChoicesTitle { get; private set; } = "";
    [ObservableProperty] public partial string? NoChoices { get; private set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string WeekText { get; private set; } = "";
    public bool NotTracking => !S.Settings.Current.TrackPlaytime;
    private DispatcherTimer? _timer;
    private PlayStats _week = PlayStats.For([], 1, DateTime.UtcNow, TimeZoneInfo.Local);
    private DateOnly _start;

    public override void Enter()
    {
        S.Library.RunningChanged += Queue;
        S.Settings.Changed += Queue;
        Wake();
    }
    public override void Leave() { S.Library.RunningChanged -= Queue; S.Settings.Changed -= Queue; Rest(); }
    public override void Rest() { _timer?.Stop(); _timer = null; }
    public override void Wake()
    {
        Refresh();
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }
    private void Queue() => OnUi(Refresh);
    partial void OnQueryChanged(string value) => Choose();

    private void Refresh()
    {
        var now = DateTime.UtcNow;
        _start = PlayLimits.WeekStart(now, TimeZoneInfo.Local);
        _week = PlayLimits.Week(S.Games, now, TimeZoneInfo.Local);
        WeekText = $"This week began on {_start.ToString("dddd", CultureInfo.CurrentCulture)}. Counting starts again on {_start.AddDays(7).ToString("dddd d MMMM", CultureInfo.CurrentCulture)}.";
        TotalText = _week.Total < TimeSpan.FromMinutes(1) ? "Nothing played this week yet." : $"You played {PlayLimits.Say(_week.Total)} this week.";
        var games = S.Library.Games.ToDictionary(g => g.Id);
        var have = Items.Append(All).OfType<LimitItem>().ToDictionary(i => i.Id);
        var limits = S.PlayLimits.All(_week);
        LimitItem Item(PlayLimit l)
        {
            if (!have.TryGetValue(l.GameId, out var i))
            {
                var g = games.GetValueOrDefault(l.GameId);
                i = new LimitItem(l.GameId, l.GameId == PlayLimits.Everything ? "All games together" : g!.Title, g?.EffectiveCover ?? g?.IconPath, this);
            }
            i.Show(l);
            return i;
        }
        All = limits.FirstOrDefault(l => l.GameId == PlayLimits.Everything) is { } a ? Item(a) : null;
        NoTotal = All is null;
        // The same rows stay in place, so a button keeps the keyboard focus while its numbers change.
        var next = limits.Where(l => games.ContainsKey(l.GameId)).Select(Item).OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (!next.SequenceEqual(Items)) Items = next;
        OnPropertyChanged(nameof(NotTracking));
        Choose();
    }

    private void Choose()
    {
        var taken = Items.Select(i => i.Id).ToHashSet();
        var played = _week.Games.ToDictionary(g => g.GameId, g => g.Played);
        var q = Query.Trim();
        var games = S.Library.Games.Where(g => !g.Hidden && !taken.Contains(g.Id));
        var pick = (q.Length > 0
            ? games.Where(g => g.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)).OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase)
            : games.Where(g => played.ContainsKey(g.Id)).OrderByDescending(g => played[g.Id])).Take(8).ToList();
        var next = pick.Select(g => new LimitChoice(g.Title, g.EffectiveCover ?? g.IconPath, played.TryGetValue(g.Id, out var t) ? $"{Say(t)} this week" : "Not played this week", new RelayCommand(() => { Query = ""; Set(g.Id, FirstLimit); }))).ToList();
        if (!next.Select(c => (c.Title, c.Details)).SequenceEqual(Choices.Select(c => (c.Title, c.Details)))) Choices = next;
        ChoicesTitle = q.Length > 0 ? "Found" : "Played this week";
        NoChoices = pick.Count > 0 ? null : q.Length > 0 ? $"No game without a limit matches \"{q}\"." : "Search for a game to give it a limit. Games you play this week show up here by themselves.";
    }
    private static string Say(TimeSpan t) => t < TimeSpan.FromMinutes(1) ? "Under a minute" : PlayLimits.Say(t);

    [RelayCommand] private void AddTotal() => Set(PlayLimits.Everything, FirstTotal);
    [RelayCommand] private void ClearQuery() => Query = "";
    [RelayCommand] private void OpenSettings() => Shell.Navigate<SettingsViewModel>("Settings", s => s.Tab = "Library");
    public void Set(long id, int minutes) { Shell.Actions.Try(() => S.PlayLimits.Set(id, minutes, _week, _start), "The limit was not saved"); Refresh(); }
    public void Remove(LimitItem i)
    {
        var was = i.Minutes;
        Set(i.Id, 0);
        S.Toasts.Show("Limit removed", i.Title, ToastKind.Info, "Undo", () => Set(i.Id, was));
    }
}
