using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class ModItem(MinecraftMod mod, MinecraftViewModel owner) : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Name), nameof(Icon), nameof(Details), nameof(Enabled))] public partial MinecraftMod Mod { get; set; } = mod;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Details), nameof(HasUpdate), nameof(UpdateText), nameof(CanOpen))] public partial KnownFile? Known { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateText))] public partial ModUpdate? Update { get; set; }
    public string Name => Mod.Name;
    /// <summary>The picture inside the file. The site's own is better when that one is missing or only a wide banner.</summary>
    public string? Icon => SiteIcon ?? Mod.Icon;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Icon))] public partial string? SiteIcon { get; set; }
    public bool CanOpen => Known is not null;
    [RelayCommand] private Task Open() => owner.OpenProjectAsync(this);
    public string Details => string.Join("  ·  ", new[] { Mod.Version, Known?.Current.Source.ToString(), Format.Bytes(Mod.SizeBytes) }.Where(s => !string.IsNullOrEmpty(s)));
    public string FileName => Mod.FileName;
    public bool HasUpdate => Update is not null;
    public string UpdateText => Update is { } u ? $"Update to {u.New.VersionName}" : "";
    public bool Enabled { get => Mod.Enabled; set { if (value != Mod.Enabled) owner.SetEnabled(this, value); OnPropertyChanged(); } }
    [RelayCommand] private Task UpdateNow() => owner.UpdateAsync([this]);
    [RelayCommand] private Task Remove() => owner.RemoveModAsync(this);
}

public sealed partial class WorldItem(MinecraftWorld w, bool canJoin, Func<Task> play, Action folder, Func<Task> backups, Action map) : ObservableObject
{
    [RelayCommand] private Task Backups() => backups();
    [RelayCommand] private void ShowMap() => map();
    public string Name => w.Name;
    public string? Icon => w.IconPath;
    public string Details => string.Join("  ·  ", new[] { w.Hardcore ? "Hardcore" : w.GameMode, w.Version, w.LastPlayedUtc is { } d ? "Played " + Format.Ago(d) : null, w.FolderName != w.Name ? "Folder " + w.FolderName : null }.Where(s => !string.IsNullOrEmpty(s)));
    public bool CanJoin => canJoin;
    [RelayCommand] private Task Play() => play();
    [RelayCommand] private void OpenFolder() => folder();
}
public sealed partial class PackItem(MinecraftPack p, ContentKind kind, MinecraftViewModel owner) : ObservableObject
{
    [ObservableProperty] public partial string? Icon { get; set; } = p.Icon;
    public MinecraftPack Pack => p;
    public ContentKind Kind => kind;
    public string Name => p.Name;
    public string Details => string.Join("  ·  ", new[] { p.SizeBytes is { } b ? Format.Bytes(b) : "Folder", p.Description }.Where(x => !string.IsNullOrEmpty(x)));
    [RelayCommand] private Task Remove() => owner.RemovePackAsync(this);
}
public sealed partial class ShotItem(string file, ShellViewModel shell, Action removed) : ObservableObject
{
    public string File => file;
    public string Name { get; } = Path.GetFileNameWithoutExtension(file);
    [RelayCommand] private void Open() => shell.Actions.Try(() => Shell.OpenPicture(file), "The picture did not open");
    [RelayCommand] private void ShowInFolder() => shell.Actions.Try(() => Shell.ShowInExplorer(file), "The folder did not open");
    [RelayCommand] private void Copy() => shell.Actions.Try(() =>
    {
        // Both ways: as a picture for chats and editors, and as a file for folders and e-mail.
        var img = new System.Windows.Media.Imaging.BitmapImage();
        img.BeginInit(); img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; img.UriSource = new Uri(file); img.EndInit(); img.Freeze();
        var d = new DataObject();
        d.SetImage(img);
        d.SetFileDropList([file]);
        try { Clipboard.SetDataObject(d, true); } catch (System.Runtime.InteropServices.COMException) { throw new IOException("Another app is using the clipboard. Try again."); }
        shell.S.Toasts.Show("Screenshot copied", null, ToastKind.Success);
    }, "The picture was not copied");
    [RelayCommand] private async Task Delete()
    {
        if (!await shell.S.Dialogs.ConfirmAsync("Delete this screenshot?", $"{Path.GetFileName(file)} goes to the Recycle Bin.", "Delete")) return;
        shell.Actions.Try(() => { Shell.MoveToRecycleBin(file); removed(); }, "The screenshot was not deleted");
    }
}

public sealed partial class BackupItem(WorldBackup b, WorldBackupsDialog owner) : ObservableObject
{
    public string When { get; } = $"{b.CreatedUtc.ToLocalTime():d MMMM yyyy, HH:mm}";
    public string Details { get; } = $"{Format.Bytes(b.SizeBytes)}  ·  {(b.Automatic ? "Automatic" : "Made by you")}";
    [RelayCommand] private Task Restore() => owner.RestoreAsync(b);
    [RelayCommand] private void Delete() => owner.Delete(b);
}

public sealed partial class WorldBackupsDialog(AppServices s, string gameDir, MinecraftWorld world, Func<bool> running, Action changed) : DialogBase
{
    public override string Title => $"Backups of {world.Name}";
    public override double Width => 600;
    public override bool CanDismiss => Busy is null;
    [ObservableProperty] public partial IReadOnlyList<BackupItem> Items { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Ready))] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Done { get; private set; }
    public bool Ready => Busy is null;
    public WorldBackupsDialog Load() { Items = [.. s.Worlds.List(gameDir, world.FolderName).Select(b => new BackupItem(b, this))]; return this; }

    [RelayCommand]
    private Task Create()
    {
        (Problem, Done) = (null, null);
        if (running()) { Problem = "Close the game first. A world copied while it is being saved can come out broken."; return Task.CompletedTask; }
        return Work("Backing up…", p => { s.Worlds.Create(gameDir, world.FolderName, false, p); return "Backup made."; });
    }
    public Task RestoreAsync(WorldBackup b) => Work("Restoring…", _ => $"Restored as a new world in the folder “{s.Worlds.Restore(b, gameDir)}”. Minecraft shows both under the same name, with the folder below it. Your current world is unchanged.");

    private async Task Work(string text, Func<IProgress<string>, string> work)
    {
        if (Busy is not null) return;
        (Problem, Done, Busy) = (null, null, text);
        var progress = new Progress<string>(t => { if (Busy is not null) Busy = t; });
        try { Done = await Task.Run(() => work(progress)); }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException or ArgumentException) { Problem = e.Message; s.Log.Error("World backup", e); }
        finally { Busy = null; }
        Load();
        changed();
    }

    public void Delete(WorldBackup b)
    {
        (Problem, Done) = (null, null);
        try { Shell.MoveToRecycleBin(b.Path); Done = "The backup is in the Recycle Bin."; }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is LaunchException) { Problem = e.Message; }
        Load();
    }
}

public sealed partial class ServerItem(MinecraftServer s, bool canJoin, Func<Task> play) : ObservableObject
{
    public string Name => s.Name;
    public string Address => s.Address;
    [ObservableProperty] public partial string? Icon { get; private set; } = s.Icon;
    public bool CanJoin => canJoin;
    [RelayCommand] private Task Play() => play();

    [ObservableProperty] public partial string Status { get; private set; } = "Checking…";
    [ObservableProperty] public partial string? Message { get; private set; }
    [ObservableProperty] public partial bool Online { get; private set; }
    public async Task CheckAsync(CancellationToken ct)
    {
        Status = "Checking…";
        try
        {
            var r = await ServerPing.QueryAsync(s.Address, Dns.MinecraftServer, ct);
            Icon = r.Icon ?? Icon;
            (Online, Status, Message) = (true, $"{r.Online:N0} of {r.Max:N0} playing  ·  {r.PingMs} ms", string.Join("  ·  ", new[] { r.Version, r.Message }.Where(x => !string.IsNullOrEmpty(x))));
        }
        catch (IOException e) { (Online, Status, Message) = (false, e.Message, null); }
        catch (OperationCanceledException) { }
    }
}

public sealed record ModProblemItem(ModProblem Problem, string? FixText, IAsyncRelayCommand Fix)
{
    public string Title => Problem.Title;
    public string Text => Problem.Text;
}

public sealed partial class ModCheckDialog(MinecraftViewModel owner) : DialogBase
{
    public override string Title => "Mod problems";
    public override double Width => 640;
    [ObservableProperty] public partial IReadOnlyList<ModProblemItem> Items { get; private set; } = [];
    [ObservableProperty] public partial bool Working { get; private set; } = true;
    [ObservableProperty] public partial bool Clean { get; private set; }
    public string? FindWhat { get; private set; }
    /// <summary>The user wants everything that is missing, in one go.</summary>
    public bool AddAll { get; private set; }
    [ObservableProperty] public partial bool AnyMissing { get; private set; }
    [RelayCommand] private void AddMissing() { AddAll = true; Finish(true); }

    public async Task RunAsync()
    {
        (Working, Clean) = (true, false);
        var found = await Task.Run(owner.CheckMods);
        Items = [.. found.Select(p => new ModProblemItem(p, p.Kind switch { ModProblemKind.TurnedOff => "Turn on", ModProblemKind.WrongLoader => "Turn off", ModProblemKind.Missing => "Find it", _ => null }, new AsyncRelayCommand(() => FixAsync(p))))];
        AnyMissing = found.Any(p => p.Kind == ModProblemKind.Missing);
        (Working, Clean) = (false, found.Count == 0);
    }
    private async Task FixAsync(ModProblem p)
    {
        if (p.Kind == ModProblemKind.Missing) { FindWhat = p.Search; Finish(true); return; }
        if (owner.SetEnabled(p.Files, p.Kind == ModProblemKind.TurnedOff)) await RunAsync();
    }
}

public sealed partial class ModSetItem(ModSet set, ModSetPlan plan, ModSetsDialog owner) : ObservableObject
{
    public ModSet Set => set;
    public ModSetPlan Plan => plan;
    public string Name => set.Name;
    public bool InUse => plan.TurnOn.Count + plan.TurnOff.Count == 0;
    public string Details => string.Join("  ·  ", new[]
    {
        $"{Format.Count(set.Mods.Count(m => m.On), "mod")} on", InUse ? "In use" : string.Join(", ", new[] { plan.TurnOn.Count > 0 ? $"turns {plan.TurnOn.Count} on" : null, plan.TurnOff.Count > 0 ? $"turns {plan.TurnOff.Count} off" : null }.OfType<string>()),
        plan.Missing.Count > 0 ? $"{plan.Missing.Count} no longer installed" : null, plan.NotInSet > 0 ? $"{plan.NotInSet} added since, left alone" : null,
    }.OfType<string>());
    public string? Missing => plan.Missing.Count > 0 ? "No longer installed: " + string.Join(", ", plan.Missing) : null;
    [RelayCommand] private void Use() => owner.Use(this);
    [RelayCommand] private void Delete() => owner.Delete(this);
}

public sealed partial class ModSetsDialog : DialogBase
{
    private readonly AppServices _s;
    private readonly MinecraftViewModel _owner;
    public override string Title => "Mod sets";
    public override double Width => 600;
    [ObservableProperty] public partial IReadOnlyList<ModSetItem> Items { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveText))] public partial string NewName { get; set; } = "";
    public string SaveText => Items.Any(i => i.Name.Equals(NewName.Trim(), StringComparison.OrdinalIgnoreCase)) ? "Replace" : "Save";
    public ModSetsDialog(AppServices s, MinecraftViewModel owner) { (_s, _owner) = (s, owner); Load(); }
    private void Load() { Items = [.. _s.ModSets.All(_owner.Target.GameDir).Select(x => new ModSetItem(x, ModSets.Plan(x, _owner.Installed), this))]; OnPropertyChanged(nameof(SaveText)); }

    [RelayCommand]
    private void Save()
    {
        var n = NewName.Trim();
        if (n.Length is 0 or > 60) return;
        _s.ModSets.Save(_owner.Target.GameDir, n, _owner.Installed);
        NewName = "";
        Load();
    }
    public void Use(ModSetItem i)
    {
        // Off before on, in case one file replaces another.
        if (_owner.SetEnabled([.. i.Plan.TurnOff.Select(m => m.FilePath)], false) && _owner.SetEnabled([.. i.Plan.TurnOn.Select(m => m.FilePath)], true)) _s.Toasts.Show($"Using {i.Name}", i.Missing, ToastKind.Success);
        Load();
    }
    public void Delete(ModSetItem i) { _s.ModSets.Remove(i.Set.Id); Load(); }
}

/// <summary>Mods, worlds, servers and logs of one Minecraft installation.</summary>
public sealed partial class MinecraftViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly Game _game;
    private readonly (PrismInstall Install, PrismInstance Instance)? _prism;
    private CancellationTokenSource _cts = new();
    private AppServices S => _shell.S;

    [ObservableProperty] public partial MinecraftTarget Target { get; private set; }
    public ModBrowserViewModel Browser { get; }
    public LogsViewModel Logs { get; }
    /// <summary>Plain Minecraft can hold several versions in one folder, so the user says which one to match.</summary>
    public bool ChooseVersion { get; }
    public static IReadOnlyList<string> Loaders { get; } = ["No mod loader", "Fabric", "Forge", "NeoForge", "Quilt"];
    [ObservableProperty] public partial string VersionInput { get; set; }
    [ObservableProperty] public partial string LoaderInput { get; set; }

    [ObservableProperty] public partial IReadOnlyList<ModItem> Mods { get; private set; } = [];
    [ObservableProperty] public partial string ModSearch { get; set; } = "";
    [ObservableProperty] public partial string ModSummary { get; private set; } = "";
    [ObservableProperty] public partial bool Loading { get; private set; } = true;
    [ObservableProperty] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial bool NoMods { get; private set; }
    [ObservableProperty] public partial int UpdateCount { get; private set; }
    [ObservableProperty] public partial string? UpdateSummary { get; private set; }
    [ObservableProperty] public partial UpdateBatch? LastBatch { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<WorldItem> Worlds { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ServerItem> Servers { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<PackItem> ResourcePacks { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<PackItem> ShaderPacks { get; private set; } = [];
    private bool _packs;
    private async Task LoadPacksAsync()
    {
        _packs = true;
        var t = Target;
        async Task<IReadOnlyList<PackItem>> Of(ContentKind k) => [.. (await Task.Run(() => Packs.Read(t.Folder(k)))).Select(p => new PackItem(p, k, this))];
        (ResourcePacks, ShaderPacks) = (await Of(ContentKind.ResourcePack), await Of(ContentKind.Shader));
        // Shaders carry no picture of their own, so ask the sites which project the file belongs to.
        var bare = ResourcePacks.Concat(ShaderPacks).Where(p => p.Icon is null && p.Pack.SizeBytes is not null).ToList();
        if (bare.Count == 0) return;
        try
        {
            var known = (await S.Mods.IdentifyAsync([.. bare.Select(p => p.Pack.FilePath)], _cts.Token)).Known;
            var icons = await S.Mods.IconsAsync(known.Select(k => (k.Current.Source, k.Current.ProjectId)), _cts.Token);
            foreach (var k in known) if (icons.TryGetValue((k.Current.Source, k.Current.ProjectId), out var u) && bare.FirstOrDefault(p => p.Pack.FilePath == k.Path) is { } item) item.Icon = u;
        }
        catch (OperationCanceledException) { }
    }
    public async Task RemovePackAsync(PackItem p)
    {
        if (Blocked() || !await S.Dialogs.ConfirmAsync($"Remove {p.Name}?", $"{p.Pack.FileName} goes to the Recycle Bin.", "Remove")) return;
        _shell.Actions.Try(() =>
        {
            Shell.MoveToRecycleBin(p.Pack.FilePath);
            if (Target.PrismIndex) PrismIndex.Remove(Path.GetDirectoryName(p.Pack.FilePath)!, p.Pack.FileName);
        }, $"{p.Name} was not removed");
        await LoadPacksAsync();
    }
    [RelayCommand] private void GetPacks(string kind) { (Browser.Kind, Browser.Search) = (kind, ""); TabRequested?.Invoke("GetMods"); }
    [RelayCommand] private void OpenPackFolder(string kind) => _shell.Actions.Try(() => { var d = Target.Folder(Enum.Parse<ContentKind>(kind)); Directory.CreateDirectory(d); Shell.OpenFolder(d); }, "The folder did not open");
    [ObservableProperty] public partial IReadOnlyList<ShotItem> Screenshots { get; private set; } = [];
    [ObservableProperty] public partial string? Problems { get; private set; }
    private List<ModItem> _mods = [];
    public string? LoaderNote => Target.LoaderId is null ? "This installation has no mod loader, so mods would not load. Resource packs still work. " + (_prism is not null ? "To add one, open the instance in Prism Launcher and choose Edit › Version › Install Loader." : "") : null;
    public string RollBackText => LastBatch is { } b ? $"Undo the update from {Format.Ago(b.AtUtc)}" : "";

    public MinecraftViewModel(ShellViewModel shell, Game g, MinecraftTarget t, (PrismInstall, PrismInstance)? prism)
    {
        (_shell, _game, Target, _prism) = (shell, g, t, prism);
        ChooseVersion = t.MinecraftVersion is null || g.PlatformId == "java";
        VersionInput = t.MinecraftVersion ?? "";
        LoaderInput = t.Loader is { } l && Loaders.Contains(l) ? l : Loaders[0];
        Browser = new ModBrowserViewModel(shell, () => Target, () => _mods.Select(m => m.Known).OfType<KnownFile>().ToList(), Blocked, ReloadAsync);
        Logs = new LogsViewModel(shell, t.GameDir);
        _ = ReloadAsync();
    }

    public void Cancel() { _cts.Cancel(); _ping?.Cancel(); }
    /// <summary>Back on this page after another one was opened from it.</summary>
    public void Resume() { if (_cts.IsCancellationRequested) _ = ReloadAsync(); }

    public async Task OpenProjectAsync(ModItem m)
    {
        if (m.Known is not { } k) return;
        await OpenProjectAsync(k.Current.Source, k.Current.ProjectId, ContentKind.Mod, Browser, $"The page of {m.Name} did not open");
    }
    private async Task OpenProjectAsync(ModSource source, string id, ContentKind kind, ModBrowserViewModel browser, string failed)
    {
        try
        {
            if ((await S.Mods.Get(source).ProjectsAsync([id], default)).FirstOrDefault() is not { } p) throw new ModException("The site no longer lists it.");
            _shell.Open(new ProjectViewModel(_shell, browser, browser.Item(p, kind)));
        }
        catch (Exception e) when (e is ModException || SafeIo.IsExpected(e)) { S.Toasts.Error(failed, e); }
    }

    private IReadOnlyList<string> _missing = [];
    [ObservableProperty] public partial string? MissingText { get; private set; }
    private async Task CheckMissingAsync(CancellationToken ct)
    {
        var (mods, loader) = (Installed, Target.Loader);
        _missing = loader is null || mods.Count == 0 ? [] : await Task.Run(() => ModCheck.Run(mods, loader, ct).Where(p => p.Kind == ModProblemKind.Missing).Select(p => p.Id).OfType<string>().ToList(), ct);
        var n = _missing.Count;
        MissingText = n == 0 ? null : n == 1 ? "A mod that others here need is missing." : $"{n} mods that others here need are missing.";
    }

    /// <summary>Adds every mod the installed ones say they need, and what those need in turn.</summary>
    [RelayCommand]
    private async Task AddMissing()
    {
        if (Blocked()) return;
        try
        {
            Busy = "Finding out what is needed…";
            await IdentifyAsync(_cts.Token);
            var plan = await S.Mods.PlanMissingAsync(Target, [.. _mods.Select(m => m.Known).OfType<KnownFile>()], [.. _mods.Select(m => m.Name)], S.Settings.Current.AllowBetaMods, _cts.Token, _missing);
            Busy = null;
            if (plan.Steps.Count == 0) { S.Toasts.Show("Nothing could be added by itself", plan.Problems.Count > 0 ? string.Join(" ", plan.Problems) : "What is missing was not found by name. Find problems shows the names, with a search for each.", ToastKind.Error); return; }
            if (!await S.Dialogs.ShowAsync(new InstallPlanDialog(plan, Target.Name, "Needed by a mod you have"))) return;
            var files = await S.Mods.InstallAsync(plan, Target, new Progress<string>(p => Busy = p), _cts.Token);
            S.Toasts.Show($"{Format.Count(files.Count, "mod")} added", null, ToastKind.Success);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is ModException || SafeIo.IsExpected(e)) { S.Toasts.Error("The missing mods were not added", e); }
        finally { Busy = null; }
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task CopyTo()
    {
        if (MidHunt()) return;
        var d = new InstanceCopyDialog(S, _game, Target, g => S.Library.Running.Any(r => r.Game.Id == g.Id));
        _ = d.LoadAsync();
        await S.Dialogs.ShowAsync(d);
    }

    // ---------- the modpack this instance came from ----------
    [ObservableProperty] public partial string? PackText { get; private set; }
    [ObservableProperty] public partial bool PackHasUpdate { get; private set; }
    private ModBrowserViewModel? _packBrowser;
    private async Task CheckPackAsync(CancellationToken ct)
    {
        if (PackText is not null || _prism?.Instance is not { ModpackSource: { } src, ModpackId: { } id } x) return;
        PackText = $"Made from {x.ModpackName ?? "a modpack"} {x.ModpackVersion}".TrimEnd();
        if (!S.Mods.Get(src).Available) return;
        try
        {
            var all = await S.Mods.Get(src).FilesAsync(id, ContentKind.Modpack, null, ct);
            if (all.FirstOrDefault(f => f.VersionId == x.ModpackVersionId) is not { } mine) return;
            // Packs keep separate lines for each Minecraft version, and only the same line is an update.
            if (all.FirstOrDefault(f => f.Channel <= mine.Channel && f.PublishedUtc > mine.PublishedUtc && f.GameVersions.Intersect(mine.GameVersions).Any()) is not { } f) return;
            PackText = $"{x.ModpackName ?? "The modpack"} {f.VersionName} is out. You have {mine.VersionName}.";
            PackHasUpdate = true;
        }
        catch (ModException e) { S.Log.Error("Modpack update check", e); }
    }
    [RelayCommand] private Task OpenPack() => _prism?.Instance is { ModpackSource: { } s, ModpackId: { } id }
        ? OpenProjectAsync(s, id, ContentKind.Modpack, _packBrowser ??= new ModBrowserViewModel(_shell, null, () => [], () => false, () => Task.CompletedTask), "The modpack's page did not open") : Task.CompletedTask;
    [RelayCommand] private void UpdatePack() { if (_prism is var (i, x)) _shell.Actions.Start(PrismService.Show(i, x.Id), "Prism Launcher"); }
    /// <summary>Asks the page to show another tab.</summary>
    public event Action<string>? TabRequested;
    public IReadOnlyList<MinecraftMod> Installed => [.. _mods.Select(m => m.Mod)];
    public IReadOnlyList<ModProblem> CheckMods() => ModCheck.Run(Installed, Target.Loader);

    [RelayCommand]
    private async Task FindProblems()
    {
        var d = new ModCheckDialog(this);
        _ = d.RunAsync();
        if (!await S.Dialogs.ShowAsync(d) ) return;
        if (d.AddAll) { await AddMissing(); return; }
        if (d.FindWhat is not { } what) return;
        (Browser.Kind, Browser.Search) = ("Mod", what);
        TabRequested?.Invoke("GetMods");
    }
    [RelayCommand] private void ShowMemory() => _shell.Open(new PackMemoryViewModel(_shell));
    [RelayCommand] private Task ShowSets() => MidHunt() ? Task.CompletedTask : S.Dialogs.ShowAsync(new ModSetsDialog(S, this));
    [RelayCommand] private void CopyList() => _shell.Actions.Try(() =>
    {
        if (MidHunt()) return;
        var on = _mods.Where(m => m.Mod.Enabled).Select(m => m.Mod.Version is { } v ? $"- {m.Name} {v}" : $"- {m.Name}").ToList();
        var head = $"{_game.Title} ({string.Join(" ", new[] { Target.Loader, Target.MinecraftVersion }.Where(x => x is not null))}), {Format.Count(on.Count, "mod")}";
        try { Clipboard.SetText(string.Join(Environment.NewLine, [head, .. on])); } catch (System.Runtime.InteropServices.COMException) { throw new IOException("Another app is using the clipboard. Try again."); }
        S.Toasts.Show("Mod list copied", "Paste it anywhere. Mods that are turned off are left out.", ToastKind.Success);
    }, "The list was not copied");

    private CancellationTokenSource? _ping;
    private DateTime _pinged;
    [RelayCommand]
    private async Task CheckServers()
    {
        _ping?.Cancel();
        _ping = new CancellationTokenSource();
        _pinged = DateTime.UtcNow;
        await Task.WhenAll(Servers.Select(s => s.CheckAsync(_ping.Token)));
    }
    private bool IsRunning => S.Library.Running.Any(r => r.Game.Id == _game.Id);
    public async Task OpenTabAsync(string tab)
    {
        if (tab == "Packs") await LoadPacksAsync();
        if (tab == "Logs") await Logs.RefreshAsync();
        if (tab == "Worlds" && DateTime.UtcNow - _pinged > TimeSpan.FromSeconds(30)) await CheckServers();
        if (tab == "GetMods") await Browser.StartAsync();
    }

    [RelayCommand]
    private async Task ApplyVersion()
    {
        var v = VersionInput.Trim();
        if (v.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(v, @"^[\w.\- ]{1,40}$")) { S.Toasts.Show("That is not a Minecraft version", "Use the form 1.21.1.", ToastKind.Error); return; }
        Target = Target with { MinecraftVersion = v.Length == 0 ? null : v, Loader = LoaderInput == Loaders[0] ? null : LoaderInput };
        OnPropertyChanged(nameof(LoaderNote));
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Loading = _mods.Count == 0;
        Problems = null;
        try
        {
            var d = await Task.Run(() => PrismService.ReadGameDir(Target.GameDir, ct), ct);
            var old = _mods.ToDictionary(m => m.Mod.FilePath, StringComparer.OrdinalIgnoreCase);
            _mods = [.. d.Mods.Select(m => { if (old.TryGetValue(m.FilePath, out var o)) { o.Mod = m; return o; } return new ModItem(m, this); })];
            FilterMods();
            RefreshHunt();
            Worlds = [.. d.Worlds.Select(w => new WorldItem(w, _prism is var (i, x) && PrismService.SupportsJoinWorld(i, x),
                () => _shell.Actions.PlayAsync(_game, PrismService.JoinWorld(_prism!.Value.Install, _prism.Value.Instance.Id, w.FolderName)), () => _shell.Actions.Try(() => Shell.OpenFolder(Path.Combine(Target.GameDir, "saves", w.FolderName)), "The folder did not open"), () => S.Dialogs.ShowAsync(new WorldBackupsDialog(S, Target.GameDir, w, () => IsRunning, () => _ = ReloadAsync()).Load()), () => _shell.Open(new WorldMapViewModel(_shell, Path.Combine(Target.GameDir, "saves", w.FolderName)))))];
            Servers = [.. d.Servers.Select(s => new ServerItem(s, _prism is not null && PrismService.IsValidServer(s.Address), () => _shell.Actions.PlayAsync(_game, PrismService.JoinServer(_prism!.Value.Install, _prism.Value.Instance.Id, s.Address))))];
            if (_packs) _ = LoadPacksAsync();
            if (_pinged != default) _ = CheckServers();
            Screenshots = [.. d.Screenshots.Select(f => new ShotItem(f, _shell, () => Screenshots = [.. Screenshots.Where(x => x.File != f)]))];
            LastBatch = await Task.Run(() => S.Mods.LastBatch(Target.GameDir), ct);
            OnPropertyChanged(nameof(RollBackText));
            Loading = false;
            var pack = CheckPackAsync(ct);
            await CheckMissingAsync(ct);
            if (_mods.Any(m => m.Known is null)) await IdentifyAsync(ct);
            await pack;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Problems = e.Message; }
        finally { if (!ct.IsCancellationRequested) Loading = false; }
    }

    partial void OnModSearchChanged(string value) => FilterMods();
    private void FilterMods()
    {
        Mods = [.. _mods.Where(m => m.Name.Contains(ModSearch.Trim(), StringComparison.OrdinalIgnoreCase) || m.FileName.Contains(ModSearch.Trim(), StringComparison.OrdinalIgnoreCase)).OrderByDescending(m => m.HasUpdate).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)];
        NoMods = _mods.Count == 0;
        UpdateCount = _mods.Count(m => m.HasUpdate);
        var off = _mods.Count(m => !m.Mod.Enabled);
        ModSummary = Format.Count(_mods.Count, "mod") + (off > 0 ? $", {off} turned off" : "") + (UpdateCount > 0 ? $", {Format.Count(UpdateCount, "update")} ready" : "");
    }

    private async Task IdentifyAsync(CancellationToken ct)
    {
        var inv = await S.Mods.IdentifyAsync([.. _mods.Where(m => m.Known is null).Select(m => m.Mod.FilePath)], ct);
        foreach (var k in inv.Known) if (_mods.FirstOrDefault(m => m.Mod.FilePath.Equals(k.Path, StringComparison.OrdinalIgnoreCase)) is { } m) m.Known = k;
        if (inv.Problems.Count > 0) Problems = string.Join(" ", inv.Problems);
        var bare = _mods.Where(m => m is { SiteIcon: null, Known: not null } && (m.Mod.Icon is null || m.Mod.WideIcon)).ToList();
        if (bare.Count == 0) return;
        var icons = await S.Mods.IconsAsync(bare.Select(m => (m.Known!.Current.Source, m.Known.Current.ProjectId)), ct);
        foreach (var m in bare) if (m.Known is { } k && icons.TryGetValue((k.Current.Source, k.Current.ProjectId), out var u)) m.SiteIcon = u;
    }

    [RelayCommand]
    private async Task CheckUpdates()
    {
        if (Target.MinecraftVersion is null) { S.Toasts.Show("Set the Minecraft version first", "SleekHub needs it to find updates that fit.", ToastKind.Error); return; }
        var ct = _cts.Token;
        Busy = "Checking for updates…";
        UpdateSummary = null;
        try
        {
            await IdentifyAsync(ct);
            var known = _mods.Select(m => m.Known).OfType<KnownFile>().ToList();
            var (updates, problems) = await S.Mods.FindUpdatesAsync(known, Target, S.Settings.Current.AllowBetaMods, ct);
            foreach (var m in _mods) m.Update = updates.FirstOrDefault(u => u.Path.Equals(m.Mod.FilePath, StringComparison.OrdinalIgnoreCase));
            FilterMods();
            var strange = _mods.Where(m => m.Known is null).Select(m => m.Mod.FilePath).ToList();
            var unknown = await Task.Run(() => strange.Count(f => !SleekHost.Is(f)), ct);
            UpdateSummary = (updates.Count == 0 ? problems.Count == 0 ? "All recognised mods are up to date." : "No updates found." : $"{Format.Count(updates.Count, "update")} for Minecraft {Target.MinecraftVersion}.")
                + (unknown > 0 ? $" {Format.Count(unknown, "file")} not recognised, so not checked{(S.Mods.Get(ModSource.CurseForge).Available ? "" : ". A CurseForge key in Settings may recognise more")}." : "");
            Problems = problems.Count > 0 ? string.Join(" ", problems) : null;
        }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problems = e.Message; }
        finally { Busy = null; }
    }

    [RelayCommand] private Task UpdateAll() => UpdateAsync([.. _mods.Where(m => m.HasUpdate)]);

    public async Task UpdateAsync(IReadOnlyList<ModItem> items)
    {
        if (Blocked() || items.Count == 0) return;
        var ups = items.Select(i => i.Update).OfType<ModUpdate>().ToList();
        if (!await S.Dialogs.ConfirmAsync(ups.Count == 1 ? $"Update {items[0].Name}?" : $"Update {ups.Count} mods?", "The current files are kept, so you can go back if something breaks.", "Update",
            items: [.. ups.Select(u => $"{u.Title}: {u.Current.VersionName} to {u.New.VersionName}{(u.New.Channel == ReleaseChannel.Release ? "" : $" ({u.New.Channel})")}")])) return;
        try
        {
            var r = await S.Mods.UpdateAsync(ups, Target, new Progress<string>(p => Busy = p), _cts.Token);
            foreach (var i in items) { i.Update = null; i.Known = null; }
            S.Toasts.Show(r.Failures.Count == 0 ? $"{Format.Count(r.Updated, "mod")} updated" : $"{r.Updated} updated, {r.Failures.Count} failed", r.Failures.Count > 0 ? string.Join(" ", r.Failures) : null, r.Failures.Count > 0 ? ToastKind.Error : ToastKind.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is ModException || SafeIo.IsExpected(e)) { S.Toasts.Error("The update stopped", e); }
        finally { Busy = null; }
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task RollBack()
    {
        if (LastBatch is not { } b || Blocked()) return;
        if (!await S.Dialogs.ConfirmAsync("Go back to the previous versions?", $"This puts back the files replaced {Format.Ago(b.AtUtc)}.", "Go back", items: [.. b.Files.Select(f => Path.GetFileName(f.OriginalPath))])) return;
        var bad = await Task.Run(() => S.Mods.RollBack(b));
        S.Toasts.Show(bad.Count == 0 ? "Previous versions are back" : "Some files could not be put back", bad.Count == 0 ? null : string.Join(" ", bad), bad.Count == 0 ? ToastKind.Success : ToastKind.Error);
        foreach (var m in _mods) { m.Update = null; m.Known = null; }
        await ReloadAsync();
    }

    private bool Blocked()
    {
        if (_hunt is not null) { S.Toasts.Show("Finish the search first", "SleekHub is looking for the bad mod and needs the mods to stay as they are. Answer, or stop and put them back.", ToastKind.Error); return true; }
        return StillRunning();
    }
    private bool StillRunning()
    {
        if (!IsRunning) return false;
        S.Toasts.Show($"Close {_game.Title} first", "Mod files cannot be changed while the game is using them.", ToastKind.Error);
        return true;
    }

    public void SetEnabled(ModItem m, bool on)
    {
        if (Blocked()) return;
        try { m.Mod = PrismService.SetModEnabled(m.Mod, on); m.Known = m.Known is { } k ? k with { Path = m.Mod.FilePath } : null; m.Update = m.Update is { } u ? u with { Path = m.Mod.FilePath } : null; FilterMods(); }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error($"{m.Name} was not changed", e); }
    }

    /// <summary>Turns several files on or off. Stops at the first that fails and says so.</summary>
    public bool SetEnabled(IReadOnlyList<string> files, bool on)
    {
        if (files.Count == 0) return true;
        if (Blocked()) return false;
        foreach (var f in files)
        {
            if (_mods.FirstOrDefault(x => x.Mod.FilePath.Equals(f, StringComparison.OrdinalIgnoreCase)) is not { } m) continue;
            SetEnabled(m, on);
            if (m.Mod.Enabled != on) return false; // the reason is already on screen
        }
        return true;
    }

    public async Task RemoveModAsync(ModItem m)
    {
        if (Blocked() || !await S.Dialogs.ConfirmAsync($"Remove {m.Name}?", $"{m.FileName} goes to the Recycle Bin.", "Remove")) return;
        _shell.Actions.Try(() =>
        {
            Shell.MoveToRecycleBin(m.Mod.FilePath);
            if (Target.PrismIndex) PrismIndex.Remove(Path.GetDirectoryName(m.Mod.FilePath)!, m.FileName);
        }, $"{m.Name} was not removed");
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task AddFile()
    {
        if (Blocked()) return;
        var d = new OpenFileDialog { Title = "Add mod files", Filter = "Minecraft mods|*.jar", Multiselect = true };
        if (d.ShowDialog() != true) return;
        _shell.Actions.Try(() =>
        {
            var dir = Target.Folder(ContentKind.Mod);
            Directory.CreateDirectory(dir);
            foreach (var f in d.FileNames) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: false);
        }, "Not every file was added");
        await ReloadAsync();
    }

    [RelayCommand] private void OpenModsFolder() => _shell.Actions.Try(() => { var d = Target.Folder(ContentKind.Mod); Directory.CreateDirectory(d); Shell.OpenFolder(d); }, "The folder did not open");
    [RelayCommand] private void OpenShotsFolder() => _shell.Actions.Try(() => { var d = Path.Combine(Target.GameDir, "screenshots"); Directory.CreateDirectory(d); Shell.OpenFolder(d); }, "The folder did not open");
    [RelayCommand] private Task Reload() => ReloadAsync();
}

public sealed partial class ModResult(ModProject p, ContentKind kind, bool installed, Func<ModResult, Task> install, Action<ModResult> open, Action<string> page, string verb) : ObservableObject
{
    public ContentKind Kind => kind;
    [RelayCommand] private void Open() => open(this);
    public ModProject Project => p;
    public string Title => p.Title;
    public string Summary => p.Summary;
    public string? Icon => p.IconUrl;
    public string Source => p.Source.ToString();
    public string Details => string.Join("  ·  ", new[] { p.Author is { Length: > 0 } a ? "by " + a : null, $"{Short(p.Downloads)} downloads", p.UpdatedUtc is { } u ? "updated " + Format.Ago(u) : null }.Where(s => s is not null));
    public string Verb => Installed ? "Installed" : verb;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Verb), nameof(CanInstall))] public partial bool Installed { get; set; } = installed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInstall))] public partial bool Working { get; set; }
    public bool CanInstall => !Installed && !Working;
    [RelayCommand] private Task Install() => install(this);
    [RelayCommand] private void OpenPage() => page(p.PageUrl);
    private static string Short(long n) => n >= 1_000_000 ? $"{n / 1e6:0.#}M" : n >= 1000 ? $"{n / 1e3:0.#}K" : n.ToString();
}

/// <summary>Searches Modrinth and CurseForge at once and installs into one instance, or fetches a modpack for Prism to import.</summary>
public sealed partial class ModBrowserViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly Func<MinecraftTarget>? _target;
    private readonly Func<IReadOnlyList<KnownFile>> _installed;
    private readonly Func<bool> _blocked;
    private readonly Func<Task> _done;
    private CancellationTokenSource? _cts;
    private bool _started;
    private AppServices S => _shell.S;
    private readonly Dictionary<ModSource, int> _offset = [];

    public bool PacksOnly => _target is null;
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial string SourceFilter { get; set; } = "Both";
    [ObservableProperty] public partial string Kind { get; set; }
    public static IReadOnlyList<string> Sorts { get; } = ["Best match", "Most downloaded", "Recently updated", "Newest"];
    [ObservableProperty] public partial string Sort { get; set; } = Sorts[0];
    private const string Any = "All subjects";
    public IReadOnlyList<string> Subjects => [Any, .. ModCategories.For(Enum.Parse<ContentKind>(Kind)).Select(c => c.Name)];
    [ObservableProperty] public partial string? Subject { get; set; } = Any;
    partial void OnSortChanged(string value) { if (_started) _ = SearchAsync(false, 0); }
    partial void OnSubjectChanged(string? value) { if (_started && value is not null && !_switching) _ = SearchAsync(false, 0); }
    private bool _switching;

    // For the page of a single project
    public AppServices Services => S;
    public MinecraftTarget? Target => _target?.Invoke();
    public string FitsText => Target is { } t ? string.Join(" ", new[] { t.Loader, t.MinecraftVersion is { } v ? "Minecraft " + v : null }.OfType<string>()) is { Length: > 0 } s ? s : "this installation" : "Prism Launcher";
    public KnownFile? InstalledFile(ModProject p) => _installed().FirstOrDefault(k => k.Current.Source == p.Source && k.Current.ProjectId == p.Id);
    public ModResult Item(ModProject p, ContentKind kind) => new(p, kind, InstalledFile(p) is not null, r => InstallAsync(r), r => _shell.Open(new ProjectViewModel(_shell, this, r)), OpenPage, PacksOnly ? "Get" : "Install");
    public ObservableCollection<ModResult> Results { get; } = [];
    [ObservableProperty] public partial bool Loading { get; private set; }
    [ObservableProperty] public partial string? Message { get; private set; }
    [ObservableProperty] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial bool CanLoadMore { get; private set; }
    [ObservableProperty] public partial string For { get; private set; } = "";
    public bool NeedsKey => !S.Mods.Get(ModSource.CurseForge).Available && SourceFilter != "Modrinth";

    /// <param name="target">Null to browse modpacks, which Prism Launcher then imports as a new instance.</param>
    public ModBrowserViewModel(ShellViewModel shell, Func<MinecraftTarget>? target, Func<IReadOnlyList<KnownFile>> installed, Func<bool> blocked, Func<Task> done)
    {
        (_shell, _target, _installed, _blocked, _done) = (shell, target, installed, blocked, done);
        Kind = target is null ? "Modpack" : target().LoaderId is null ? "ResourcePack" : "Mod";
    }

    public async Task StartAsync()
    {
        For = _target?.Invoke() is { } t ? $"Showing what fits {string.Join(" ", new[] { t.Loader, t.MinecraftVersion is { } v ? "Minecraft " + v : null }.Where(x => x is not null))}".Trim() : "";
        OnPropertyChanged(nameof(NeedsKey));
        if (_started) return;
        _started = true;
        await SearchAsync(false, 0);
    }

    partial void OnSearchChanged(string value) => _ = SearchAsync(false, 350);
    partial void OnSourceFilterChanged(string value) { OnPropertyChanged(nameof(NeedsKey)); _ = SearchAsync(false, 0); }
    partial void OnKindChanged(string value)
    {
        _switching = true;
        OnPropertyChanged(nameof(Subjects));
        Subject = Any;
        _switching = false;
        if (_started) _ = SearchAsync(false, 0);
    }
    [RelayCommand] private Task LoadMore() => SearchAsync(true, 0);
    [RelayCommand] private Task Retry() => SearchAsync(false, 0);
    [RelayCommand] private void AddKey() => _shell.Navigate<SettingsViewModel>("Settings", s => s.Tab = "Minecraft");

    private async Task SearchAsync(bool more, int delay)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            if (delay > 0) await Task.Delay(delay, cts.Token);
            Loading = true;
            Message = null;
            if (!more) { _offset.Clear(); Results.Clear(); }
            var kind = Enum.Parse<ContentKind>(Kind);
            var target = _target?.Invoke();
            if (kind == ContentKind.Mod && target?.LoaderId is null) { Message = "Mods need a mod loader such as Fabric or Forge, and this installation has none."; CanLoadMore = false; return; }
            var sources = new[] { ModSource.Modrinth, ModSource.CurseForge }.Where(s => (SourceFilter == "Both" || SourceFilter == s.ToString()) && S.Mods.Get(s).Available).ToList();
            if (sources.Count == 0) { CanLoadMore = false; return; }
            var subject = ModCategories.For(kind).FirstOrDefault(c => c.Name == Subject);
            var sort = (ModSort)Math.Max(0, Sorts.ToList().IndexOf(Sort));
            var problems = new List<string>();
            var lists = await Task.WhenAll(sources.Select(async s =>
            {
                try { return await S.Mods.Get(s).SearchAsync(Search.Trim(), kind, target, _offset.GetValueOrDefault(s), cts.Token, sort, subject); }
                catch (ModException e) { lock (problems) problems.Add(e.Message); return []; }
            }));
            cts.Token.ThrowIfCancellationRequested();
            for (var i = 0; i < sources.Count; i++) _offset[sources[i]] = _offset.GetValueOrDefault(sources[i]) + lists[i].Count;
            // Take turns between the two sites so neither one buries the other.
            var seen = Results.Select(r => (r.Project.Source, r.Project.Id)).ToHashSet();
            for (var i = 0; i < lists.Max(l => l.Count); i++)
                foreach (var l in lists)
                    if (i < l.Count && seen.Add((l[i].Source, l[i].Id)))
                        Results.Add(Item(l[i], kind));
            CanLoadMore = lists.Any(l => l.Count >= 20);
            Message = problems.Count > 0 ? string.Join(" ", problems) : Results.Count == 0 ? "Nothing found that fits." : null;
        }
        catch (OperationCanceledException) { }
        finally { if (_cts == cts) Loading = false; }
    }

    private void OpenPage(string url) => _shell.Actions.Try(() => GameLauncher.OpenUri(url), "The page did not open");

    /// <param name="pick">One particular version. Without it, the newest that fits.</param>
    public async Task InstallAsync(ModResult r, ModFile? pick = null)
    {
        if (r.Working) return;
        if (PacksOnly) { await GetPackAsync(r, pick); return; }
        if (_blocked()) return; // says why itself
        r.Working = true;
        try
        {
            var t = _target!();
            var kind = r.Kind;
            if (pick is not null && InstalledFile(r.Project) is { } old)
            {
                if (!await S.Dialogs.ConfirmAsync($"Switch {r.Title} to {pick.VersionName}?", $"You have {old.Current.VersionName}. That file is kept, so you can go back from the Mods tab.", "Switch")) return;
                var done = await S.Mods.UpdateAsync([new ModUpdate(old.Path, r.Title, old.Current, pick)], t, new Progress<string>(p => Busy = p), default);
                if (done.Failures.Count > 0) S.Toasts.Show($"{r.Title} was not changed", string.Join(" ", done.Failures), ToastKind.Error);
                else S.Toasts.Show($"{r.Title} is now {pick.VersionName}", null, ToastKind.Success);
                await _done();
                return;
            }
            Busy = $"Checking what {r.Title} needs…";
            var plan = await S.Mods.PlanAsync(r.Project, kind, t, _installed(), S.Settings.Current.AllowBetaMods, default, pick);
            Busy = null;
            if (!await S.Dialogs.ShowAsync(new InstallPlanDialog(plan, t.Name))) return;
            var files = await S.Mods.InstallAsync(plan, t, new Progress<string>(p => Busy = p), default);
            r.Installed = true;
            S.Toasts.Show($"{r.Title} installed", files.Count > 1 ? $"With {files.Count - 1} more it needs." : null, ToastKind.Success);
            await _done();
        }
        catch (Exception e) when (e is ModException || SafeIo.IsExpected(e)) { S.Toasts.Error($"{r.Title} was not installed", e); }
        finally { r.Working = false; Busy = null; }
    }

    private async Task GetPackAsync(ModResult r, ModFile? pick)
    {
        if (S.Prism.FindInstalls().FirstOrDefault(i => i.Flavor == PrismFlavor.Prism) is not { } prism) { S.Toasts.Show("Prism Launcher was not found", "Install it, or choose its location in Settings.", ToastKind.Error); return; }
        r.Working = true;
        try
        {
            Busy = $"Looking up {r.Title}…";
            var files = pick is not null ? [] : await S.Mods.Get(r.Project.Source).FilesAsync(r.Project.Id, ContentKind.Modpack, null, default);
            var f = pick ?? files.FirstOrDefault(x => x.Channel == ReleaseChannel.Release) ?? files.FirstOrDefault() ?? throw new ModException("It has no files to download.");
            if (f.Url is null) { OpenPage(r.Project.PageUrl); S.Toasts.Show("Download it from its page", "Its author does not allow other apps to download it. Drop the file onto Prism Launcher afterwards."); return; }
            if (!await S.Dialogs.ConfirmAsync($"Get {r.Title}?", $"SleekHub downloads {f.VersionName} ({Format.Bytes(f.Size)}) and hands it to Prism Launcher, which asks for a name and then installs Minecraft and the pack's mods.", "Download")) return;
            Busy = $"Downloading {r.Title}…";
            var path = await S.Mods.DownloadModpackAsync(f, Path.Combine(S.DataDir, "modpacks"), default);
            _shell.Actions.Start(PrismService.Import(prism, path), "Prism Launcher");
            S.Toasts.Show("Finish in Prism Launcher", "The new instance appears here by itself once it is created.", ToastKind.Success);
        }
        catch (Exception e) when (e is ModException || SafeIo.IsExpected(e)) { S.Toasts.Error($"{r.Title} was not downloaded", e); }
        finally { r.Working = false; Busy = null; }
    }
}

/// <summary>Reads game logs and points out known causes of crashes. Account tokens are hidden before anything is shown or copied.</summary>
public sealed partial class LogsViewModel(ShellViewModel shell, string gameDir) : ObservableObject
{
    private ParsedLog? _log;
    [ObservableProperty] public partial IReadOnlyList<LogFileInfo> Files { get; private set; } = [];
    [ObservableProperty] public partial LogFileInfo? File { get; set; }
    [ObservableProperty] public partial string Level { get; set; } = "All";
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<LogLine> Lines { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LogFinding> Findings { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial bool None { get; private set; }
    [ObservableProperty] public partial bool Loading { get; private set; }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var keep = File?.Path;
        var files = await Task.Run(() => GameLogs.List(gameDir));
        None = files.Count == 0;
        Files = files;
        var next = files.FirstOrDefault(f => f.Path == keep) ?? files.FirstOrDefault();
        if (next == File) await LoadAsync(); else File = next;
    }

    partial void OnFileChanged(LogFileInfo? value) => _ = LoadAsync();
    partial void OnLevelChanged(string value) => Filter();
    partial void OnSearchChanged(string value) => Filter();

    private async Task LoadAsync()
    {
        if (File is not { } f) { _log = null; Lines = []; Findings = []; Summary = ""; return; }
        Loading = true;
        try
        {
            var log = await Task.Run(() => GameLogs.Read(f.Path));
            if (File != f) return;
            _log = log;
            Findings = log.Findings;
            Summary = $"{Format.Count(log.Errors, "error line")}, {Format.Count(log.Warnings, "warning")}" + (log.Truncated ? ". Only the end of this large file is shown" : "");
            Filter();
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { _log = null; Lines = []; Findings = []; Summary = "This file could not be read: " + e.Message; }
        finally { Loading = false; }
    }

    private void Filter()
    {
        if (_log is null) return;
        var q = Search.Trim();
        Lines = [.. _log.Lines.Where(l => (Level == "All" || (Level == "Errors" ? l.Level == LogLevel.Error : l.Level != LogLevel.Info)) && (q.Length == 0 || l.Text.Contains(q, StringComparison.OrdinalIgnoreCase)))];
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"([\\/]Users[\\/])[^\\/\r\n]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex UserFolder();

    [RelayCommand]
    private void Copy()
    {
        if (_log is null) return;
        try { Clipboard.SetText(UserFolder().Replace(string.Join(Environment.NewLine, Lines.Select(l => l.Text)), "$1[user]")); shell.S.Toasts.Show("Log copied", "Account tokens and user names in paths are hidden.", ToastKind.Success); }
        catch (System.Runtime.InteropServices.COMException e) { shell.S.Toasts.Error("The clipboard is busy", e); }
    }
    [RelayCommand] private void ShowFile() { if (File is { } f) shell.Actions.Try(() => Shell.ShowInExplorer(f.Path), "The folder did not open"); }
}
