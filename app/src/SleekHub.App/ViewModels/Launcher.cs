using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class LauncherItem(InstalledLauncher l, int games, ShellViewModel shell) : ObservableObject
{
    public string Name => l.Name;
    public string? Icon => l.Launch.Kind == LaunchKind.Executable ? l.Launch.Target : null;
    public string Details => games == 0 ? "No games found" : Format.Count(games, "game");
    [RelayCommand] private void Open() => shell.Actions.Start(l.Launch, l.Name);
}

public sealed record InstanceGroup(string Name, IReadOnlyList<GameItem> Items);

public sealed partial class LauncherViewModel : PageViewModel
{
    public override string Title => "Game Launcher";
    public override string Section => "Launcher";
    private readonly GameItems _cache;
    private PrismInstall? _prism;
    public PinsViewModel Pins { get; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<GameItem> Quick { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LauncherItem> Launchers { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<InstanceGroup> Instances { get; private set; } = [];
    [ObservableProperty] public partial bool HasPrism { get; private set; }
    [ObservableProperty] public partial string PrismNote { get; private set; } = "";
    [ObservableProperty] public partial bool NoMatches { get; private set; }

    public LauncherViewModel(ShellViewModel shell) : base(shell) { _cache = new GameItems(shell); Pins = new PinsViewModel(shell); }

    public override void Enter() { S.Library.Changed += Queue; S.Library.RunningChanged += Queue; Pins.Refresh(); Refresh(); _ = FindPrismAsync(); }
    public override void Leave() { S.Library.Changed -= Queue; S.Library.RunningChanged -= Queue; }
    private void Queue() => OnUi(Refresh);
    partial void OnSearchChanged(string value) => Refresh();

    private async Task FindPrismAsync()
    {
        _prism = await Task.Run(() => S.Prism.FindInstalls().FirstOrDefault(i => i.Flavor == PrismFlavor.Prism) ?? S.Prism.FindInstalls().FirstOrDefault());
        HasPrism = _prism is not null;
        PrismNote = _prism is null ? "Prism Launcher was not found. If it is a portable copy, choose its prismlauncher.exe." : $"Instances in {_prism.InstancesDir}";
        Refresh();
    }

    private void Refresh()
    {
        var games = S.Library.Games.Where(g => !g.Hidden && g.Installed).ToList();
        var running = S.Library.Running.Select(r => r.Game.Id).ToHashSet();
        var quick = _cache.For(LibraryViewModel.Filter(games, Search).OrderByDescending(g => running.Contains(g.Id)).ThenByDescending(g => g.Favorite).ThenByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ThenBy(g => g.Title).Take(8));
        if (!quick.SequenceEqual(Quick)) Quick = quick;
        NoMatches = quick.Count == 0;
        Launchers = [.. S.Library.Launchers.Select(l => new LauncherItem(l, games.Count(g => g.Platform == l.Platform), Shell))];
        Instances = [.. games.Where(g => g.Platform == GamePlatform.Prism).GroupBy(g => string.IsNullOrEmpty(g.Group) ? "" : g.Group!).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new InstanceGroup(g.Key.Length == 0 ? "Ungrouped" : g.Key, _cache.For(g.OrderByDescending(x => x.LastPlayedUtc ?? DateTime.MinValue).ThenBy(x => x.Title))))];
        if (Instances.Count == 1 && Instances[0].Name == "Ungrouped") Instances = [Instances[0] with { Name = "" }];
    }

    /// <summary>Enter in the search box plays the first match.</summary>
    [RelayCommand] private Task PlayFirst() => Quick.Count > 0 ? Shell.Actions.PlayAsync(Quick[0].Game) : Task.CompletedTask;
    [RelayCommand] private void ShowFreeGames() => Shell.Open(new FreeGamesViewModel(Shell));
    [RelayCommand] private void OpenPrism() { if (_prism is { } p) Shell.Actions.Start(PrismService.Open(p), p.Name); }
    [RelayCommand] private Task NewPack() => _prism is { } p ? NewPackDialog.ShowAsync(Shell, p) : Task.CompletedTask;
    [RelayCommand] private void ModUpdates() => Shell.Open(new ModUpdatesViewModel(Shell));
    [RelayCommand] private void BrowseModpacks() => Shell.Open(new ModpacksViewModel(Shell));

    [RelayCommand]
    private void ImportPack()
    {
        if (_prism is not { } p) return;
        var d = new OpenFileDialog { Title = "Import a modpack or instance", Filter = "Modpacks and instances|*.mrpack;*.zip" };
        if (d.ShowDialog() == true) Shell.Actions.Start(PrismService.Import(p, d.FileName), p.Name);
    }

    [RelayCommand] private void InstancesFolder() { if (_prism is { } p) Shell.Actions.Try(() => Platform.Shell.OpenFolder(p.InstancesDir), "The folder did not open"); }

    [RelayCommand]
    private async Task LocatePrism()
    {
        var d = new OpenFileDialog { Title = "Choose Prism Launcher", Filter = "Prism Launcher|prismlauncher.exe;*.exe" };
        if (d.ShowDialog() != true) return;
        S.Settings.Update(s => s.PrismPath = d.FileName);
        await FindPrismAsync();
        if (_prism is null) S.Toasts.Show("That does not look like Prism Launcher", "Choose the prismlauncher.exe file in its folder.", ToastKind.Error);
        else { await S.Library.ScanAsync(GamePlatform.Prism); S.Library.RestartWatching(); }
    }
    [RelayCommand] private void GetPrism() => Shell.Actions.Try(() => GameLauncher.OpenUri("https://prismlauncher.org/download/windows/"), "The page did not open");
}

public sealed partial class ModpacksViewModel : PageViewModel
{
    public override string Title => "Browse modpacks";
    public override string Section => "Launcher";
    public ModBrowserViewModel Browser { get; }
    public ModpacksViewModel(ShellViewModel shell) : base(shell) => Browser = new ModBrowserViewModel(shell, null, () => [], () => false, () => Task.CompletedTask);
    public override void Enter() => _ = Browser.StartAsync();
}
