using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

/// <summary>Everything a user can do with a game, shared by every place a game is shown.</summary>
public sealed class GameActions(ShellViewModel shell)
{
    private AppServices S => shell.S;
    private (long Id, long At) _last;

    public void Open(Game g) => shell.Open(new GameDetailViewModel(shell, g));

    public async Task PlayAsync(Game g, LaunchSpec? variant = null)
    {
        // A double-click must not start the game twice.
        if (_last.Id == g.Id && Environment.TickCount64 - _last.At < 3000) return;
        _last = (g.Id, Environment.TickCount64);
        if (!g.Installed) { S.Toasts.Show($"{g.Title} is not installed", $"{PlatformInfo.Name(g.Platform)} no longer lists it. Install it there and it will be ready to play again.", ToastKind.Error); return; }
        var profile = S.Games.Profile(g.Id);
        if (profile.CheckBackgroundApps && !await S.Dialogs.ShowAsync(new BackgroundAppsDialog(S, g.Title))) { _last = default; return; }
        try
        {
            await Task.Run(() => S.Library.Launch(g, variant));
            S.Toasts.Show($"Starting {g.Title}", g.Platform is GamePlatform.Steam or GamePlatform.Epic or GamePlatform.Prism ? $"Through {PlatformInfo.Name(g.Platform)}" : null);
            if (profile.MinimizeOnLaunch) { await Task.Delay(900); shell.RequestMinimize(); }
        }
        catch (LaunchException e) { _last = default; S.Toasts.Error($"{g.Title} did not start", e); }
    }

    public void Start(LaunchSpec spec, string name)
    {
        try { GameLauncher.Launch(spec); }
        catch (LaunchException e) { S.Toasts.Error($"{name} did not open", e); }
    }

    public void ToggleFavorite(Game g) { S.Games.SetFavorite(g.Id, !g.Favorite); S.Library.Reload(); }

    public async Task EditAsync(Game g)
    {
        if (await S.Dialogs.ShowAsync(new EditGameDialog(S, g))) S.Library.Reload();
    }

    public async Task AddAsync()
    {
        if (await S.Dialogs.ShowAsync(new EditGameDialog(S, null))) S.Library.Reload();
    }

    public async Task RemoveAsync(Game g)
    {
        if (!await S.Dialogs.ConfirmAsync($"Remove {g.Title} from SleekHub?", "The game stays installed and none of its files are touched. It only leaves this library.", "Remove",
            note: g.Platform == GamePlatform.Manual ? "You added this game by hand, so its details and tracked playtime here are deleted." : "You can bring it back with Settings › Library › Show removed games.")) return;
        S.Games.Remove(g);
        S.Library.Reload();
        if (shell.Page is GameDetailViewModel) shell.GoBack();
    }

    public void OpenFolder(Game g) => Try(() => Shell.OpenFolder(g.InstallDir!), "The folder did not open");

    public void Try(Action a, string failure)
    {
        try { a(); }
        catch (Exception e) when (e is LaunchException or System.ComponentModel.Win32Exception || SafeIo.IsExpected(e)) { S.Toasts.Error(failure, e); }
    }
}

public sealed partial class GameItem : ObservableObject
{
    private readonly ShellViewModel _shell;
    public Game Game { get; private set; }
    public GameItem(ShellViewModel shell, Game g) { (_shell, Game) = (shell, g); UpdateRunning(); }

    public string Title => Game.Title;
    public string? Cover => Game.EffectiveCover;
    public string? Icon => Game.IconPath;
    public string Platform => PlatformInfo.Name(Game.Platform);
    public string Details => Game.Subtitle is { Length: > 0 } s && Game.Platform is GamePlatform.Prism or GamePlatform.Minecraft ? s : Platform;
    public string PlaytimeText => Running ? "Playing now" : Game.Playtime > TimeSpan.Zero ? Format.Playtime(Game.Playtime) : Game.LastPlayedUtc is null ? "Not played yet" : "Played";
    public string LastPlayedText => Running ? "Playing now" : Game.LastPlayedUtc is { } d ? $"Played {Format.Ago(d)}" : "Not played yet";
    public string AddedText => $"Added {Format.Ago(Game.AddedUtc)}";
    public bool Favorite => Game.Favorite;
    public string FavoriteLabel => Game.Favorite ? "Remove from favourites" : "Add to favourites";
    public bool Installed => Game.Installed;
    public bool HasFolder => Game.InstallDir is { } d && Directory.Exists(d);
    [ObservableProperty] public partial bool Running { get; private set; }

    public void Update(Game g) { Game = g; UpdateRunning(); OnPropertyChanged(string.Empty); }
    public void UpdateRunning()
    {
        Running = _shell.S.Library.Running.Any(r => r.Game.Id == Game.Id);
        OnPropertyChanged(nameof(PlaytimeText)); OnPropertyChanged(nameof(LastPlayedText));
    }

    [RelayCommand] private Task Play() => _shell.Actions.PlayAsync(Game);
    [RelayCommand] private void Open() => _shell.Actions.Open(Game);
    [RelayCommand] private void ToggleFavorite() => _shell.Actions.ToggleFavorite(Game);
    [RelayCommand] private Task Edit() => _shell.Actions.EditAsync(Game);
    [RelayCommand] private Task Remove() => _shell.Actions.RemoveAsync(Game);
    [RelayCommand] private void OpenFolder() => _shell.Actions.OpenFolder(Game);
}

/// <summary>Keeps one GameItem per game, so lists can update in place without flicker.</summary>
public sealed class GameItems(ShellViewModel shell)
{
    private readonly Dictionary<long, GameItem> _items = [];
    public GameItem For(Game g)
    {
        if (!_items.TryGetValue(g.Id, out var i)) return _items[g.Id] = new GameItem(shell, g);
        if (!ReferenceEquals(i.Game, g)) i.Update(g); else i.UpdateRunning();
        return i;
    }
    public IReadOnlyList<GameItem> For(IEnumerable<Game> g) => [.. g.Select(For)];
}

public sealed partial class LibraryViewModel : PageViewModel
{
    public override string Title => "Game Library";
    public override string Section => "Library";
    public const string AllPlatforms = "All platforms", AllCategories = "All categories";
    public static IReadOnlyList<string> Sorts { get; } = ["Recently played", "Name", "Most played", "Recently added"];

    private readonly GameItems _cache;
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial string Sort { get; set; } = "Recently played";
    [ObservableProperty] public partial string PlatformFilter { get; set; } = AllPlatforms;
    [ObservableProperty] public partial string Category { get; set; } = AllCategories;
    [ObservableProperty] public partial bool FavoritesOnly { get; set; }
    [ObservableProperty] public partial bool ShowUninstalled { get; set; }
    [ObservableProperty] public partial IReadOnlyList<GameItem> Items { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> PlatformOptions { get; private set; } = [AllPlatforms];
    [ObservableProperty] public partial IReadOnlyList<string> CategoryOptions { get; private set; } = [AllCategories];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial bool Scanning { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial bool NoMatches { get; private set; }

    public LibraryViewModel(ShellViewModel shell) : base(shell) => _cache = new GameItems(shell);

    public override void Enter()
    {
        S.Library.Changed += Queue; S.Library.RunningChanged += Queue;
        Refresh();
    }
    public override void Leave() { S.Library.Changed -= Queue; S.Library.RunningChanged -= Queue; }
    private void Queue() => OnUi(Refresh);

    partial void OnSearchChanged(string value) => Refresh();
    partial void OnSortChanged(string value) => Refresh();
    partial void OnPlatformFilterChanged(string value) => Refresh();
    partial void OnCategoryChanged(string value) => Refresh();
    partial void OnFavoritesOnlyChanged(bool value) => Refresh();
    partial void OnShowUninstalledChanged(bool value) => Refresh();

    private bool _busy;
    private void Refresh()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var all = S.Library.Games.Where(g => !g.Hidden).ToList();
            Scanning = S.Library.Scanning;
            string[] platforms = [AllPlatforms, .. all.Select(g => g.Platform).Distinct().Order().Select(PlatformInfo.Name)];
            var status = S.Backlog.All();
            string? State(Game g) => status.TryGetValue(g.Id, out var e) ? Backlog.Name(e.Status) : null;
            string[] categories = [AllCategories, .. status.Values.Select(e => e.Status).Distinct().Order().Select(Backlog.Name), .. all.SelectMany(g => g.Categories).Order()];
            categories = [.. categories.Distinct(StringComparer.OrdinalIgnoreCase)];
            if (!platforms.SequenceEqual(PlatformOptions)) { var keep = PlatformFilter; PlatformOptions = platforms; PlatformFilter = platforms.Contains(keep) ? keep : AllPlatforms; }
            if (!categories.SequenceEqual(CategoryOptions)) { var keep = Category; CategoryOptions = categories; Category = categories.Contains(keep) ? keep : AllCategories; }

            var q = Filter(all, Search).Where(g => (ShowUninstalled || g.Installed) && (!FavoritesOnly || g.Favorite)
                && (PlatformFilter == AllPlatforms || PlatformInfo.Name(g.Platform) == PlatformFilter)
                && (Category == AllCategories || State(g) == Category || g.Categories.Contains(Category, StringComparer.OrdinalIgnoreCase)));
            q = Sort switch
            {
                "Name" => q.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase),
                "Most played" => q.OrderByDescending(g => g.Playtime).ThenBy(g => g.Title),
                "Recently added" => q.OrderByDescending(g => g.AddedUtc).ThenBy(g => g.Title),
                _ => q.OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ThenBy(g => g.Title),
            };
            var items = _cache.For(q);
            if (!items.SequenceEqual(Items)) Items = items;
            IsEmpty = all.Count == 0 && !Scanning;
            NoMatches = all.Count > 0 && items.Count == 0;
            Summary = Scanning ? "Looking for games…" : items.Count == all.Count(g => g.Installed) ? Format.Count(items.Count, "game") : $"{items.Count} of {Format.Count(all.Count, "game")}";
        }
        finally { _busy = false; }
    }

    /// <summary>Matches every typed word against the title, platform and categories.</summary>
    public static IEnumerable<Game> Filter(IEnumerable<Game> games, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? games : games.Where(g => words.All(w => g.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || PlatformInfo.Name(g.Platform).Contains(w, StringComparison.CurrentCultureIgnoreCase)
            || (g.Subtitle?.Contains(w, StringComparison.CurrentCultureIgnoreCase) ?? false) || g.Categories.Any(c => c.Contains(w, StringComparison.CurrentCultureIgnoreCase))));
    }

    [RelayCommand] private Task Add() => Shell.Actions.AddAsync();
    [RelayCommand] private Task Pick() => PickDialog.ShowAsync(Shell, [.. Items.Select(i => i.Game).Where(g => g.Installed)]);
    [RelayCommand] private void ShowPlaytime() => Shell.Open(new PlaytimeViewModel(Shell));
    [RelayCommand] private void ClearFilters() { Search = ""; PlatformFilter = AllPlatforms; Category = AllCategories; FavoritesOnly = false; ShowUninstalled = false; }

    [RelayCommand]
    private async Task Rescan()
    {
        var r = await S.Library.ScanAsync();
        _ = S.Artwork.FillMissingAsync(S.Library.Games, default).ContinueWith(t => { if (t.IsCompletedSuccessfully && t.Result > 0) S.Library.Reload(); }, TaskScheduler.Default);
        var text = r.Added == 0 && r.Removed == 0 ? "Nothing has changed." : string.Join(", ", new[] { r.Added > 0 ? $"{r.Added} added" : null, r.Removed > 0 ? $"{r.Removed} no longer installed" : null }.OfType<string>());
        S.Toasts.Show("Scan finished", r.Warnings.Count > 0 ? $"{text} {string.Join(" ", r.Warnings)}" : text, r.Warnings.Count > 0 ? ToastKind.Error : ToastKind.Success);
    }
}
