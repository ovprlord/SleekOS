using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Controls;
using SleekHub.Core;
using SleekHub.Core.Games;

namespace SleekHub.App.ViewModels;

public sealed record PlayedGame(string Title, string? Picture, string Time, string Details, double Share, IRelayCommand? Open);

/// <summary>How long you played, from the sessions SleekHub recorded itself.</summary>
public sealed partial class PlaytimeViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Playtime";
    public override string Section => "Library";
    [ObservableProperty] public partial string Range { get; set; } = "30";
    [ObservableProperty] public partial IReadOnlyList<Bar> Bars { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<PlayedGame> Games { get; private set; } = [];
    [ObservableProperty] public partial string Total { get; private set; } = "";
    [ObservableProperty] public partial string PerDay { get; private set; } = "";
    [ObservableProperty] public partial string Longest { get; private set; } = "";
    [ObservableProperty] public partial string Days { get; private set; } = "";
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial bool HasData { get; private set; }
    public string EmptyText => S.Settings.Current.TrackPlaytime ? "Play something with SleekHub open, or resting in the notification area, and it shows up here." : "Playtime tracking is off. You can turn it on in Settings › Library.";

    public override void Enter() { S.Library.RunningChanged += Queue; Refresh(); }
    public override void Leave() => S.Library.RunningChanged -= Queue;
    private void Queue() => OnUi(Refresh);
    partial void OnRangeChanged(string value) => Refresh();

    [ObservableProperty] public partial string Month { get; private set; } = "";
    [RelayCommand] private void ShowYear() => Shell.Open(new YearViewModel(Shell));
    private void Refresh()
    {
        var month = DateTime.Today.AddDays(1 - DateTime.Today.Day);
        Month = Backlog.Month(S.Games.SessionsSince(month.ToUniversalTime()), S.Backlog.All().Values, month, TimeZoneInfo.Local);
        var days = int.Parse(Range);
        var s = PlayStats.For(S.Games.SessionsSince(DateTime.UtcNow.AddDays(-days - 1)), days, DateTime.UtcNow, TimeZoneInfo.Local);
        Bars = [.. s.Days.Select(d => new Bar(d.Day.ToString("ddd d MMM"), d.Played.TotalMinutes, d.Played > TimeSpan.Zero ? Format.Playtime(d.Played) : "Nothing played"))];
        var games = S.Library.Games.ToDictionary(g => g.Id);
        var most = s.Games.Count > 0 ? s.Games[0].Played.TotalSeconds : 1;
        Games = [.. s.Games.Take(20).Select(g =>
        {
            var game = games.GetValueOrDefault(g.GameId);
            return new PlayedGame(game?.Title ?? "A game no longer in the library", game?.EffectiveCover ?? game?.IconPath, Format.Playtime(g.Played), Format.Count(g.Sessions, "session"), 100 * g.Played.TotalSeconds / most,
                game is null ? null : new RelayCommand(() => Shell.Actions.Open(game)));
        })];
        Total = Format.Playtime(s.Total);
        PerDay = s.DaysPlayed == 0 ? "None" : Format.Playtime(s.Total / s.DaysPlayed);
        Longest = Format.Playtime(s.Longest);
        Days = $"{s.DaysPlayed} of {days}";
        IsEmpty = s.Games.Count == 0;
        HasData = !IsEmpty;
    }
}
