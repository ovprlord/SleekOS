using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.Core.Games;
using SleekHub.Core.Input;

namespace SleekHub.App.ViewModels;

/// <summary>A game or a pinned app in the full-screen view.</summary>
public sealed partial class BigItem(string key, string title, string? cover, string? icon, string line, bool favorite, bool isGame, Action play, Action? details, Action? star) : ObservableObject
{
    public string Key => key;
    public string Title => title;
    public string? Cover => cover;
    public string? Icon => icon;
    public string Line => line;
    public bool Favorite => favorite;
    public bool IsGame => isGame;
    public string Verb => isGame ? "Play" : "Open";
    [RelayCommand] private void Play() => play();
    [RelayCommand] private void Details() => details?.Invoke();
    [RelayCommand] private void Star() => star?.Invoke();
}

public sealed partial class BigTab(string name, Action<BigTab> pick) : ObservableObject
{
    public string Name => name;
    [ObservableProperty] public partial bool Selected { get; set; }
    [RelayCommand] private void Pick() => pick(this);
}

/// <summary>SleekHub across the whole screen, made for a controller and a sofa. It is SleekHub's own window and never sits on top of a game.</summary>
public sealed partial class BigScreenViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
    public IReadOnlyList<BigTab> Tabs { get; }
    [ObservableProperty] public partial IReadOnlyList<BigItem> Items { get; private set; } = [];
    [ObservableProperty] public partial BigItem? Selected { get; set; }
    [ObservableProperty] public partial string Clock { get; private set; } = "";
    [ObservableProperty] public partial string Empty { get; private set; } = "";
    /// <summary>Shows the controller's buttons at the bottom, or the keyboard's.</summary>
    [ObservableProperty] public partial bool Pad { get; set; }
    private int _tab;

    public BigScreenViewModel(ShellViewModel shell)
    {
        _shell = shell;
        Tabs = [.. new[] { "Recent", "All games", "Favourites", "Apps" }.Select(n => new BigTab(n, t => Go(Tabs!.ToList().IndexOf(t))))];
        _clock.Tick += (_, _) => Clock = $"{DateTime.Now:HH:mm}";
        Tabs[0].Selected = true;
    }

    public void Enter()
    {
        _shell.S.Library.Changed += Queue; _shell.S.Library.RunningChanged += Queue;
        Clock = $"{DateTime.Now:HH:mm}";
        _clock.Start();
        Fill(Selected?.Key);
        if (_tab == 0 && Items.Count == 0) Go(1); // nothing played yet
    }
    public void Leave() { _shell.S.Library.Changed -= Queue; _shell.S.Library.RunningChanged -= Queue; _clock.Stop(); }
    private void Queue() => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => Fill(Selected?.Key));

    private void Go(int tab)
    {
        tab = Math.Clamp(tab, 0, Tabs.Count - 1);
        if (tab == _tab) return;
        _tab = tab;
        for (var i = 0; i < Tabs.Count; i++) Tabs[i].Selected = i == tab;
        Fill(null);
    }

    private void Fill(string? keep)
    {
        var s = _shell.S;
        var games = s.Library.Games.Where(g => g is { Hidden: false, Installed: true }).ToList();
        var running = s.Library.Running.Select(r => r.Game.Id).ToHashSet();
        BigItem Game(Game g)
        {
            var i = new GameItem(_shell, g);
            return new BigItem("g" + g.Id, g.Title, i.Cover, i.Icon, string.Join("  ·  ", new[] { i.Details, i.PlaytimeText, running.Contains(g.Id) || g.LastPlayedUtc is null ? null : i.LastPlayedText }.OfType<string>()), g.Favorite, true,
                () => _ = _shell.Actions.PlayAsync(g), () => { _shell.CloseBig(); _shell.Actions.Open(g); }, () => _shell.Actions.ToggleFavorite(g));
        }
        Items = _tab switch
        {
            0 => [.. games.Where(g => g.LastPlayedUtc is not null || running.Contains(g.Id)).OrderByDescending(g => running.Contains(g.Id)).ThenByDescending(g => g.LastPlayedUtc).Take(20).Select(Game)],
            1 => [.. games.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).Select(Game)],
            2 => [.. games.Where(g => g.Favorite).OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).Select(Game)],
            _ => [.. s.Pins.All().Select(p => new BigItem("p" + p.Id, p.Title, null, p.IconPath, p.IsWebsite ? "Opens in your browser" : "App on this PC", false, false, () => _shell.Actions.Start(p.Launch, p.Title), null, null))],
        };
        Selected = Items.FirstOrDefault(i => i.Key == keep) ?? Items.FirstOrDefault();
        Empty = Items.Count > 0 ? "" : _tab switch { 0 => "Games you play show up here", 1 => "No games found yet", 2 => "Star a game and it shows up here", _ => "Websites and apps you pin show up here" };
    }

    [RelayCommand] private void Close() => _shell.CloseBig();

    public void Press(PadKey k)
    {
        var at = Selected is null ? -1 : Items.ToList().IndexOf(Selected);
        void Move(int by) { if (Items.Count > 0) Selected = Items[Math.Clamp(at + by, 0, Items.Count - 1)]; }
        switch (k)
        {
            case PadKey.Left: Move(-1); break;
            case PadKey.Right: Move(1); break;
            case PadKey.PageBack: Move(-6); break;
            case PadKey.PageForward: Move(6); break;
            case PadKey.Up or PadKey.PreviousTab: Go(_tab - 1); break;
            case PadKey.Down or PadKey.NextTab: Go(_tab + 1); break;
            case PadKey.Accept: Selected?.PlayCommand.Execute(null); break;
            case PadKey.Details: if (Selected is { IsGame: true } d) d.DetailsCommand.Execute(null); break;
            case PadKey.Favorite: if (Selected is { IsGame: true } f) f.StarCommand.Execute(null); break;
            case PadKey.Back or PadKey.Menu: _shell.CloseBig(); break;
        }
    }
}
