using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Controls;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.CounterStrike;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed record Named<T>(T Value, string Name);
public sealed record Swatch(string Name, Color Color, IRelayCommand Use) { public Brush Brush { get; } = new SolidColorBrush(Color); }

/// <summary>Counter-Strike 2: crosshairs, practice, settings, recordings and launch options. The running game is never touched.</summary>
public sealed partial class CounterStrikeViewModel : PageViewModel
{
    public override string Title => "Counter-Strike";
    public override string Section { get; }
    [ObservableProperty] public partial string Tab { get; set; } = "Crosshairs";
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial bool Installed { get; private set; } = true;
    private string? _game;
    private bool _looked;
    private CancellationTokenSource _cts = new();

    public CounterStrikeViewModel(ShellViewModel shell) : base(shell)
    {
        Section = shell.Page?.Section ?? "Tools";
        Swatches =
        [
            .. new[] { ("Green", 50, 250, 50), ("Cyan", 50, 250, 250), ("White", 255, 255, 255), ("Yellow", 250, 250, 50), ("Orange", 255, 140, 0), ("Red", 250, 50, 50), ("Pink", 255, 80, 200), ("Blue", 80, 120, 255) }
                .Select(x => new Swatch(x.Item1, Color.FromRgb((byte)x.Item2, (byte)x.Item3, (byte)x.Item4), new RelayCommand(() => Look = Look with { Red = (byte)x.Item2, Green = (byte)x.Item3, Blue = (byte)x.Item4 }))),
        ];
        Bots = BotKinds[0];
    }

    public override void Enter() { _cts = new(); LoadSaved(); _ = Find(); }
    public override void Leave() => _cts.Cancel();
    partial void OnTabChanged(string value) { if (value == "Demos") _ = LoadDemos(); }

    private async Task Find()
    {
        var (game, accounts, options, copies) = await Task.Run(() => (S.CounterStrike.Game(), S.CounterStrike.Accounts(), S.CounterStrike.LaunchOptions(), S.CounterStrike.Profiles()));
        (_game, Installed, _looked) = (game, game is not null, true);
        if (Account is null || accounts.All(a => a.Id != Account.Id)) (Accounts, Account) = (accounts, accounts.Count > 0 ? accounts[0] : null);
        ManyAccounts = accounts.Count > 1;
        NowOptions = options.Count == 0 ? null : string.Join(Environment.NewLine, options.Select(o => (options.Count > 1 ? o.Account + ": " : "") + (o.Options.Length > 0 ? o.Options : "nothing set")));
        ShowCopies(copies);
        if (Tab == "Demos") await LoadDemos();
    }

    /// <summary>Settings and files are only written while the game is closed: it keeps its own copy and would write that back.</summary>
    private bool GameOpen(string what)
    {
        if (System.Diagnostics.Process.GetProcessesByName("cs2") is not { Length: > 0 } l) return false;
        foreach (var p in l) p.Dispose();
        S.Toasts.Show("Close Counter-Strike first", what, ToastKind.Error);
        return true;
    }
    private async Task<bool> Work(Action a, string failure)
    {
        if (Busy) return false;
        Busy = true;
        try { await Task.Run(a); return true; }
        catch (Exception e) when (e is LaunchException or System.ComponentModel.Win32Exception || SafeIo.IsExpected(e)) { S.Toasts.Error(failure, e); return false; }
        finally { Busy = false; }
    }
    public void Copy(string text, string title, string? more = null) => Shell.Actions.Try(() =>
    {
        try { System.Windows.Clipboard.SetText(text); } catch (System.Runtime.InteropServices.COMException) { throw new IOException("Another app is using the clipboard. Try again."); }
        S.Toasts.Show(title, more, ToastKind.Success);
    }, "Nothing was copied");

    // ---------- crosshairs ----------

    [ObservableProperty] public partial Crosshair Look { get; set; } = new();
    [ObservableProperty] public partial string Code { get; set; } = "";
    [ObservableProperty] public partial string? CodeProblem { get; private set; }
    [ObservableProperty] public partial string? CodeNote { get; private set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<CrosshairItem> Saved { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUpdate))] public partial CrosshairItem? Editing { get; private set; }
    [ObservableProperty] public partial string Scene { get; set; } = "Dark";
    public IReadOnlyList<Swatch> Swatches { get; }
    public static IReadOnlyList<Named<int>> Outlines { get; } = [new(0, "None"), new(1, "All round"), new(2, "Top and left")];
    public IReadOnlyList<Named<int>> Styles => Known.Any(s => s.Value == Look.Style) ? Known : [.. Known, new(Look.Style, $"Style {Look.Style}, from the code")];
    private static readonly IReadOnlyList<Named<int>> Known = [new(Crosshair.Static, "Static"), new(Crosshair.Dynamic, "Dynamic"), new(Crosshair.StaticSquare, "Static square"), new(Crosshair.StaticQuadrant, "Static quadrant"), new(7, "Dynamic quadrant")];

    public int Style { get => Look.Style; set => Look = Look with { Style = value }; }
    public int Outline { get => Look.Outline; set => Look = Look with { Outline = value }; }
    public double Length { get => Look.Length; set => Look = Look with { Length = (int)value }; }
    public double Thickness { get => Look.Thickness; set => Look = Look with { Thickness = (int)value }; }
    public double Gap { get => Look.Gap; set => Look = Look with { Gap = (int)value }; }
    public double Alpha { get => Math.Round(Look.Alpha / 2.55); set => Look = Look with { Alpha = (byte)Math.Round(value * 2.55) }; }
    public bool Dot { get => Look.Dot; set => Look = Look with { Dot = value }; }
    public bool TStyle { get => Look.TStyle; set => Look = Look with { TStyle = value }; }
    public bool FollowRecoil { get => Look.FollowRecoil; set => Look = Look with { FollowRecoil = value }; }
    public string Hex
    {
        get => $"#{Look.Red:X2}{Look.Green:X2}{Look.Blue:X2}";
        set
        {
            var h = value.Trim().TrimStart('#');
            if (h.Length == 6 && int.TryParse(h, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) Look = Look with { Red = (byte)(v >> 16), Green = (byte)(v >> 8), Blue = (byte)v };
            else OnPropertyChanged();
        }
    }
    public string NewCode => CrosshairCode.Write(Look);
    public bool CanUpdate => Editing is { } e && e.Saved.Code != NewCode;
    public string Seen => !CrosshairLook.CanDraw(Look) ? "This shape is drawn by the game itself, so there is no preview. The code is right all the same."
        : Look.Style == Crosshair.Static ? "Left at its real size on a 1080 screen, right four times as big."
        : "Shown while you stand still. In the game it opens up as you move or shoot.";
    public string? SizeNote => Look.ScreenHeight == 1080 ? null : $"Lengths count pixels on a screen {Look.ScreenHeight} high, as in the code. The game scales them to yours.";

    partial void OnLookChanged(Crosshair value)
    {
        foreach (var n in (string[])[nameof(Styles), nameof(Style), nameof(Outline), nameof(Length), nameof(Thickness), nameof(Gap), nameof(Alpha), nameof(Dot), nameof(TStyle), nameof(FollowRecoil), nameof(Hex), nameof(NewCode), nameof(CanUpdate), nameof(Seen), nameof(SizeNote)])
            OnPropertyChanged(n);
    }
    partial void OnCodeChanged(string value)
    {
        (CodeProblem, CodeNote) = (null, null);
        if (value.Trim().Length == 0) return;
        if (CrosshairCode.Read(value) is not { } r) { CodeProblem = "That is not a complete crosshair code. Codes start with CS, and capital letters matter."; return; }
        (Look, Editing) = (r.Crosshair, null);
        CodeNote = !r.Old ? "Read. Change it below, save it, or copy it."
            : r.Rough ? "This is an old code, which Counter-Strike no longer takes. SleekHub made a new one from it. The old kind measured differently, so sizes are close, not exact: check them in the game."
            : "This is an older code, which Counter-Strike no longer takes. SleekHub made a new one with the same values.";
    }
    private void LoadSaved() => Saved = [.. S.Crosshairs.All().Select(s => new CrosshairItem(s, this))];

    [RelayCommand]
    private void PasteCode()
    {
        string t;
        try { t = System.Windows.Clipboard.GetText(); } catch (System.Runtime.InteropServices.COMException) { t = ""; }
        if (t.Trim().Length is 0 or > 200) { CodeProblem = "There is no crosshair code to paste. Copy one first."; return; }
        Code = "";
        Code = t.Trim();
    }
    [RelayCommand] private void CopyCode() => Copy(NewCode, "Code copied", "In Counter-Strike: Settings › Game › Crosshair › Share or Import.");
    [RelayCommand] private void CopyCommands() => Copy(Look.Commands(), "Commands copied", "Paste them into the game's console and press Enter.");
    [RelayCommand]
    private void SaveNew()
    {
        var id = S.Crosshairs.Add(Name, NewCode);
        Name = "";
        LoadSaved();
        Editing = Saved.FirstOrDefault(i => i.Saved.Id == id);
        S.Toasts.Show("Crosshair saved", null, ToastKind.Success);
    }
    [RelayCommand]
    private void Update()
    {
        if (Editing is not { } e) return;
        S.Crosshairs.Change(e.Saved.Id, NewCode);
        LoadSaved();
        Editing = Saved.FirstOrDefault(i => i.Saved.Id == e.Saved.Id);
        S.Toasts.Show($"{e.Name} changed", null, ToastKind.Success);
    }
    [RelayCommand] private void Reset() => (Look, Editing, Code) = (new(), null, "");
    public void Edit(CrosshairItem i) { Code = ""; (Look, Editing) = (i.Look, i); }
    public void Rename(CrosshairItem i, string name) { S.Crosshairs.Rename(i.Saved.Id, name); var e = Editing?.Saved.Id; LoadSaved(); Editing = Saved.FirstOrDefault(x => x.Saved.Id == e); }
    public void Remove(CrosshairItem i)
    {
        S.Crosshairs.Remove(i.Saved.Id);
        if (Editing?.Saved.Id == i.Saved.Id) Editing = null;
        LoadSaved();
        S.Toasts.Show($"{i.Name} removed", null, ToastKind.Info, "Undo", () => { S.Crosshairs.Restore(i.Saved); LoadSaved(); });
    }

    // ---------- practice ----------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PracticeText))] public partial Practice Practice { get; private set; } = new();
    public string PracticeText => string.Join(Environment.NewLine, Practice.Commands());
    public bool Time { get => Practice.Time; set => Practice = Practice with { Time = value }; }
    public bool Money { get => Practice.Money; set => Practice = Practice with { Money = value }; }
    public bool Ammo { get => Practice.Ammo; set => Practice = Practice with { Ammo = value }; }
    public bool Grenades { get => Practice.Grenades; set => Practice = Practice with { Grenades = value }; }
    public bool Impacts { get => Practice.Impacts; set => Practice = Practice with { Impacts = value }; }
    public bool Heal { get => Practice.Heal; set => Practice = Practice with { Heal = value }; }
    public static IReadOnlyList<Named<PracticeBots>> BotKinds { get; } = [new(PracticeBots.None, "No bots"), new(PracticeBots.Standing, "Bots that stand still"), new(PracticeBots.Normal, "Bots that fight back")];
    [ObservableProperty] public partial Named<PracticeBots> Bots { get; set; }
    partial void OnBotsChanged(Named<PracticeBots> value) => Practice = Practice with { Bots = value.Value };
    [RelayCommand] private void CopyPractice() => Copy(Practice.OneLine, "Commands copied", "Host a match under Play › Practice, open the console, paste and press Enter.");
    [RelayCommand]
    private async Task WritePractice()
    {
        if (_game is not { } g || GameOpen("The file is written once the game is closed.")) return;
        if (!await S.Dialogs.ConfirmAsync("Add the practice file?", $"SleekHub writes {CsFiles.PracticeName} into the game's cfg folder, the place Valve made for players' own files. No file of the game changes.", "Add it",
            items: [CsFiles.PracticePath(g)], note: "Then host your own match, open the console and type: exec sleekhub_practice")) return;
        if (GameOpen("The file is written once the game is closed.")) return;
        var p = Practice;
        if (await Work(() => CsFiles.WritePractice(g, p), "The practice file was not written")) S.Toasts.Show("Practice file added", "Type exec sleekhub_practice in the console of your own match.", ToastKind.Success, "Copy", () => Copy("exec sleekhub_practice", "Copied"));
    }

    // ---------- settings ----------

    [ObservableProperty] public partial IReadOnlyList<CsAccount> Accounts { get; private set; } = [];
    [ObservableProperty] public partial CsAccount? Account { get; set; }
    [ObservableProperty] public partial bool ManyAccounts { get; private set; }
    [ObservableProperty] public partial string CopyName { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<CsCopyItem> Copies { get; private set; } = [];
    [ObservableProperty] public partial string? NoCopies { get; private set; }
    private void ShowCopies(IReadOnlyList<CsProfile> l)
    {
        Copies = [.. l.Select(p => new CsCopyItem(p, this))];
        NoCopies = Accounts.Count == 0 ? "No Counter-Strike 2 settings were found on this PC. They appear after you start the game once." : l.Count == 0 ? "Nothing saved yet. Save your settings now and you can always come back to them." : null;
    }
    private async Task ReloadCopies() => ShowCopies(await Task.Run(S.CounterStrike.Profiles));

    [RelayCommand]
    private async Task SaveCopy()
    {
        if (Account is not { } a) { S.Toasts.Show("There is nothing to save yet", "Start Counter-Strike once, so it writes its settings.", ToastKind.Error); return; }
        if (GameOpen("It writes its settings when it closes, so a copy made now could miss your last changes.")) return;
        var name = CopyName;
        if (!await Work(() => S.CounterStrike.Save(a, name), "Your settings were not saved")) return;
        CopyName = "";
        await ReloadCopies();
        S.Toasts.Show("Settings saved", null, ToastKind.Success);
    }
    public async Task LoadCopy(CsCopyItem i)
    {
        if (Account is not { } a) { S.Toasts.Show("There is no place to put them yet", "Start Counter-Strike once, so it makes its settings folder.", ToastKind.Error); return; }
        const string why = "It would write its own settings back when it closes.";
        if (GameOpen(why)) return;
        if (!await S.Dialogs.ConfirmAsync($"Use {i.Name}?", $"This puts the saved keys, mouse, sound, crosshair and video settings back for {a.Name}.", "Use it",
            items: ["Your settings of right now are saved first, so you can go back", "Settings for another screen or graphics card come along too, if the copy was made on another PC"],
            note: "If Steam Cloud is on for Counter-Strike, Steam may bring back the settings from your account when the game starts. If that happens, turn Steam Cloud off for the game and use the copy again.")) return;
        if (GameOpen(why)) return;
        CsProfile? kept = null;
        var ok = await Work(() => kept = S.CounterStrike.Load(i.Profile, a), "The settings were not changed");
        await ReloadCopies();
        if (ok) S.Toasts.Show($"{i.Name} is in use", kept is null ? null : $"What you had before is saved as {kept.Name}.", ToastKind.Success);
    }
    public async Task RenameCopy(CsCopyItem i, string name) { await Work(() => S.CounterStrike.Rename(i.Profile, name), "The copy was not renamed"); await ReloadCopies(); }
    public async Task RemoveCopy(CsCopyItem i)
    {
        if (!await S.Dialogs.ConfirmAsync($"Delete {i.Name}?", "The copy goes to the Recycle Bin. The settings the game uses now stay as they are.", "Delete", true)) return;
        await Work(() => Platform.Shell.MoveToRecycleBin(i.Profile.Dir), "The copy was not deleted");
        await ReloadCopies();
    }

    // ---------- demos ----------

    [ObservableProperty] public partial IReadOnlyList<DemoItem> Demos { get; private set; } = [];
    [ObservableProperty] public partial string? NoDemos { get; private set; }
    [ObservableProperty] public partial string? DemoSummary { get; private set; }
    private async Task LoadDemos()
    {
        if (!_looked) return; // Find comes back here
        if (_game is not { } g) { (Demos, DemoSummary, NoDemos) = ([], null, "Counter-Strike 2 was not found, so there is nowhere to look for demos."); return; }
        try
        {
            var l = await Task.Run(() => CsFiles.Demos(g, _cts.Token), _cts.Token);
            Demos = [.. l.Select(d => new DemoItem(d, this))];
            DemoSummary = l.Count == 0 ? null : $"{Format.Count(l.Count, "demo")}, {Format.Bytes(l.Sum(d => d.Bytes))}";
            NoDemos = l.Count == 0 ? "No demos yet. Download one in the game under Watch › Your matches, and it shows up here." : null;
        }
        catch (OperationCanceledException) { }
    }
    [RelayCommand]
    private void OpenDemos()
    {
        if (_game is not { } g) return;
        var r = Path.Combine(g, "replays");
        Shell.Actions.Try(() => Platform.Shell.OpenFolder(Directory.Exists(r) ? r : g), "The folder did not open");
    }
    public async Task RenameDemo(DemoItem i, string name) { await Work(() => CsFiles.RenameDemo(i.Demo, name), "The demo was not renamed"); await LoadDemos(); }
    public async Task RemoveDemo(DemoItem i)
    {
        if (!await S.Dialogs.ConfirmAsync($"Delete {i.Name}?", $"The file goes to the Recycle Bin ({Format.Bytes(i.Demo.Bytes)}).", "Delete", true)) return;
        await Work(() => Platform.Shell.MoveToRecycleBin(i.Demo.Path), "The demo was not deleted");
        await LoadDemos();
    }

    // ---------- launch options ----------

    [ObservableProperty] public partial string? NowOptions { get; private set; }
    public IReadOnlyList<LaunchItem> Choices => field ??= [.. LaunchChoices.All.Select(c => new LaunchItem(c, () => OnPropertyChanged(nameof(Options))))];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] public partial string Hz { get; set; } = "";
    public string Options => LaunchChoices.Build(Choices.Where(c => c.On).Select(c => c.Choice.Id), int.TryParse(Hz, NumberStyles.None, CultureInfo.InvariantCulture, out var h) ? h : null);
    [RelayCommand] private void CopyOptions() { if (Options.Length == 0) S.Toasts.Show("Nothing is chosen yet"); else Copy(Options, "Launch options copied", "In Steam: Properties › General › Launch options."); }
    [RelayCommand] private void OpenSteam() => Shell.Actions.Try(() => GameLauncher.OpenUri($"steam://gameproperties/{CsFiles.AppId}"), "Steam did not open");
}

public sealed partial class LaunchItem(LaunchChoice c, Action changed) : ObservableObject
{
    public LaunchChoice Choice => c;
    [ObservableProperty] public partial bool On { get; set; }
    partial void OnOnChanged(bool value) => changed();
}

/// <summary>A row with a name that can be changed in place.</summary>
public abstract partial class RenameRow(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] public partial bool Renaming { get; private set; }
    [ObservableProperty] public partial string NewName { get; set; } = name;
    protected abstract void Rename(string to);
    [RelayCommand] private void StartRename() { if (Renaming) FinishRename(); else Renaming = true; }
    [RelayCommand] private void FinishRename() { Renaming = false; if (NewName.Trim().Length > 0 && NewName.Trim() != Name) Rename(NewName.Trim()); else NewName = Name; }
    [RelayCommand] private void CancelRename() => (Renaming, NewName) = (false, Name);
}
public sealed partial class CrosshairItem(SavedCrosshair s, CounterStrikeViewModel p) : RenameRow(s.Name)
{
    public SavedCrosshair Saved => s;
    public Crosshair Look { get; } = CrosshairCode.Read(s.Code)?.Crosshair ?? new();
    protected override void Rename(string to) => p.Rename(this, to);
    [RelayCommand] private void Edit() => p.Edit(this);
    [RelayCommand] private void Copy() => p.Copy(s.Code, $"{Name} copied", "In Counter-Strike: Settings › Game › Crosshair › Share or Import.");
    [RelayCommand] private void Remove() => p.Remove(this);
}
public sealed partial class CsCopyItem(CsProfile c, CounterStrikeViewModel p) : RenameRow(c.Name)
{
    public CsProfile Profile => c;
    public string Details => $"{(c.Automatic ? "Saved by itself" : "Saved")} {Format.Ago(c.SavedUtc)}, {Format.Count(c.Files, "file")}";
    protected override void Rename(string to) => _ = p.RenameCopy(this, to);
    [RelayCommand] private Task Use() => p.LoadCopy(this);
    [RelayCommand] private Task Remove() => p.RemoveCopy(this);
}
public sealed partial class DemoItem(Demo d, CounterStrikeViewModel p) : RenameRow(d.Name)
{
    public Demo Demo => d;
    public bool Good => d.Info is not null;
    public string Map => d.Info?.Map ?? "Unknown map";
    public string Details => string.Join("  ·  ", new[]
    {
        d.Info is null ? "Not a CS2 demo, or damaged" : d.Info.Length is { } l ? $"{(int)l.TotalMinutes}:{l.Seconds:00} long" : "Length unknown", Format.Bytes(d.Bytes), Format.Ago(d.WhenUtc), d.Info?.Server,
    }.OfType<string>());
    protected override void Rename(string to) => _ = p.RenameDemo(this, to);
    [RelayCommand] private void Watch() => p.Copy(d.Command, "Command copied", "Start Counter-Strike, open the console, paste and press Enter.");
    [RelayCommand] private void ShowFile() => p.Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(d.Path), "The folder did not open");
    [RelayCommand] private Task Remove() => p.RemoveDemo(this);
}
