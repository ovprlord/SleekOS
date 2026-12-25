using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed record PlanChoice(string Name, Guid? Id);

public sealed partial class GameDetailViewModel : PageViewModel
{
    public override string Title => Item.Title;
    public override string Section { get; }
    public GameItem Item { get; }
    public Game Game => Item.Game;
    [ObservableProperty] public partial string Tab { get; set; } = "Overview";
    [ObservableProperty] public partial MinecraftViewModel? Minecraft { get; private set; }
    [ObservableProperty] public partial bool IsMinecraft { get; private set; }
    [ObservableProperty] public partial bool IsPrism { get; private set; }

    // For games that are not Minecraft, which has its own tabs
    [ObservableProperty] public partial bool IsOther { get; private set; }
    public bool HasNews => Game.Platform == GamePlatform.Steam;
    public SavesViewModel Saves { get; }
    public NewsViewModel News { get; }
    [ObservableProperty] public partial IReadOnlyList<ShotItem> Captures { get; private set; } = [];
    [ObservableProperty] public partial bool NoCaptures { get; private set; }
    private async Task OpenTabAsync(string tab)
    {
        if (tab == "Saves") await Saves.LoadAsync();
        if (tab == "News") await News.LoadAsync();
        if (tab != "Captures") return;
        var files = await Task.Run(() => Core.Games.Captures.Find(Game, S.Paths, S.Steam.FindSteam()));
        Captures = [.. files.Select(f => new ShotItem(f, Shell, () => Captures = [.. Captures.Where(x => x.File != f)]))];
        NoCaptures = Captures.Count == 0;
    }

    // Profile
    [ObservableProperty] public partial IReadOnlyList<PlanChoice> Plans { get; private set; } = [new("Leave as it is", null)];
    [ObservableProperty] public partial PlanChoice? Plan { get; set; }
    [ObservableProperty] public partial bool MinimizeOnLaunch { get; set; }
    [ObservableProperty] public partial bool CheckBackgroundApps { get; set; }
    private bool _loading = true;
    private readonly bool _filled;
    private Guid? _scheme;

    public GameDetailViewModel(ShellViewModel shell, Game g) : base(shell)
    {
        Section = shell.Page?.Section ?? "Library";
        Item = new GameItem(shell, g);
        (Saves, News) = (new SavesViewModel(shell, g), new NewsViewModel(shell, g));
        var p = S.Games.Profile(g.Id);
        (MinimizeOnLaunch, CheckBackgroundApps, _scheme) = (p.MinimizeOnLaunch, p.CheckBackgroundApps, p.PowerScheme);
        _filled = true;
        _ = LoadAsync(p.PowerScheme);
    }

    private async Task LoadAsync(Guid? scheme)
    {
        try { Plans = [new("Leave as it is", null), .. (await Task.Run(Power.Plans)).Select(x => new PlanChoice(x.Name, x.Id))]; }
        catch (System.ComponentModel.Win32Exception e) { S.Log.Error("Reading power plans", e); }
        Plan = Plans.FirstOrDefault(x => x.Id == scheme) ?? Plans[0];
        _loading = false;
        var (t, prism) = await Task.Run(() => (S.Minecraft.Resolve(Game), S.Minecraft.FindPrism(Game)));
        if (t is null) { IsOther = Game.Platform is not (GamePlatform.Prism or GamePlatform.Minecraft); return; }
        IsMinecraft = true;
        IsPrism = prism is not null;
        Minecraft = new MinecraftViewModel(Shell, Game, t, prism);
        Minecraft.TabRequested += x => Tab = x;
        if (Tab != "Overview") _ = Minecraft.OpenTabAsync(Tab);
    }

    public override void Enter() { S.Library.Changed += Queue; S.Library.RunningChanged += Queue; Queue(); Minecraft?.Resume(); }
    public override void Leave() { S.Library.Changed -= Queue; S.Library.RunningChanged -= Queue; Minecraft?.Cancel(); }
    private void Queue() => OnUi(() =>
    {
        Minecraft?.RefreshHunt();
        if (S.Library.Games.FirstOrDefault(g => g.Id == Game.Id) is { } g) Item.Update(g);
        OnPropertyChanged(string.Empty);
    });

    partial void OnTabChanged(string value) { if (Minecraft is { } m) _ = m.OpenTabAsync(value); else _ = OpenTabAsync(value); }

    partial void OnPlanChanged(PlanChoice? value) { if (_loading || value is null) return; _scheme = value.Id; SaveProfile(); }
    partial void OnMinimizeOnLaunchChanged(bool value) => SaveProfile();
    partial void OnCheckBackgroundAppsChanged(bool value) => SaveProfile();
    private void SaveProfile()
    {
        if (!_filled) return; // still showing what was saved
        S.Games.SaveProfile(new GameProfile { GameId = Game.Id, PowerScheme = _scheme, MinimizeOnLaunch = MinimizeOnLaunch, CheckBackgroundApps = CheckBackgroundApps });
    }

    public IReadOnlyList<KeyValuePair<string, string>> Facts
    {
        get
        {
            var g = Game;
            var l = new List<KeyValuePair<string, string>> { new("Platform", PlatformInfo.Name(g.Platform)) };
            if (g.Subtitle is { Length: > 0 }) l.Add(new("Version", g.Subtitle));
            l.Add(new("Time played", g.Playtime > TimeSpan.Zero ? Format.Playtime(g.Playtime) + (g.LauncherPlaytime == g.Playtime && g.LauncherPlaytime is not null ? $" (from {PlatformInfo.Name(g.Platform)})" : "") : "Nothing recorded yet"));
            l.Add(new("Last played", g.LastPlayedUtc is { } d ? $"{d.ToLocalTime():d MMMM yyyy, HH:mm}" : "Never, as far as SleekHub knows"));
            l.Add(new("Added", $"{g.AddedUtc.ToLocalTime():d MMMM yyyy}"));
            if (g.SizeBytes is > 0) l.Add(new("Size", Format.Bytes(g.SizeBytes.Value)));
            if (g.Categories.Count > 0) l.Add(new("Categories", string.Join(", ", g.Categories)));
            if (g.Group is { Length: > 0 }) l.Add(new("Group", g.Group));
            if (g.InstallDir is not null) l.Add(new("Folder", g.InstallDir));
            l.Add(new("Starts with", g.Launch.Kind == LaunchKind.Executable ? CommandLine.Join([g.Launch.Target, .. g.Launch.Args]) : g.Launch.Target));
            return l;
        }
    }
    public string? Notes => Game.Notes;
    public static IReadOnlyList<string> Statuses { get; } = [.. Enum.GetValues<PlayStatus>().Select(Backlog.Name)];
    public string Status
    {
        get => Backlog.Name(S.Backlog.Get(Game.Id));
        set { if (value is null || value == Status) return; S.Backlog.Set(Game.Id, Enum.GetValues<PlayStatus>().First(x => Backlog.Name(x) == value), DateTime.UtcNow); OnPropertyChanged(); }
    }
    public bool CanMove => MoveGameDialog.Fits(Game);
    [RelayCommand] private Task Move() => S.Dialogs.ShowAsync(new MoveGameDialog(Shell, Game));
    public string Tagline => string.Join("  ·  ", new[] { Item.Platform, Game.Subtitle, Item.PlaytimeText }.Where(s => !string.IsNullOrEmpty(s)));

    [RelayCommand] private void ShowInPrism() { if (S.Minecraft.FindPrism(Game) is var (i, x)) Shell.Actions.Start(PrismService.Show(i, x.Id), "Prism Launcher"); }
}
