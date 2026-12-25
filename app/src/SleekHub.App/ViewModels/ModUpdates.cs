using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;

namespace SleekHub.App.ViewModels;

public sealed partial class InstanceUpdates(Game game, MinecraftTarget target, IReadOnlyList<string> files, ModUpdatesViewModel owner) : ObservableObject
{
    public Game Game => game;
    public MinecraftTarget Target => target;
    public IReadOnlyList<string> Files => files;
    public string Name => game.Title;
    public string? Cover => game.EffectiveCover;
    public string? Icon => game.IconPath;
    [ObservableProperty] public partial string Status { get; set; } = "Waiting";
    [ObservableProperty] public partial string? Problem { get; set; }
    [ObservableProperty] public partial bool Working { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUpdates), nameof(ButtonText), nameof(List))] public partial IReadOnlyList<ModUpdate> Updates { get; set; } = [];
    public bool HasUpdates => Updates.Count > 0;
    public string ButtonText => $"Update {Updates.Count}";
    public string List => string.Join(Environment.NewLine, Updates.Select(u => $"{u.Title}: {u.Current.VersionName} to {u.New.VersionName}"));
    [RelayCommand] private Task Update() => owner.UpdateAsync([this]);
    [RelayCommand] private void Open() => owner.Shell.Open(new GameDetailViewModel(owner.Shell, game) { Tab = "Mods" });
}

/// <summary>Mod updates for every Minecraft installation at once. One installation is asked about at a time, to go easy on the two sites.</summary>
public sealed partial class ModUpdatesViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Mod updates";
    public override string Section => "Launcher";
    private CancellationTokenSource? _cts;
    [ObservableProperty] public partial IReadOnlyList<InstanceUpdates> Items { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUpdateAll), nameof(Idle))] public partial bool Busy { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUpdateAll))] public partial int Total { get; private set; }
    [ObservableProperty] public partial bool Nothing { get; private set; }
    public bool Idle => !Busy;
    public bool CanUpdateAll => !Busy && Total > 0;

    public override void Enter() { if (Items.Count == 0 && !Busy) _ = CheckAsync(); }
    public override void Leave() { if (!_updating) _cts?.Cancel(); }
    private bool _updating;

    [RelayCommand]
    private async Task Check() => await CheckAsync();

    private async Task CheckAsync()
    {
        if (Busy) return;
        var ct = (_cts = new CancellationTokenSource()).Token;
        (Busy, Total, Nothing, Summary) = (true, 0, false, "Reading your installations…");
        try
        {
            var games = S.Library.Games.Where(g => g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism or GamePlatform.Minecraft }).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ToList();
            Items = await Task.Run(() => games.Select(g => (Game: g, Target: S.Minecraft.Resolve(g))).Where(x => x.Target is { LoaderId: not null, MinecraftVersion: not null }).DistinctBy(x => x.Target!.GameDir, StringComparer.OrdinalIgnoreCase)
                .Select(x => new InstanceUpdates(x.Game, x.Target!, ModFiles(x.Target!), this)).Where(x => x.Files.Count > 0).ToList(), ct);
            Nothing = Items.Count == 0;
            for (var i = 0; i < Items.Count; i++)
            {
                Summary = $"Checking {i + 1} of {Items.Count}…";
                await CheckOneAsync(Items[i], ct);
            }
            Sum();
        }
        catch (OperationCanceledException) { Summary = "Stopped."; if (Items.All(i => i.Status == "Waiting")) Items = []; }
        finally { Busy = false; }
    }

    private static IReadOnlyList<string> ModFiles(MinecraftTarget t) =>
        [.. SafeIo.Files(t.Folder(ContentKind.Mod)).Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))];

    private async Task CheckOneAsync(InstanceUpdates x, CancellationToken ct)
    {
        (x.Working, x.Status, x.Problem, x.Updates) = (true, "Checking…", null, []);
        try
        {
            var inv = await S.Mods.IdentifyAsync(ModFiles(x.Target), ct);
            var (ups, problems) = await S.Mods.FindUpdatesAsync(inv.Known, x.Target, S.Settings.Current.AllowBetaMods, ct);
            x.Updates = ups;
            var unknown = await Task.Run(() => inv.Unknown.Count(f => !SleekHost.Is(f)), ct);
            var all = inv.Problems.Concat(problems).Distinct().ToList();
            x.Problem = all.Count > 0 ? string.Join(" ", all) : null;
            x.Status = string.Join("  ·  ", new[]
            {
                $"{x.Target.Loader} {x.Target.MinecraftVersion}", ups.Count > 0 ? Format.Count(ups.Count, "update") : all.Count > 0 ? "Could not check everything" : inv.Known.Count == 0 ? "No recognised mods" : "Up to date",
                unknown > 0 ? $"{Format.Count(unknown, "file")} not recognised" : null,
            }.OfType<string>());
        }
        catch (ModException e) { (x.Status, x.Problem) = ("Not checked", e.Message); }
        finally { x.Working = false; }
        Total = Items.Sum(i => i.Updates.Count);
    }

    private void Sum()
    {
        Total = Items.Sum(i => i.Updates.Count);
        Summary = Nothing ? "" : Total == 0 ? Items.Any(i => i.Problem is not null) ? "No updates found, but not everything could be checked." : "Everything SleekHub recognises is up to date." : $"{Format.Count(Total, "update")} in {Format.Count(Items.Count(i => i.HasUpdates), "installation")}.";
    }

    [RelayCommand] private Task UpdateAll() => UpdateAsync([.. Items.Where(i => i.HasUpdates)]);

    public async Task UpdateAsync(IReadOnlyList<InstanceUpdates> list)
    {
        if (Busy || list.Count == 0) return;
        bool Running(InstanceUpdates x) => S.Library.Running.Any(r => r.Game.Id == x.Game.Id);
        var free = list.Where(x => !Running(x)).ToList();
        if (free.Count < list.Count) S.Toasts.Show($"{string.Join(", ", list.Except(free).Select(x => x.Name))} left out", "Close the game first. Its mods cannot be changed while it uses them.", ToastKind.Error);
        if (free.Count == 0) return;
        var n = free.Sum(x => x.Updates.Count);
        if (!await S.Dialogs.ConfirmAsync(n == 1 ? "Update 1 mod?" : $"Update {n} mods?", "The current files are kept, so each installation can go back from its Mods tab.", "Update",
            items: [.. free.SelectMany(x => x.Updates.Select(u => $"{x.Name}: {u.Title} {u.Current.VersionName} to {u.New.VersionName}{(u.New.Channel == ReleaseChannel.Release ? "" : $" ({u.New.Channel})")}"))])) return;
        var ct = (_cts = new CancellationTokenSource()).Token;
        (Busy, _updating) = (true, true);
        var (done, bad) = (0, new List<string>());
        try
        {
            foreach (var x in free)
            {
                if (Running(x)) { bad.Add($"{x.Name} was started meanwhile."); continue; }
                x.Working = true;
                try
                {
                    var r = await S.Mods.UpdateAsync(x.Updates, x.Target, new Progress<string>(p => { if (Busy) x.Status = p; }), ct);
                    done += r.Updated;
                    bad.AddRange(r.Failures.Select(f => $"{x.Name}: {f}"));
                }
                catch (ModException e) { bad.Add($"{x.Name}: {e.Message}"); }
                await CheckOneAsync(x, ct);
            }
            S.Toasts.Show(bad.Count == 0 ? $"{Format.Count(done, "mod")} updated" : $"{done} updated, {bad.Count} failed", bad.Count > 0 ? string.Join(" ", bad) : null, bad.Count > 0 ? ToastKind.Error : ToastKind.Success);
        }
        finally { (Busy, _updating) = (false, false); foreach (var x in free) x.Working = false; Sum(); }
    }
}
