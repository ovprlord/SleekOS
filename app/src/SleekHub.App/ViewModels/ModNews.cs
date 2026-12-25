using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed record NoteItem(string Version, string When, IReadOnlyList<DocBlock> Text) { public bool Silent => Text.Count == 0; }

public sealed partial class ModNewsItem(ModUpdate u, ModNewsViewModel owner) : ObservableObject
{
    public ModUpdate Update => u;
    public string Title => u.Title;
    public string Versions => $"{u.Current.VersionName}  →  {u.New.VersionName}";
    public string Details => string.Join("  ·  ", new[] { u.New.Channel == ReleaseChannel.Release ? null : u.New.Channel.ToString(), u.New.PublishedUtc is { } d ? Format.Ago(d) : null, u.New.Source.ToString() }.OfType<string>());
    /// <summary>Some authors only allow downloads from the website.</summary>
    public bool CanUpdate => u.New.Url is not null;
    [ObservableProperty] public partial bool Chosen { get; set; } = u.New.Url is not null;
    partial void OnChosenChanged(bool value) => owner.Count();
    [ObservableProperty] public partial IReadOnlyList<NoteItem> Notes { get; private set; } = [];
    [ObservableProperty] public partial string? Status { get; private set; } = "Waiting…";
    [ObservableProperty] public partial string? Warning { get; private set; }
    [ObservableProperty] public partial string? More { get; private set; }
    [ObservableProperty] public partial string? Short { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Toggles))] public partial bool Expanded { get; private set; }
    public string Toggles => Expanded ? "Close" : "Read";
    [ObservableProperty] public partial bool Failed { get; private set; }
    [RelayCommand] private void Toggle() => Expanded = !Expanded;
    [RelayCommand] private Task Retry() => LoadAsync(owner.Token);

    public async Task LoadAsync(CancellationToken ct)
    {
        (Status, Failed) = ("Loading…", false);
        try
        {
            var n = await owner.ReadAsync(u, ct);
            Notes = [.. n.Notes.Select(x => new NoteItem(x.File.VersionName, x.File.PublishedUtc is { } d ? Format.Ago(d) : "", x.Text))];
            Warning = ModNotes.Warning(n.Notes);
            More = n.Left > 0 ? $"{Format.Count(n.Left, "older version")} in between not shown." : null;
            var first = n.Notes.SelectMany(x => x.Text).FirstOrDefault(b => b.Kind is DocKind.Bullet or DocKind.Paragraph)?.Text.ReplaceLineEndings(" ");
            Short = first is { Length: > 160 } ? first[..160].TrimEnd() + "…" : first;
            Status = Notes.All(x => x.Silent) ? "The author wrote nothing about this update." : null;
        }
        catch (OperationCanceledException) { (Status, Failed) = ("Stopped.", true); }
        catch (ModException e) { (Status, Failed) = (e.Message, true); }
    }
}

/// <summary>The updates of one installation with what their authors wrote about them.</summary>
public sealed partial class ModNewsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "What mod updates change";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<KeyPlace> Places { get; private set; } = [];
    [ObservableProperty] public partial KeyPlace? Place { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasItems))] public partial IReadOnlyList<ModNewsItem> Items { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Idle), nameof(CanGo))] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Nothing { get; private set; }
    [ObservableProperty] public partial string? UndoText { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGo), nameof(ButtonText))] public partial int Chosen { get; private set; }
    public bool HasItems => Items.Count > 0;
    public bool Idle => Busy is null;
    public bool CanGo => Idle && Chosen > 0;
    public string ButtonText => Chosen == 0 ? "Update" : $"Update {Chosen}";
    public CancellationToken Token => _cts.Token;
    private CancellationTokenSource _cts = new();
    private bool _writing;
    private UpdateBatch? _batch;

    public override void Enter()
    {
        if (_writing) return;
        if (Places.Count == 0) _ = StartAsync();
        else if (_cts.IsCancellationRequested) _ = CheckAsync();
    }
    public override void Leave() { if (!_writing) _cts.Cancel(); }
    public void Count() => Chosen = Items.Count(i => i.Chosen);

    private async Task StartAsync()
    {
        Busy = "Reading your installations…";
        var games = S.Library.Games.Where(g => g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism or GamePlatform.Minecraft }).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ToList();
        var l = await Task.Run(() => games.Select(g => (g, t: S.Minecraft.Resolve(g))).Where(x => x.t is { LoaderId: not null, MinecraftVersion: not null } && Jars(x.t).Count > 0).DistinctBy(x => x.t!.GameDir, StringComparer.OrdinalIgnoreCase).Select(x => new KeyPlace(x.g, x.t!)).ToList());
        Busy = null;
        Places = l;
        if (l.Count == 0) Nothing = "No Minecraft installation here has a mod loader with mods in it.";
        else Place = l[0];
    }
    private static IReadOnlyList<string> Jars(MinecraftTarget t) => [.. SafeIo.Files(t.Folder(ContentKind.Mod)).Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))];

    partial void OnPlaceChanged(KeyPlace? value) => _ = CheckAsync();
    [RelayCommand] private Task Check() => CheckAsync();

    private async Task CheckAsync()
    {
        if (_writing || Place is not { } p) return;
        _cts.Cancel();
        var ct = (_cts = new()).Token;
        (Items, Problem, Nothing, Busy, Chosen) = ([], null, null, "Looking for updates…", 0);
        try
        {
            _batch = await Task.Run(() => S.Mods.LastBatch(p.Target.GameDir), ct);
            UndoText = _batch is { } b ? $"Undo the update from {Format.Ago(b.AtUtc)}" : null;
            var inv = await S.Mods.IdentifyAsync(await Task.Run(() => Jars(p.Target), ct), ct);
            var (ups, problems) = await S.Mods.FindUpdatesAsync(inv.Known, p.Target, S.Settings.Current.AllowBetaMods, ct);
            ct.ThrowIfCancellationRequested();
            Problem = inv.Problems.Concat(problems).Distinct().ToList() is { Count: > 0 } bad ? string.Join(" ", bad) : null;
            Items = [.. ups.Select(u => new ModNewsItem(u, this))];
            Count();
            if (ups.Count == 0) Nothing = Problem is not null ? "Not everything could be checked, so there may be updates that are missing here." : inv.Known.Count == 0 ? "SleekHub does not recognise any of these mods, so it cannot check them." : "Everything SleekHub recognises here is up to date.";
            Busy = null;
            using var gate = new SemaphoreSlim(3);
            await Task.WhenAll(Items.Select(async i => { await gate.WaitAsync(ct); try { await i.LoadAsync(ct); } finally { gate.Release(); } }));
        }
        catch (OperationCanceledException) { if (_cts.Token == ct) Busy = null; }
        catch (ModException e) { (Problem, Busy) = (e.Message, null); }
    }

    public Task<UpdateNotes> ReadAsync(ModUpdate u, CancellationToken ct) => Place is { } p ? Task.Run(() => ModNotes.ReadAsync(S.Mods.Get(u.New.Source), u, p.Target, S.Settings.Current.AllowBetaMods, ct), ct) : throw new OperationCanceledException();

    [RelayCommand] private void ChooseAll() { var on = Items.Any(i => i is { CanUpdate: true, Chosen: false }); foreach (var i in Items) i.Chosen = on && i.CanUpdate; }

    private bool Running(KeyPlace p)
    {
        if (!S.Library.Running.Any(r => r.Game.Id == p.Game.Id)) return false;
        S.Toasts.Show($"Close {p.Game.Title} first", "Its mods cannot be changed while it uses them.", ToastKind.Error);
        return true;
    }

    [RelayCommand]
    private async Task Update()
    {
        if (Place is not { } p || !CanGo || Running(p)) return;
        var list = Items.Where(i => i.Chosen).Select(i => i.Update).ToList();
        if (!await S.Dialogs.ConfirmAsync($"Update {Format.Count(list.Count, "mod")}?", "The current files are kept, so you can go back.", "Update", items: [.. list.Select(u => $"{u.Title}: {u.Current.VersionName} to {u.New.VersionName}")]) || Running(p)) return;
        (_writing, Busy) = (true, "Updating…");
        try
        {
            var r = await S.Mods.UpdateAsync(list, p.Target, new Progress<string>(s => { if (_writing) Busy = s; }), CancellationToken.None);
            S.Toasts.Show(r.Failures.Count == 0 ? $"{Format.Count(r.Updated, "mod")} updated" : $"{r.Updated} updated, {r.Failures.Count} failed", r.Failures.Count > 0 ? string.Join("\n", r.Failures) : null, r.Failures.Count > 0 ? ToastKind.Error : ToastKind.Success);
        }
        catch (ModException e) { S.Toasts.Error("The update stopped", e); }
        finally { (_writing, Busy) = (false, null); }
        if (Shell.Page == this) await CheckAsync(); else _cts.Cancel();
    }

    [RelayCommand]
    private async Task Undo()
    {
        if (Place is not { } p || _batch is not { } b || !Idle || Running(p)) return;
        if (!await S.Dialogs.ConfirmAsync("Go back to the previous versions?", $"This puts back the files replaced {Format.Ago(b.AtUtc)}.", "Go back", items: [.. b.Files.Select(f => Path.GetFileName(f.OriginalPath))]) || Running(p)) return;
        var bad = await Task.Run(() => S.Mods.RollBack(b));
        S.Toasts.Show(bad.Count == 0 ? "Previous versions are back" : "Some files could not be put back", bad.Count == 0 ? null : string.Join("\n", bad), bad.Count == 0 ? ToastKind.Success : ToastKind.Error);
        await CheckAsync();
    }
}
