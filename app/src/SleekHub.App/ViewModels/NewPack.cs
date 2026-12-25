using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;

namespace SleekHub.App.ViewModels;

/// <summary>Makes an empty Prism instance for a modpack of your own. It starts from the version you played last.</summary>
public sealed partial class NewPackDialog(AppServices s, PrismInstall prism) : DialogBase
{
    private static readonly LoaderChoice Plain = new("No mods, plain Minecraft", null, null);
    private readonly PrismCreate _make = new(s.Http);
    private MinecraftTarget? _last;
    public override string Title => "New modpack";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCreate))] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> Versions { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCreate))] public partial string? Version { get; set; }
    [ObservableProperty] public partial IReadOnlyList<LoaderChoice> Loaders { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCreate))] public partial LoaderChoice? Loader { get; set; }
    [ObservableProperty] public partial bool Working { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Hint { get; private set; }
    public bool CanCreate => Name.Trim().Length > 0 && Version is not null && Loader is not null;
    public string? CreatedId { get; private set; }
    private int _turn;

    [RelayCommand]
    public async Task LoadAsync()
    {
        (Working, Problem) = (true, null);
        try
        {
            _last = await Task.Run(() => s.Library.Games.Where(g => g is { Hidden: false, Platform: GamePlatform.Prism or GamePlatform.Minecraft }).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue)
                .Select(s.Minecraft.Resolve).FirstOrDefault(t => t?.MinecraftVersion is not null));
            Versions = await _make.VersionsAsync(default);
            Version = Versions.FirstOrDefault(v => v == _last?.MinecraftVersion) ?? Versions.FirstOrDefault();
            if (Loaders.Count == 0) await LoadLoadersAsync(Version); // after a failed try
            if (_last is not null && Version == _last.MinecraftVersion) Hint = $"Set to {string.Join(" ", new[] { _last.Loader, _last.MinecraftVersion }.OfType<string>())}, the same as {_last.Name}.";
        }
        catch (ModException e) { Problem = e.Message; }
        finally { Working = false; }
    }

    partial void OnVersionChanged(string? value) => _ = LoadLoadersAsync(value);
    private async Task LoadLoadersAsync(string? version)
    {
        var turn = ++_turn;
        var keep = Loader?.Name ?? _last?.Loader ?? "Fabric";
        (Loader, Loaders) = (null, []);
        if (version is null) return;
        try
        {
            var l = await _make.LoadersAsync(version, default);
            if (turn != _turn) return;
            Loaders = [.. l, Plain];
            Loader = Loaders.FirstOrDefault(x => x.Name == keep) ?? Loaders[0];
        }
        catch (ModException e) { if (turn == _turn) Problem = e.Message; }
    }

    [RelayCommand]
    private void Create()
    {
        if (!CanCreate) return;
        try { CreatedId = PrismCreate.Create(prism, Name, Version!, Loader); Finish(true); }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Problem = e.Message; }
    }

    public static async Task ShowAsync(ShellViewModel shell, PrismInstall prism)
    {
        var d = new NewPackDialog(shell.S, prism);
        _ = d.LoadAsync();
        if (!await shell.Dialogs.ShowAsync(d) || d.CreatedId is not { } id) return;
        await shell.S.Library.ScanAsync(GamePlatform.Prism);
        var game = shell.S.Library.Games.FirstOrDefault(g => g.Platform == GamePlatform.Prism && g.PlatformId == PrismScanner.PlatformId(prism, id));
        shell.S.Toasts.Show($"{d.Name.Trim()} is ready", d.Loader?.Uid is null ? "Prism Launcher downloads the game when you first play it." : "Add mods here. Whatever they need is added with them.", ToastKind.Success);
        if (game is not null) shell.Open(new GameDetailViewModel(shell, game) { Tab = d.Loader?.Uid is null ? "Overview" : "GetMods" });
    }
}

public sealed partial class CopyPartItem(CopyPart part, string name, string detail, IReadOnlyList<CopyItem> items, bool on) : ObservableObject
{
    public CopyPart Part => part;
    public string Name => name;
    public string Detail => detail;
    public IReadOnlyList<CopyItem> Items => items;
    public bool Any => items.Count > 0;
    [ObservableProperty] public partial bool Selected { get; set; } = on && items.Count > 0;
}

/// <summary>Brings mods, packs, settings and the server list of this installation to another one.</summary>
public sealed partial class InstanceCopyDialog(AppServices s, Game me, MinecraftTarget from, Func<Game, bool> running) : DialogBase
{
    public override string Title => $"Copy from {me.Title}";
    public override double Width => 580;
    public override bool CanDismiss => Busy is null;
    [ObservableProperty] public partial IReadOnlyList<Game> Targets { get; private set; } = [];
    [ObservableProperty] public partial Game? To { get; set; }
    [ObservableProperty] public partial IReadOnlyList<CopyPartItem> Parts { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Ready))] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Done { get; private set; }
    [ObservableProperty] public partial bool Nowhere { get; private set; }
    public bool Ready => Busy is null;
    private MinecraftTarget? _to;

    public async Task LoadAsync()
    {
        Busy = "Looking at your installations…";
        Targets = await Task.Run(() => s.Library.Games.Where(g => g.Id != me.Id && g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism or GamePlatform.Minecraft } && s.Minecraft.Resolve(g) is not null).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ToList());
        Busy = null;
        Nowhere = Targets.Count == 0;
        To = Targets.FirstOrDefault();
    }
    partial void OnToChanged(Game? value) { (Done, Problem) = (null, null); _ = PlanAsync(value); }

    private async Task PlanAsync(Game? g)
    {
        Parts = [];
        if (g is null) return;
        Busy = "Comparing…";
        try
        {
            var (t, plan) = await Task.Run(() => { var t = s.Minecraft.Resolve(g); return (t, t is null ? [] : InstanceCopy.Plan(from, t)); });
            if (To != g) return;
            _to = t;
            if (t is null) { Problem = "That installation could not be read."; return; }
            CopyPartItem P(CopyPart part, string name, string noun, bool on, string? instead = null)
            {
                var l = plan.Where(i => i.Part == part).ToList();
                return new CopyPartItem(part, name, instead ?? (l.Count == 0 ? "Nothing new to copy" : l[0].Replaces ? "Takes the place of the one there, which is kept under another name" : $"{Format.Count(l.Count, noun)} it does not have"), l, on);
            }
            var fit = InstanceCopy.ModsFit(from, t);
            Parts =
            [
                P(CopyPart.Mods, "Mods", "mod", true, fit ? null : $"Only between installations with the same loader and version. {g.Title} is {string.Join(" ", new[] { t.Loader ?? "without a loader,", t.MinecraftVersion }.OfType<string>())}"),
                P(CopyPart.ModSettings, "Mod settings", "file", fit), P(CopyPart.ResourcePacks, "Resource packs", "pack", true), P(CopyPart.Shaders, "Shaders", "pack", true),
                P(CopyPart.Servers, "Server list", "file", false), P(CopyPart.GameSettings, "Game settings and controls", "file", false),
            ];
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Problem = e.Message; }
        finally { Busy = null; }
    }

    [RelayCommand]
    private async Task Copy()
    {
        (Problem, Done) = (null, null);
        if (To is not { } g || _to is not { } t || Busy is not null) return;
        var items = Parts.Where(p => p.Selected).SelectMany(p => p.Items).ToList();
        if (items.Count == 0) { Problem = "Tick something to copy."; return; }
        if (running(g)) { Problem = $"Close {g.Title} first. Its files cannot be changed while it uses them."; return; }
        Busy = "Copying…";
        var progress = new Progress<string>(p => { if (Busy is not null) Busy = p; });
        var bad = await Task.Run(() => InstanceCopy.Run(items, t, progress));
        s.Log.Info($"Copied {items.Count - bad.Count} items from {me.Title} to {g.Title}");
        await PlanAsync(g);
        (Done, Problem) = (items.Count > bad.Count ? $"Copied {items.Count - bad.Count} to {g.Title}." : null, bad.Count > 0 ? "Not copied: " + string.Join(" ", bad.Take(5)) : null);
    }
}
