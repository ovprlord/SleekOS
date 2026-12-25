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

public sealed partial class ShareItem(PackParts part, string name, string detail, bool there, bool on) : ObservableObject
{
    public PackParts Part => part;
    public string Name => name;
    public string Detail => there ? detail : "This instance has none";
    public bool There => there;
    [ObservableProperty] public partial bool Selected { get; set; } = on && there;
}

/// <summary>Writes an instance to one file that friends can import into Prism.</summary>
public sealed partial class SharePackDialog : DialogBase
{
    private readonly AppServices _s;
    private readonly PrismInstance _x;
    private readonly CancellationTokenSource _stop = new();
    public override string Title => "Share this modpack";
    public override double Width => 560;
    public override bool CanDismiss => Busy is null;
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string Version { get; set; } = "1.0";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Ready), nameof(CanWrite))] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanWrite))] public partial string? Done { get; private set; }
    [ObservableProperty] public partial string? Note { get; private set; }
    public IReadOnlyList<ShareItem> Parts { get; }
    public bool Ready => Busy is null;
    public bool CanWrite => Busy is null && Done is null;
    private string? _file;

    public SharePackDialog(AppServices s, PrismInstance x)
    {
        (_s, _x, Name) = (s, x, x.Name);
        bool Has(string d) => Directory.Exists(Path.Combine(x.GameDir, d)) && Directory.EnumerateFileSystemEntries(Path.Combine(x.GameDir, d)).Any();
        bool File_(string f) => File.Exists(Path.Combine(x.GameDir, f));
        Parts =
        [
            new(PackParts.ModSettings, "Mod settings", "How each mod is set up", Has("config"), true), new(PackParts.ResourcePacks, "Resource packs", "Every pack in the folder", Has("resourcepacks"), true), new(PackParts.Shaders, "Shaders", "With their settings", Has("shaderpacks"), true),
            new(PackParts.GameSettings, "Game settings and controls", "Your key bindings, video settings and volume", File_("options.txt"), false), new(PackParts.Servers, "Server list", "Friends see the names and addresses", File_("servers.dat"), false),
        ];
    }

    [RelayCommand]
    private async Task Write()
    {
        var name = Name.Trim();
        if (name.Length == 0) { Problem = "Give the modpack a name."; return; }
        Problem = null;
        var d = new SaveFileDialog { Title = "Save the modpack", Filter = "Modpack|*.mrpack", FileName = string.Concat((name + " " + Version.Trim()).Trim().Split(Path.GetInvalidFileNameChars())) + ".mrpack" };
        if (d.ShowDialog() != true) return;
        Busy = "Looking up the mods…";
        var progress = new Progress<string>(p => { if (Busy is not null) Busy = p; });
        try
        {
            var files = new[] { ("mods", "*.jar"), ("resourcepacks", "*.zip"), ("shaderpacks", "*.zip") }.SelectMany(f => SafeIo.Files(Path.Combine(_x.GameDir, f.Item1), f.Item2)).ToList();
            var inv = await _s.Mods.IdentifyAsync(files, _stop.Token);
            // Without an answer from Modrinth every mod would be copied into the file, which is not what was asked for.
            if (inv.Known.Count == 0 && inv.Problems.Count > 0) throw new ModException(inv.Problems[0]);
            var parts = Parts.Where(p => p.Selected).Aggregate(PackParts.None, (a, p) => a | p.Part);
            var r = await Task.Run(() => PackExport.Write(d.FileName, name, Version.Trim() is { Length: > 0 } v ? v : "1.0", _x, inv.Known, parts, progress, _stop.Token));
            _file = r.Path;
            Done = $"Saved {Path.GetFileName(r.Path)} ({Format.Bytes(r.SizeBytes)}). Friends choose Add Instance, then Import, in Prism Launcher. The Modrinth app opens it too.";
            Note = r.Included.Count == 0 ? $"All {r.Linked} files are downloaded from Modrinth when a friend imports it."
                : $"{r.Linked} are downloaded from Modrinth. {Format.Count(r.Included.Count, "file")} not found there {(r.Included.Count == 1 ? "is" : "are")} inside the pack: {string.Join(", ", r.Included.Take(6))}{(r.Included.Count > 6 ? $" and {r.Included.Count - 6} more" : "")}. Before you post the pack publicly, check that their authors allow it.";
            _s.Log.Info($"Shared {_x.Name}: {r.Linked} linked, {r.Included.Count} included");
        }
        catch (ModException e) { Problem = e.Message; }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Problem = "The file was not saved. " + e.Message; }
        finally { Busy = null; }
    }
    [RelayCommand] private void Show() { if (_file is { } f) try { Shell.ShowInExplorer(f); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or LaunchException || SafeIo.IsExpected(e)) { Problem = e.Message; } }
}

public sealed partial class ReadyItem(ModManager.Readiness? r, string name, string? icon, string state, string text, Action? open) : ObservableObject
{
    public ModManager.Readiness? Readiness => r;
    public string Name => name;
    public string? Icon => icon;
    /// <summary>Ready, Beta, NotYet or Unknown.</summary>
    public string State => state;
    public string StateText => state switch { "Ready" => "Ready", "Beta" => "Beta only", "NotYet" => "Not yet", _ => "Cannot tell" };
    public string Text => text;
    public bool CanOpen => open is not null;
    [RelayCommand] private void Open() => open?.Invoke();
}

/// <summary>Which mods of this installation already exist for another Minecraft version, and a new instance made of those that do.</summary>
public sealed partial class VersionCheckViewModel(ShellViewModel shell, string title, MinecraftTarget target, IReadOnlyList<ModItem> mods, PrismInstall? prism, Action<ModItem> open) : PageViewModel(shell)
{
    public override string Title => "Will it update?";
    public override string Section => "Launcher";
    public string Subtitle => $"{title} runs {target.Loader} on Minecraft {target.MinecraftVersion}. Choose another version to see which of its mods are ready.";
    private readonly PrismCreate _make = new(shell.S.Http);
    private CancellationTokenSource _cts = new();
    [ObservableProperty] public partial IReadOnlyList<string> Versions { get; private set; } = [];
    [ObservableProperty] public partial string? Version { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ReadyItem> Items { get; private set; } = [];
    [ObservableProperty] public partial string? Summary { get; private set; }
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMake))] public partial string? Busy { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMake))] public partial bool AnyReady { get; private set; }
    public string MakeText => $"Make a {Version} copy";
    public bool CanMake => prism is not null && AnyReady && Busy is null;
    private LoaderChoice? _loader;
    private bool _host;

    public override void Enter() { if (Versions.Count == 0) _ = StartAsync(); }
    public override void Leave() { if (!_making) _cts.Cancel(); }
    private bool _making;

    [RelayCommand]
    private async Task StartAsync()
    {
        if (Versions.Count > 0) { await CheckAsync(); return; }
        (Busy, Problem) = ("Reading Minecraft's versions…", null);
        try
        {
            var all = (await _make.VersionsAsync(default)).ToList();
            var at = all.IndexOf(target.MinecraftVersion!);
            Versions = [.. all.Where(v => v != target.MinecraftVersion)];
            Busy = null;
            // The newest one; for someone who is already there, the one before it.
            Version = at == 0 ? Versions.FirstOrDefault() : all.FirstOrDefault();
        }
        catch (ModException e) { (Problem, Busy) = (e.Message, null); }
    }

    partial void OnVersionChanged(string? value) { OnPropertyChanged(nameof(MakeText)); if (value is not null) _ = CheckAsync(); }

    private async Task CheckAsync()
    {
        _cts.Cancel();
        var ct = (_cts = new CancellationTokenSource()).Token;
        var version = Version!;
        (Busy, Problem, Items, Summary, AnyReady, _loader) = ($"Asking about {version}…", null, [], null, false, null);
        try
        {
            _loader = (await _make.LoadersAsync(version, ct, target.Loader)).FirstOrDefault();
            ct.ThrowIfCancellationRequested();
            if (_loader is null) { Problem = $"{target.Loader} itself does not exist for Minecraft {version}, so no mod can be ready."; return; }
            var on = mods.Where(m => m.Mod.Enabled).ToList();
            var bare = on.Where(m => m.Known is null).Select(m => m.Mod.FilePath).ToList();
            var known = on.Select(m => m.Known).OfType<KnownFile>().Concat(bare.Count > 0 ? (await S.Mods.IdentifyAsync(bare, ct)).Known : []).ToList();
            var ready = (await S.Mods.CheckVersionAsync(known, target with { MinecraftVersion = version }, ct)).ToDictionary(r => r.Installed.Path, StringComparer.OrdinalIgnoreCase);
            var own = await Task.Run(() => on.Select(m => m.Mod.FilePath).Where(f => !ready.ContainsKey(f) && SleekHost.Is(f)).ToHashSet(StringComparer.OrdinalIgnoreCase), ct);
            _host = own.Count > 0 && SleekHost.WhyNot(target with { MinecraftVersion = version }) is null;
            ct.ThrowIfCancellationRequested();
            Items = [.. on.Select(m =>
            {
                if (own.Contains(m.Mod.FilePath)) return new ReadyItem(null, m.Name, m.Icon, _host ? "Ready" : "NotYet", SleekHost.WhyNot(target with { MinecraftVersion = version }) ?? "One file works on every version it supports.", null);
                if (!ready.TryGetValue(m.Mod.FilePath, out var r)) return new ReadyItem(null, m.Name, m.Icon, "Unknown", "Neither site knows this file. Look on its author's page.", null);
                var (state, text) = r.Fits is not { } f ? ("NotYet", $"Nothing for {version} so far. You have {r.Installed.Current.VersionName}.")
                    : f.VersionId == r.Installed.Current.VersionId ? ("Ready", $"The file you have, {f.VersionName}, works on both.")
                    : (f.Channel == ReleaseChannel.Release ? "Ready" : "Beta", $"{f.VersionName}{(f.PublishedUtc is { } d ? ", from " + Format.Ago(d) : "")}");
                return new ReadyItem(r, r.Project?.Title ?? m.Name, m.Icon ?? r.Project?.IconUrl, state, text, () => open(m));
            }).OrderBy(i => i.State switch { "NotYet" => 0, "Unknown" => 1, "Beta" => 2, _ => 3 }).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];
            int N(string s) => Items.Count(i => i.State == s);
            var ok = N("Ready") + N("Beta");
            Percent = Items.Count == 0 ? 0 : 100.0 * ok / Items.Count;
            AnyReady = Items.Any(i => i.State is "Ready" or "Beta" && i.Readiness is not null);
            Summary = ok == Items.Count ? $"All {ok} mods are ready for {version}" : $"{ok} of {Items.Count} mods are ready for {version}";
            if (N("Beta") > 0) Summary += $", {N("Beta")} of them as a beta";
            OnPropertyChanged(nameof(CanMake));
        }
        catch (OperationCanceledException) { return; }
        catch (ModException e) { if (!ct.IsCancellationRequested) Problem = e.Message; }
        finally { if (!ct.IsCancellationRequested) Busy = null; }
    }

    /// <summary>The instance that was checked is never touched.</summary>
    [RelayCommand]
    private async Task Make()
    {
        if (!CanMake || prism is null || _loader is not { } loader || Version is not { } version) return;
        var ct = _cts.Token;
        var left = Items.Where(i => i.State is "NotYet" or "Unknown").Select(i => i.Name).ToList();
        var name = $"{title} {version}";
        string? made = null;
        _making = true;
        try
        {
            Busy = "Finding out what they need…";
            var there = target with { Name = name, MinecraftVersion = version };
            var plan = await S.Mods.PlanCopyAsync([.. Items.Select(i => i.Readiness).OfType<ModManager.Readiness>()], there, ct);
            Busy = null;
            var n = plan.Steps.Count(s => s.File.Url is not null);
            if (!await S.Dialogs.ConfirmAsync($"Make {name}?", $"SleekHub makes a new Prism instance and downloads {Format.Count(n, "mod")} into it. {title} stays as it is.", "Make it",
                items: [.. left.Select(l => $"{l} is left out"), .. plan.Problems], note: "Worlds are not copied. A world opened in a newer version cannot go back, so copy one only after a backup.")) return;
            Busy = "Making the instance…";
            made = await Task.Run(() => PrismCreate.Create(prism, name, version, loader));
            var dir = Path.Combine(prism.InstancesDir, made, "minecraft");
            var files = await S.Mods.InstallAsync(plan, there with { GameDir = dir }, new Progress<string>(p => { if (Busy is not null) Busy = p; }), ct);
            if (_host) await Task.Run(() => S.SleekHost.Put(there with { GameDir = dir }, Platform.Shell.MoveToRecycleBin), ct);
            S.Toasts.Show($"{name} is ready", $"{Format.Count(files.Count + (_host ? 1 : 0), "mod")} added. Copy to another instance, on the old one's Mods page, brings packs and settings over.", ToastKind.Success);
        }
        catch (OperationCanceledException) { }
        catch (ModException e) { S.Toasts.Error(made is null ? "The copy was not made" : "Not every mod was downloaded", e); }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("The copy was not made", e); }
        finally { (_making, Busy) = (false, null); }
        if (made is null) return;
        await S.Library.ScanAsync(GamePlatform.Prism);
        if (S.Library.Games.FirstOrDefault(g => g.Platform == GamePlatform.Prism && g.PlatformId == PrismScanner.PlatformId(prism, made)) is { } game && Shell.Page == this) Shell.Open(new GameDetailViewModel(Shell, game) { Tab = "Mods" });
    }
}

/// <summary>The search for a mod that crashes the game. It outlives the page and SleekHub itself, because the game is played in between.</summary>
public sealed partial class MinecraftViewModel
{
    private HuntState? _hunt;
    [ObservableProperty] public partial bool Hunting { get; private set; }
    [ObservableProperty] public partial bool HuntAsking { get; private set; }
    [ObservableProperty] public partial string HuntTitle { get; private set; } = "";
    [ObservableProperty] public partial string HuntText { get; private set; } = "";
    [ObservableProperty] public partial bool HuntFound { get; private set; }
    [ObservableProperty] public partial bool HuntWorking { get; private set; }

    /// <summary>Half the mods may be off right now, so nothing should take the list as it stands for the real one.</summary>
    private bool MidHunt()
    {
        if (_hunt is not { End: HuntEnd.None }) return false;
        S.Toasts.Show("Finish finding the bad mod first", "Some of your mods are off for now. Answer the question above, or put them all back.", ToastKind.Error);
        return true;
    }

    public void RefreshHunt()
    {
        _hunt ??= ModHunt.Load(S.Database, Target.GameDir);
        Hunting = _hunt is not null;
        if (_hunt is not { } h) return;
        string Names(IReadOnlyList<string> files) => string.Join(" and ", files.Select(f => _mods.FirstOrDefault(m => ModHunt.Plain(m.FileName).Equals(f, StringComparison.OrdinalIgnoreCase))?.Name ?? f));
        (HuntAsking, HuntFound) = (h.End == HuntEnd.None, h.End == HuntEnd.Found);
        (HuntTitle, HuntText) = h.End switch
        {
            HuntEnd.Found => ($"Found it: {Names(h.Suspects)}", (h.Suspects.Count > 1 ? "They need each other, so they cannot be told apart. " : "") + (h.Off.Count > h.Suspects.Count ? $"Off now, with {Names([.. h.Off.Except(h.Suspects)])}, which needs it. " : "Only this is off now, and everything else is back on. ") + "Look for an update of it, or keep it off."),
            HuntEnd.Several => ("No single mod is to blame", "The game still crashed with each mod in turn left out. More than one mod is causing it, or it is something else, such as too little memory. The Logs tab may say. All mods are back on."),
            _ => ($"Finding the bad mod: try {h.Round}, at most {Format.Count(ModHunt.TriesLeft(h), "try", "tries")} left", $"{h.Off.Count} of {h.Original.Count} mods {(h.Off.Count == 1 ? "is" : "are")} off for now. Play until it would normally crash, close the game, then say what happened."
                + (IsRunning ? "" : ModHunt.CrashSince(Target.GameDir, h.RoundUtc) is not null ? " A crash report was written during this try." : "")),
        };
    }

    [RelayCommand]
    private async Task Hunt()
    {
        if (_hunt is not null) { RefreshHunt(); return; }
        if (Blocked()) return;
        var on = _mods.Where(m => m.Mod.Enabled).ToList();
        if (on.Count < 2) { S.Toasts.Show("There is nothing to compare", "This needs at least two mods that are turned on.", ToastKind.Error); return; }
        var tries = (int)Math.Ceiling(Math.Log2(on.Count)) + 1;
        if (!await S.Dialogs.ConfirmAsync("Find the mod that crashes the game?", $"SleekHub turns about half of your {on.Count} mods off. You start the game and say whether it still crashes. Each answer halves what is left, so it takes at most about {tries} tries.", "Start",
            note: "Worlds can lose blocks and items from mods that are off. Use a new test world for this, or back up the ones you care about on the Worlds page. Nothing is deleted, and when it ends every mod is put back.")) return;
        await StepAsync(needs => ModHunt.Start([.. on.Select(m => m.FileName)], needs, DateTime.UtcNow));
    }
    [RelayCommand] private Task HuntCrashed() => AnswerAsync(false);
    [RelayCommand] private Task HuntWorks() => AnswerAsync(true);
    private async Task AnswerAsync(bool works)
    {
        if (_hunt is not { } h || StillRunning()) return;
        await StepAsync(needs => ModHunt.Answer(h, works, needs, DateTime.UtcNow));
    }

    /// <summary>Saved before the files change, so the way back is known even if SleekHub is closed half way.</summary>
    private async Task StepAsync(Func<IReadOnlyDictionary<string, IReadOnlySet<string>>, HuntState> next)
    {
        if (HuntWorking) return;
        HuntWorking = true;
        var before = _hunt;
        try
        {
            var mods = await Task.Run(() => PrismService.ReadGameDir(Target.GameDir, default).Mods);
            var h = await Task.Run(() => next(ModCheck.Needs(mods)));
            ModHunt.Save(S.Database, Target.GameDir, h);
            try { await Task.Run(() => ModHunt.Apply(mods, h.Original, h.Off)); }
            catch { ModHunt.Save(S.Database, Target.GameDir, before); throw; }
            _hunt = h;
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("The mods were not changed", e); }
        finally { HuntWorking = false; }
        await ReloadAsync();
    }

    /// <summary>Ends the search. The culprit can stay off; otherwise everything goes back to how it was.</summary>
    [RelayCommand]
    private async Task EndHunt(string? keepOff)
    {
        if (_hunt is not { } h || HuntWorking || StillRunning()) return;
        if (keepOff is null)
        {
            try { await Task.Run(() => ModHunt.Apply(PrismService.ReadGameDir(Target.GameDir, default).Mods, h.Original, [])); }
            catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("The mods were not put back", e); return; }
            S.Toasts.Show("Your mods are back as they were", null, ToastKind.Success);
        }
        ModHunt.Save(S.Database, Target.GameDir, null);
        _hunt = null;
        await ReloadAsync();
    }
    [RelayCommand] private void ShowCulprit() { if (_hunt is { Suspects: [var f, ..] }) { ModSearch = _mods.FirstOrDefault(m => ModHunt.Plain(m.FileName).Equals(f, StringComparison.OrdinalIgnoreCase))?.Name ?? f; TabRequested?.Invoke("Mods"); } }
    [RelayCommand] private Task HuntPlay() => _shell.Actions.PlayAsync(_game);

    [RelayCommand]
    private Task Share() => MidHunt() ? Task.CompletedTask : _prism is var (_, x) ? S.Dialogs.ShowAsync(new SharePackDialog(S, x)) : Task.CompletedTask;

    [RelayCommand]
    private void CheckVersion()
    {
        if (MidHunt()) return;
        if (Target is not { LoaderId: not null, MinecraftVersion: not null } || !_mods.Exists(m => m.Mod.Enabled)) { S.Toasts.Show("There are no mods to check", "This needs a mod loader and at least one mod that is turned on.", ToastKind.Error); return; }
        _shell.Open(new VersionCheckViewModel(_shell, _game.Title, Target, [.. _mods], _prism?.Install, m => _ = OpenProjectAsync(m)));
    }
}
