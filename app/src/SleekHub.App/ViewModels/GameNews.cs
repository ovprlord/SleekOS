using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class FeedItem(GameNews n, Game g, GameNewsViewModel owner) : ObservableObject
{
    public Game Game => g;
    public bool IsUpdate => n.Update;
    public string Title => n.Title;
    public string Where => $"{g.Title}  ·  {Format.Ago(n.DateUtc)}";
    public string? Cover => g.EffectiveCover;
    public string? Icon => g.IconPath;
    public IReadOnlyList<DocBlock> Text => n.Text;
    public bool HasText => n.Text.Count > 0;
    public bool HasLink => n.Url.Length > 0;
    public string Toggles => Expanded ? "Close" : "Read";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Toggles))] public partial bool Expanded { get; private set; }
    [RelayCommand] private void Toggle() => Expanded = !Expanded;
    [RelayCommand] private void Open() => owner.Shell.Actions.Try(() => GameLauncher.OpenUri(n.Url), "The page did not open");
    [RelayCommand] private void OpenGame() => owner.Shell.Actions.Open(g);
}

/// <summary>What developers posted lately about the Steam games in the library.</summary>
public sealed partial class GameNewsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    private const int MostGames = 40, Step = 30;
    private const string Everything = "All games";
    private static readonly TimeSpan Back = TimeSpan.FromDays(180), Fresh = TimeSpan.FromMinutes(30);
    // Asked for again after half an hour. Leaving the page and coming back costs nothing.
    private static (DateTime AtUtc, SteamNews.Feed Feed)? _cache;

    public override string Title => "Game news";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<FeedItem> Items { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> Games { get; private set; } = [Everything];
    [ObservableProperty] public partial string? Game { get; set; } = Everything;
    [ObservableProperty] public partial bool UpdatesOnly { get; set; }
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Nothing { get; private set; }
    [ObservableProperty] public partial string? Summary { get; private set; }
    [ObservableProperty] public partial bool HasMore { get; private set; }
    private List<FeedItem> _all = [];
    private int _show = Step;
    private CancellationTokenSource? _cts;

    public override void Enter() { if (!Busy) _ = LoadAsync(false); }
    public override void Leave() => _cts?.Cancel();
    [RelayCommand] private Task Refresh() => LoadAsync(true);
    [RelayCommand] private void More() { _show += Step; Fill(); }
    partial void OnGameChanged(string? value) { _show = Step; Fill(); }
    partial void OnUpdatesOnlyChanged(bool value) { _show = Step; Fill(); }

    private async Task LoadAsync(bool again)
    {
        if (Busy) return;
        var games = S.Library.Games.Where(g => g is { Platform: GamePlatform.Steam, Hidden: false } && (g.Installed || g.LastPlayedUtc > DateTime.UtcNow - Back))
            .OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ThenByDescending(g => g.Installed).DistinctBy(g => g.PlatformId).ToList();
        if (games.Count == 0) { (_all, Problem, Summary) = ([], null, null); Nothing = "SleekHub found no Steam games on this PC."; Fill(); return; }
        var asked = games.Take(MostGames).ToList();
        (Busy, Problem, Nothing, Percent) = (true, null, null, 0);
        var ct = (_cts = new()).Token;
        try
        {
            var ids = asked.Select(g => g.PlatformId).ToList();
            if (again || _cache is not { } c || DateTime.UtcNow - c.AtUtc > Fresh)
            {
                var got = await Task.Run(() => SteamNews.FeedAsync(S.Http, ids, DateTime.UtcNow - Back, new Progress<int>(n => Percent = 100.0 * n / ids.Count), ct), ct);
                // What is on screen is better than nothing when the internet is gone.
                if (got.Failed.Count == ids.Count && _all.Count > 0) { Problem = got.Why; return; }
                c = (DateTime.UtcNow, got);
                if (got.Failed.Count == 0) _cache = c;
            }
            var by = asked.ToDictionary(g => g.PlatformId);
            _all = [.. c.Feed.Items.Where(i => by.ContainsKey(i.AppId)).Select(i => new FeedItem(i.News, by[i.AppId], this))];
            Problem = c.Feed.Failed.Count == 0 ? null : c.Feed.Failed.Count == ids.Count ? c.Feed.Why : $"{Format.Count(c.Feed.Failed.Count, "game")} could not be asked. {c.Feed.Why}";
            var keep = Game;
            Games = [Everything, .. _all.Select(i => i.Game.Title).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)];
            Game = Games.Contains(keep) ? keep : Everything;
            Summary = $"The last six months of {Format.Count(asked.Count, "Steam game")}" + (games.Count > asked.Count ? $", the ones you played most recently out of {games.Count}." : ".");
            Fill();
        }
        catch (OperationCanceledException) { }
        finally { Busy = false; }
    }

    private void Fill()
    {
        var l = _all.Where(i => (Game is null or Everything || i.Game.Title == Game) && (!UpdatesOnly || i.IsUpdate)).ToList();
        Items = [.. l.Take(_show)];
        HasMore = l.Count > Items.Count;
        if (_all.Count > 0 || Summary is not null) Nothing = l.Count > 0 || Problem is not null ? null : UpdatesOnly && _all.Count > 0 ? "No updates were posted here in the last six months." : "These games posted nothing in the last six months.";
    }
}
