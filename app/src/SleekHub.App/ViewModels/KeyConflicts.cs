using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;

namespace SleekHub.App.ViewModels;

public sealed record KeyPlace(Game Game, MinecraftTarget Target) { public string Label => Target.MinecraftVersion is { } v ? $"{Game.Title}  ({string.Join(" ", new[] { Target.Loader, v }.OfType<string>())})" : Game.Title; }

public sealed partial class KeyActionItem(KeyAction a, KeyConflictsViewModel owner)
{
    public KeyAction Action => a;
    public string Name => a.Name;
    public string From => a.Vanilla ? "Minecraft" : a.Mod ?? a.Id;
    public string ChangeName => $"Change {a.Name}";
    [RelayCommand] private Task Change() => owner.ChangeAsync(this);
}
public sealed record KeyClashItem(string Key, IReadOnlyList<KeyActionItem> Actions, string? Why);

/// <summary>Waits for one key. Nothing is written until the button is pressed.</summary>
public sealed partial class ChangeKeyDialog(KeyAction a, IReadOnlyList<KeyAction> all, string file) : DialogBase
{
    public override string Title => $"New key for {a.Name}";
    public string Now => $"It uses {GameKeys.Pretty(a.Code, a.With)} now.";
    public string Note => $"This changes one line in {file}. The whole file is copied first, and you can undo it on this page.";
    public IReadOnlyList<string> Free { get; } = [.. GameKeys.FreeKeys(all).Take(14).Select(k => GameKeys.Pretty(k))];
    public string FreeText => Free.Count == 0 ? "Every letter is in use." : "Free: " + string.Join("  ", Free);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Status), nameof(Clash), nameof(Ready))] public partial string? Code { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Status), nameof(Clash), nameof(Ready), nameof(Picking))] public partial bool None { get; set; }
    public bool Picking => !None;
    private List<KeyAction> Others => Code is null || None ? [] : [.. all.Where(x => x.Id != a.Id && x.Code == Code && x.With is null)];
    public bool Clash => Others.Count > 0;
    public string? Status => None ? "The action stays in the game's list without a key." : Code is null ? null : Code == a.Code && a.With is null ? "That is the key it has now." : Others is { Count: > 0 } o ? "Also used by " + string.Join(", ", o.Select(x => x.Name)) + "." : "Nothing else uses this key.";
    public bool Ready => None ? a.Code is not null : Code is not null && (Code != a.Code || a.With is not null);
    public string? Chosen => None ? null : Code;
    [RelayCommand] private void Save() { if (Ready) Finish(true); }
}

/// <summary>Reads the controls Minecraft has saved. Looking changes nothing.</summary>
public sealed partial class KeyConflictsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Key conflicts";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<KeyPlace> Places { get; private set; } = [];
    [ObservableProperty] public partial KeyPlace? Place { get; set; }
    [ObservableProperty] public partial IReadOnlyList<KeyClashItem> Clashes { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<KeyClashItem> Harmless { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HarmlessText))] public partial bool ShowHarmless { get; private set; }
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial string? Nothing { get; private set; }
    [ObservableProperty] public partial bool AllGood { get; private set; }
    [ObservableProperty] public partial string? Summary { get; private set; }
    [ObservableProperty] public partial string? UndoText { get; private set; }
    public string HarmlessText => ShowHarmless ? "Hide them" : "Show them";
    public string HarmlessTitle => $"{Format.Count(Harmless.Count, "shared key")} that {(Harmless.Count == 1 ? "is" : "are")} fine";
    private IReadOnlyList<KeyAction> _all = [];
    private KeyEdit? _last;
    private CancellationTokenSource? _cts;

    public override void Enter() => _ = StartAsync();
    public override void Leave() => _cts?.Cancel();
    [RelayCommand] private void ToggleHarmless() => ShowHarmless = !ShowHarmless;
    [RelayCommand] private Task Refresh() => LoadAsync();

    private async Task StartAsync()
    {
        if (Places.Count > 0) { await LoadAsync(); return; }
        Busy = true;
        var games = S.Library.Games.Where(g => g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism or GamePlatform.Minecraft }).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ToList();
        var l = await Task.Run(() => games.Select(g => (g, t: S.Minecraft.Resolve(g))).Where(x => x.t is not null).DistinctBy(x => x.t!.GameDir, StringComparer.OrdinalIgnoreCase).Select(x => new KeyPlace(x.g, x.t!)).ToList());
        Busy = false;
        Places = l;
        if (l.Count == 0) { Nothing = "No Minecraft installations were found."; return; }
        // The latest one that has saved controls; a pack that never ran has nothing to show.
        Place = l.FirstOrDefault(p => System.IO.File.Exists(GameKeys.OptionsOf(p.Target.GameDir))) ?? l[0];
    }
    partial void OnPlaceChanged(KeyPlace? value) { ShowHarmless = false; _ = LoadAsync(); }

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        if (Place is not { } p) return;
        var ct = (_cts = new()).Token;
        Busy = true;
        try
        {
            var (all, clashes, last) = await Task.Run<(IReadOnlyList<KeyAction>?, IReadOnlyList<KeyClash>, KeyEdit?)>(() =>
            {
                if (GameKeys.Read(p.Target.GameDir) is not { } keys) return (null, [], null);
                var named = GameKeys.Named(keys, PrismService.ReadGameDir(p.Target.GameDir, ct).Mods, ct);
                return (named, GameKeys.Clashes(named), S.KeyEdits.Last(p.Target.GameDir));
            }, ct);
            if (ct.IsCancellationRequested) return;
            _all = all ?? [];
            _last = last;
            KeyClashItem Item(KeyClash c) => new(c.Key, [.. c.Actions.Select(a => new KeyActionItem(a, this))], c.WhyFine);
            Clashes = [.. clashes.Where(c => c.WhyFine is null).Select(Item)];
            Harmless = [.. clashes.Where(c => c.WhyFine is not null).Select(Item)];
            OnPropertyChanged(nameof(HarmlessTitle));
            Nothing = all is null ? "This installation has not saved any controls yet. Minecraft writes them the first time you start it." : null;
            AllGood = all is not null && Clashes.Count == 0;
            Summary = all is null ? null : $"{Format.Count(all.Count, "action")} read, as Minecraft last saved them. Mods that keep their keys in a file of their own are not included.";
            UndoText = last is null ? null : $"Undo: {all?.FirstOrDefault(a => a.Id == last.Action)?.Name ?? GameKeys.Guess(last.Action)} back to {GameKeys.Pretty(GameKeys.Parse(last.OldLine)?.Code, GameKeys.Parse(last.OldLine)?.With)}";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Nothing = e.Message; }
        finally { if (!ct.IsCancellationRequested) Busy = false; }
    }

    private bool Running(KeyPlace p)
    {
        if (!S.Library.Running.Any(r => r.Game.Id == p.Game.Id)) return false;
        S.Toasts.Show($"Close {p.Game.Title} first", "Minecraft writes its own copy of the controls when it closes.", ToastKind.Error);
        return true;
    }

    public async Task ChangeAsync(KeyActionItem i)
    {
        if (Place is not { } p || Running(p)) return;
        var d = new ChangeKeyDialog(i.Action, _all, "options.txt of " + p.Game.Title);
        if (!await S.Dialogs.ShowAsync(d) || Running(p)) return;
        Shell.Actions.Try(() =>
        {
            S.KeyEdits.Change(p.Target.GameDir, i.Action, d.Chosen);
            S.Log.Info($"Key of {i.Action.Id} in {p.Game.Title}: {GameKeys.Pretty(i.Action.Code, i.Action.With)} -> {GameKeys.Pretty(d.Chosen)}");
            S.Toasts.Show($"{i.Name}: {GameKeys.Pretty(d.Chosen)}", null, ToastKind.Success);
        }, "The key was not changed");
        await LoadAsync();
    }

    [RelayCommand]
    private async Task Undo()
    {
        if (Place is not { } p || _last is not { } e || Running(p)) return;
        Shell.Actions.Try(() => S.KeyEdits.Undo(e), "The key was not put back");
        await LoadAsync();
    }
}
