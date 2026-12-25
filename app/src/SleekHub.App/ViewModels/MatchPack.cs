using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed record MatchInstall(Game Game, MinecraftTarget Target) { public string Label => $"{Game.Title}  ({Target.Loader} {Target.MinecraftVersion})"; }

public sealed partial class MatchItem(MatchRow row, string text, MatchPackViewModel owner) : ObservableObject
{
    public MatchRow Row => row;
    public string Name => row.Mod.Name;
    public string Text => text;
    public string? Icon => row.File?.Icon;
    public bool CanPick => row.Fixable && owner.CanMatch;
    [ObservableProperty] public partial bool Selected { get; set; } = row.Fixable;
    partial void OnSelectedChanged(bool value) => owner.Count();
}
public sealed record MatchGroup(string Title, string Text, IReadOnlyList<MatchItem> Items);
public sealed partial class LostMod(string name, string why, string url, ShellViewModel shell)
{
    public string Name => name;
    public string Why => why;
    [RelayCommand] private void Open() => shell.Actions.Try(() => GameLauncher.OpenUri(url), "The page did not open");
}

/// <summary>Shows how the mods of two installations differ and makes the user's one like the other. Nothing is sent anywhere: lists travel as a small file.</summary>
public sealed partial class MatchPackViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Match a friend";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<MatchInstall> Installs { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanWork), nameof(Others))] public partial MatchInstall? Mine { get; set; }
    [ObservableProperty] public partial MatchInstall? Other { get; set; }
    public IReadOnlyList<MatchInstall> Others => [.. Installs.Where(i => i != Mine)];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanWork), nameof(CanGo), nameof(Working))] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial bool Nothing { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<MatchGroup> Groups { get; private set; } = [];
    [ObservableProperty] public partial string? Verdict { get; private set; }
    [ObservableProperty] public partial string? Detail { get; private set; }
    [ObservableProperty] public partial string? WhyNot { get; private set; }
    [ObservableProperty] public partial bool Equal { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<LostMod> Lost { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGo), nameof(GoText))] public partial int Picked { get; private set; }
    public bool Working => Busy is not null;
    public bool CanWork => Busy is null && Mine is not null;
    public bool CanMatch => _theirs is not null && WhyNot is null;
    public bool CanGo => Busy is null && CanMatch && Picked > 0;
    public string GoText => Picked == 1 ? "Match 1 mod" : $"Match {Picked} mods";
    private PackSide? _mine;
    private PackList? _theirs;
    private CancellationTokenSource _cts = new();
    private bool _changing;

    public override void Enter() { if (_cts.IsCancellationRequested) _cts = new(); if (Installs.Count == 0) _ = LoadAsync(); }
    public override void Leave() { if (!_changing) _cts.Cancel(); }

    private async Task LoadAsync()
    {
        var games = S.Library.Games.Where(g => g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism or GamePlatform.Minecraft }).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ToList();
        Installs = await Task.Run(() => games.Select(g => (Game: g, Target: S.Minecraft.Resolve(g))).Where(x => x.Target is { LoaderId: not null, MinecraftVersion: not null }).DistinctBy(x => x.Target!.GameDir, StringComparer.OrdinalIgnoreCase).Select(x => new MatchInstall(x.Game, x.Target!)).ToList());
        Nothing = Installs.Count == 0;
        Mine = Installs.FirstOrDefault();
    }
    partial void OnMineChanged(MatchInstall? value) { Clear(); if (Other == value) Other = null; }
    private void Clear() { (_mine, _theirs, Groups, Verdict, Detail, WhyNot, Problem, Lost, Picked, Equal) = (null, null, [], null, null, null, null, [], 0, false); }

    [RelayCommand]
    private async Task Save()
    {
        if (!CanWork) return;
        await WorkAsync("Looking up your mods…", "The list was not saved", async ct =>
        {
            var side = await PackMatch.ReadAsync(S.Mods, Mine!.Target, ct);
            if (side.List.Mods.Count == 0) throw new ModException($"{Mine.Game.Title} has no mods that are turned on.");
            Busy = null;
            var d = new SaveFileDialog { Title = "Save your mod list", Filter = "SleekHub mod list|*" + PackMatch.Extension, FileName = string.Concat(side.List.Name.Split(Path.GetInvalidFileNameChars())) + PackMatch.Extension };
            if (d.ShowDialog() != true) return;
            await File.WriteAllTextAsync(d.FileName, PackMatch.Write(side.List), ct);
            var lost = side.List.Mods.Count(m => m.Source is null);
            S.Toasts.Show("List saved", $"{Format.Count(side.List.Mods.Count, "mod")}. Send the file to your friend, who opens it here in SleekHub.{(lost > 0 ? $" {Format.Count(lost, "mod")} could not be looked up, so your friend has to get {(lost == 1 ? "it" : "them")} by hand." : "")}", ToastKind.Success,
                "Show file", () => Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(d.FileName), "The folder did not open"));
        });
    }

    [RelayCommand]
    private async Task OpenList()
    {
        if (!CanWork) return;
        var d = new OpenFileDialog { Title = "Open a friend's mod list", Filter = "SleekHub mod list|*" + PackMatch.Extension };
        if (d.ShowDialog() != true) return;
        await CompareAsync(_ => Task.Run(() => PackMatch.Open(d.FileName)));
    }
    [RelayCommand]
    private async Task CompareOwn()
    {
        if (!CanWork) return;
        if (Other is not { } o) { Problem = "Choose the other installation first."; return; }
        await CompareAsync(async ct => (await PackMatch.ReadAsync(S.Mods, o.Target, ct)).List);
    }

    private async Task CompareAsync(Func<CancellationToken, Task<PackList>> other)
    {
        Clear();
        await WorkAsync("Comparing…", "The two were not compared", async ct =>
        {
            var theirs = await other(ct);
            var mine = await PackMatch.ReadAsync(S.Mods, Mine!.Target, ct);
            (_mine, _theirs) = (mine, theirs);
            Show();
        });
    }

    private void Show()
    {
        if (_mine is not { } mine || _theirs is not { } theirs) return;
        var rows = PackMatch.Compare(mine, theirs);
        WhyNot = PackMatch.WhyNot(mine.Target, theirs);
        static string V(ListedMod? m) => m?.Version ?? "unknown version";
        List<MatchItem> Of(params MatchKind[] k) => [.. rows.Where(r => k.Contains(r.Kind)).Select(r => new MatchItem(r, r.Kind switch
        {
            MatchKind.Different => r.Mod.Version == r.Theirs?.Version ? $"Both say {V(r.Mod)}, but the files differ" : $"You have {V(r.Mod)}, they have {V(r.Theirs)}",
            MatchKind.OffHere => r.Mod.Sha512 == r.Theirs?.Sha512 ? "You have it, but it is turned off" : $"Turned off here with {V(r.Mod)}, they have {V(r.Theirs)}",
            _ => r.Mod.Version ?? "",
        }, this))];
        var same = rows.Count(r => r.Kind == MatchKind.Same);
        var groups = new List<MatchGroup>
        {
            new("Only they have", "Usually needed to join their world.", Of(MatchKind.OnlyThem)),
            new("Different version", "Often fine, but the first thing to fix when joining fails.", Of(MatchKind.Different, MatchKind.OffHere)),
            new("Only you have", "Mods for looks and menus do no harm. Ones that add blocks or items usually keep you out. SleekHub leaves these alone.", Of(MatchKind.OnlyYou)),
            new("The same", "", Of(MatchKind.Same)),
        };
        Groups = [.. groups.Where(g => g.Items.Count > 0)];
        var off = rows.Count(r => r.Fixable);
        Equal = off == 0 && rows.All(r => r.Kind == MatchKind.Same) && WhyNot is null;
        Verdict = Equal ? "You have the same mods" : $"{same} of {Format.Count(theirs.Mods.Count, "mod")} are the same";
        Detail = $"Compared with {theirs.Name}, {PackMatch.LoaderName(theirs.Loader)} {theirs.Minecraft}." + (mine.Problems.Count > 0 ? " " + string.Join(" ", mine.Problems) : "");
        OnPropertyChanged(nameof(CanMatch));
        Count();
    }
    public void Count() => Picked = CanMatch ? Groups.SelectMany(g => g.Items).Count(i => i.Row.Fixable && i.Selected) : 0;

    [RelayCommand]
    private async Task Go()
    {
        if (!CanGo || Running()) return;
        var rows = Groups.SelectMany(g => g.Items).Where(i => i.Row.Fixable && i.Selected).Select(i => i.Row).ToList();
        Lost = [];
        await WorkAsync("Looking up the versions…", "The mods were not matched", async ct =>
        {
            var progress = new Progress<string>(p => { if (Busy is not null) Busy = p; });
            var plan = await PackMatch.PlanAsync(S.Mods, _mine!, _theirs!, rows, progress, ct);
            Busy = null;
            Lost = [.. plan.Lost.Select(l => new LostMod(l.Name, l.Why, l.Url, Shell))];
            if (plan.Steps.Count == 0) { S.Toasts.Show("None of these can be fetched", "The list on the page says why, with a link for each.", ToastKind.Error); return; }
            string Line(MatchStep s) => s.File is null ? $"Turn on {s.Row.Mod.Name}" : s.Row.File is null ? $"Add {s.Project!.Title} {s.File.VersionName}" : $"Change {s.Project!.Title} from {s.Row.Mod.Version ?? "your version"} to {s.File.VersionName}";
            if (!await S.Dialogs.ConfirmAsync($"Change {Mine!.Game.Title}?", plan.Bytes > 0 ? $"This downloads {Format.Bytes(plan.Bytes)} from Modrinth and CurseForge." : "Nothing has to be downloaded.", "Match", items: [.. plan.Steps.Select(Line), .. plan.Extra.Select(e => $"Add {e.Project.Title}, which one of these needs")],
                note: (plan.Lost.Count > 0 ? $"{Format.Count(plan.Lost.Count, "mod")} could not be found and {(plan.Lost.Count == 1 ? "is" : "are")} listed on the page. " : "") + "Replaced versions are kept, and the Mods tab of this installation can go back to them.")) return;
            if (Running()) return;
            Busy = "Starting…";
            _changing = true;
            var (done, bad) = await PackMatch.ApplyAsync(S.Mods, _mine!, plan, progress, ct);
            S.Toasts.Show(bad.Count == 0 ? $"{Format.Count(done, "mod")} matched" : $"{done} matched, {bad.Count} failed", bad.Count > 0 ? string.Join(" ", bad) : null, bad.Count > 0 ? ToastKind.Error : ToastKind.Success);
            Busy = "Comparing again…";
            _mine = await PackMatch.ReadAsync(S.Mods, Mine.Target, ct);
            Show();
        });
        _changing = false;
    }

    private bool Running()
    {
        if (!S.Library.Running.Any(r => r.Game.Id == Mine!.Game.Id)) return false;
        S.Toasts.Show($"Close {Mine!.Game.Title} first", "Mod files cannot be changed while the game is using them.", ToastKind.Error);
        return true;
    }
    private async Task WorkAsync(string busy, string failed, Func<CancellationToken, Task> work)
    {
        (Busy, Problem) = (busy, null);
        try { await work(_cts.Token); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is ModException or InvalidDataException || SafeIo.IsExpected(e)) { Problem = $"{failed}. {e.Message}"; S.Log.Error(failed, e); }
        finally { Busy = null; }
    }
}
