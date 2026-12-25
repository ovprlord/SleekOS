using System.Collections.ObjectModel;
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

/// <summary>Shows an amount of memory in GB.</summary>
public sealed class GbText : System.Windows.Data.IValueConverter
{
    public static GbText Is { get; } = new();
    public object Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) => v is int mb ? PackMemory.Gb(mb) : "";
    public object ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
}

// ---------- skins ----------

public sealed partial class SkinItem(Skin s, SkinsViewModel owner) : ObservableObject
{
    public Skin Skin => s;
    public string Path => s.Path;
    public string Name => s.Name;
    [ObservableProperty] public partial bool Renaming { get; set; }
    [ObservableProperty] public partial string NewName { get; set; } = s.Name;
    [RelayCommand] private void Rename() => Renaming = !Renaming;
    [RelayCommand] private void SaveName() => owner.Rename(this);
    [RelayCommand] private Task Wear() => owner.WearAsync(this);
    [RelayCommand] private void Show() => owner.Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(s.Path), "The folder did not open");
    [RelayCommand] private Task Remove() => owner.RemoveAsync(this);
}
public sealed partial class SkinsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Skins";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<SkinItem> Items { get; private set; } = [];
    [ObservableProperty] public partial string Player { get; set; } = "";
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial bool Empty { get; private set; }
    public override void Enter() => Load();
    private void Load() { Items = [.. S.Skins.All().Select(x => new SkinItem(x, this))]; Empty = Items.Count == 0; }

    [RelayCommand]
    private void Add()
    {
        var d = new OpenFileDialog { Title = "Add skins", Filter = "Skins|*.png", Multiselect = true };
        if (d.ShowDialog() != true) return;
        foreach (var f in d.FileNames)
            try { S.Skins.Add(System.IO.Path.GetFileNameWithoutExtension(f), File.ReadAllBytes(f)); }
            catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { S.Toasts.Error($"{System.IO.Path.GetFileName(f)} was not added", e); }
        Load();
    }
    [RelayCommand]
    private async Task Get()
    {
        if (Busy || Player.Trim().Length == 0) return;
        (Busy, Problem) = (true, null);
        try { var (name, png) = await Skins.OfPlayerAsync(S.Http, Player, default); S.Skins.Add(name, png); Player = ""; Load(); }
        catch (ModException e) { Problem = e.Message; }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Problem = e.Message; }
        finally { Busy = false; }
    }
    public void Rename(SkinItem i) { Shell.Actions.Try(() => S.Skins.Rename(i.Skin, i.NewName), "The skin was not renamed"); Load(); }
    public async Task WearAsync(SkinItem i)
    {
        if (!await S.Dialogs.ConfirmAsync($"Wear {i.Name}", "SleekHub never asks for your Minecraft account, so the last step happens on Minecraft's own page.", "Open both",
            items: ["Your browser opens Minecraft's skin page. Sign in there if it asks", "A folder opens with the skin selected", "Drag the file onto the page, or press Select a file and choose it, then save"], note: "In Prism Launcher you can also do this under Accounts › Manage Accounts › Manage Skins.")) return;
        Shell.Actions.Try(() => GameLauncher.OpenUri("https://www.minecraft.net/en-us/msaprofile/mygames/editskin"), "The page did not open");
        Shell.Actions.Try(() => Platform.Shell.ShowInExplorer(i.Path), "The folder did not open");
    }
    public async Task RemoveAsync(SkinItem i)
    {
        if (!await S.Dialogs.ConfirmAsync($"Delete {i.Name}?", "The file goes to the Recycle Bin.", "Delete", true)) return;
        Shell.Actions.Try(() => Platform.Shell.MoveToRecycleBin(i.Path), "The skin was not deleted");
        Load();
    }
}

// ---------- world map ----------

public sealed record MapWorld(string Name, string Pack, string Dir) { public string Label => $"{Name}  ({Pack})"; }
public sealed partial class WorldMapViewModel(ShellViewModel shell, string? start = null) : PageViewModel(shell)
{
    public override string Title => "World map";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<MapWorld> Worlds { get; private set; } = [];
    [ObservableProperty] public partial MapWorld? World { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> Dimensions { get; private set; } = [];
    [ObservableProperty] public partial string? Dimension { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMap))] public partial WorldMap? Map { get; private set; }
    public bool HasMap => Map is not null;
    [ObservableProperty] public partial string? Nothing { get; private set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    public override void Enter() { if (Worlds.Count == 0) _ = LoadAsync(); }

    private async Task LoadAsync()
    {
        var games = S.Library.Games.Where(g => g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism or GamePlatform.Minecraft }).ToList();
        var l = await Task.Run(() => games.Select(g => (g.Title, Target: S.Minecraft.Resolve(g))).Where(x => x.Target is not null).SelectMany(x => PrismService.ReadGameDir(x.Target!.GameDir, default).Worlds.Select(w => (w.LastPlayedUtc, W: new MapWorld(w.Name, x.Title, System.IO.Path.Combine(x.Target.GameDir, "saves", w.FolderName)))))
            .Concat(S.Servers.All().Select(s => (LastPlayedUtc: (DateTime?)s.CreatedUtc, W: new MapWorld("World", s.Name + ", server", S.Servers.WorldDir(s)))).Where(x => File.Exists(System.IO.Path.Combine(x.W.Dir, "level.dat"))))
            .DistinctBy(x => x.W.Dir, StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.LastPlayedUtc ?? DateTime.MinValue).Select(x => x.W).ToList());
        Worlds = l;
        if (l.Count == 0) { Nothing = "No Minecraft worlds were found."; return; }
        World = l.FirstOrDefault(w => start is not null && System.IO.Path.GetFullPath(w.Dir).Equals(System.IO.Path.GetFullPath(start), StringComparison.OrdinalIgnoreCase)) ?? l[0];
    }
    partial void OnWorldChanged(MapWorld? value)
    {
        if (value is null) return;
        var d = WorldMap.Dimensions(value.Dir);
        Dimension = null;
        Dimensions = d;
        (Map, Summary) = (null, "");
        Nothing = d.Count == 0 ? "This world has no saved land that SleekHub can read. Worlds from the Bedrock edition use another format." : null;
        if (d.Count > 0) Dimension = d[0];
    }
    partial void OnDimensionChanged(string? value)
    {
        if (value is null || World is not { } w) return;
        try { Map = WorldMap.Open(w.Dir, value); }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Nothing = "This world could not be opened. " + e.Message; return; }
        Summary = $"{Format.Count(Map.Regions.Count, "area")} of 512 × 512 blocks. Drag to move, scroll to zoom.";
    }
    /// <summary>Picks up what was built since the map was opened.</summary>
    [RelayCommand] private void Refresh() { var d = Dimension; Dimension = null; Dimension = d; }

    /// <summary>Filled in by the map on screen.</summary>
    public Func<System.Windows.Media.Imaging.BitmapSource?>? Picture { get; set; }
    [RelayCommand]
    private void SavePicture()
    {
        if (Picture?.Invoke() is not { } p) return;
        var d = new SaveFileDialog { Title = "Save this view", Filter = "Picture|*.png", FileName = string.Concat($"{World?.Name} map".Split(System.IO.Path.GetInvalidFileNameChars())) + ".png" };
        if (d.ShowDialog() != true) return;
        Shell.Actions.Try(() =>
        {
            var e = new System.Windows.Media.Imaging.PngBitmapEncoder();
            e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(p));
            using (var f = File.Create(d.FileName)) e.Save(f);
            S.Toasts.Show("Picture saved", null, ToastKind.Success, "Open", () => Shell.Actions.Try(() => Platform.Shell.OpenPicture(d.FileName), "The picture did not open"));
        }, "The picture was not saved");
    }
}

// ---------- servers ----------

public sealed partial class ServerCard(ServerInfo s, ServersViewModel owner) : ObservableObject
{
    public ServerInfo Info => s;
    public string Name => s.Name;
    public string Details => $"{s.Version}  ·  {PackMemory.Gb(s.MemoryMb)}";
    public ServerState State => owner.Runs.Get(s.Id)?.State ?? ServerState.Stopped;
    public string StateText => State switch { ServerState.Running => owner.Runs.Get(s.Id)!.Players.Count is > 0 and var n ? $"Running, {Format.Count(n, "player")}" : "Running, nobody on it", ServerState.Starting => "Starting", ServerState.Stopping => "Stopping", _ => _orphan ? "Still running from before" : "Stopped" };
    public bool Off => State == ServerState.Stopped && !_orphan;
    private readonly bool _orphan = IsOrphan(s);
    private static bool IsOrphan(ServerInfo s) { using var p = ServerRun.Orphan(s); return p is not null; }
    public void Update() => OnPropertyChanged(string.Empty);
    [RelayCommand] private void Open() => owner.Shell.Open(new ServerViewModel(owner.Shell, s));
    [RelayCommand] private void Start() { var vm = new ServerViewModel(owner.Shell, s); owner.Shell.Open(vm); vm.StartCommand.Execute(null); }
}
public sealed partial class ServersViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Server maker";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    public ServerRuns Runs => S.ServerRuns;
    [ObservableProperty] public partial IReadOnlyList<ServerCard> Items { get; private set; } = [];
    [ObservableProperty] public partial bool Empty { get; private set; }
    public override void Enter() { Runs.Changed += Queue; Items = [.. S.Servers.All().Select(s => new ServerCard(s, this))]; Empty = Items.Count == 0; }
    public override void Leave() => Runs.Changed -= Queue;
    private void Queue() => OnUi(() => { foreach (var i in Items) i.Update(); });
    [RelayCommand]
    private async Task New()
    {
        var d = new NewServerDialog(S);
        _ = d.LoadAsync();
        if (await S.Dialogs.ShowAsync(d) && d.Made is { } s) Shell.Open(new ServerViewModel(Shell, s));
    }
}

public sealed record ServerSource(string Name, PrismInstance? Pack);
public sealed record WorldSource(string Name, string? Dir);
public sealed partial class ServerMod(string file, string name, string? why) : ObservableObject
{
    public string File => file;
    public string Name => name;
    [ObservableProperty] public partial string? Why { get; set; } = why;
    [ObservableProperty] public partial bool Selected { get; set; } = why is null;
}
public sealed partial class NewServerDialog(AppServices s) : DialogBase
{
    public override string Title => "New server";
    public override double Width => 620;
    public override bool CanDismiss => Busy is null;
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ServerSource> Sources { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Plain), nameof(Modded))] public partial ServerSource? Source { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> Versions { get; private set; } = [];
    [ObservableProperty] public partial string? Version { get; set; }
    [ObservableProperty] public partial IReadOnlyList<WorldSource> Worlds { get; private set; } = [new("A new world", null)];
    [ObservableProperty] public partial WorldSource? World { get; set; }
    public IReadOnlyList<int> Memories { get; } = [2048, 3072, 4096, 6144, 8192, 10240, 12288, 16384];
    [ObservableProperty] public partial int Memory { get; set; } = 4096;
    public IReadOnlyList<string> Difficulties { get; } = ["Peaceful", "Easy", "Normal", "Hard"];
    [ObservableProperty] public partial string Difficulty { get; set; } = "Normal";
    [ObservableProperty] public partial bool Whitelist { get; set; }
    [ObservableProperty] public partial bool Eula { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Ready), nameof(CanDismiss))] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<ServerMod> Mods { get; private set; } = [];
    [ObservableProperty] public partial string? ModText { get; private set; }
    [ObservableProperty] public partial bool ShowMods { get; set; }
    public bool Plain => Source?.Pack is null;
    public bool Modded => Source?.Pack?.Loader is not null;
    public bool Ready => Busy is null;
    public ServerInfo? Made { get; private set; }
    private CancellationTokenSource _cts = new();
    private CancellationTokenSource _look = new();
    private Task _looking = Task.CompletedTask;

    public async Task LoadAsync()
    {
        World = Worlds[0];
        var packs = await Task.Run(() => s.Prism.FindInstalls().SelectMany(PrismService.ReadInstances).Where(x => x.MinecraftVersion is not null).OrderByDescending(x => x.LastLaunchUtc ?? DateTime.MinValue).ToList());
        Sources = [.. packs.Select(x => new ServerSource($"{x.Name}  ({x.VersionLabel})", x)), new("Plain Minecraft, no mods", null)];
        Source = Sources[0];
        try { Versions = await new PrismCreate(s.Http).VersionsAsync(_cts.Token); Version ??= Versions.FirstOrDefault(); }
        catch (ModException e) { if (Plain) Problem = e.Message; }
        catch (OperationCanceledException) { }
    }

    partial void OnSourceChanged(ServerSource? value)
    {
        _look.Cancel();
        _look = new();
        (Mods, ModText) = ([], null);
        var old = Sources.Select(x => x.Pack?.Name + " server").ToHashSet();
        if (Name.Length == 0 || old.Contains(Name) || Name == "My server") Name = value?.Pack is { } n ? n.Name + " server" : "My server";
        Worlds = [new("A new world", null)];
        World = Worlds[0];
        if (value?.Pack is not { } x) { Memory = 3072; return; }
        _looking = LookAsync(x, _look.Token);
    }

    private async Task LookAsync(PrismInstance x, CancellationToken ct)
    {
        try
        {
            var d = await Task.Run(() => PrismService.ReadGameDir(x.GameDir, ct), ct);
            Worlds = [new("A new world", null), .. d.Worlds.Select(w => new WorldSource($"A copy of {w.Name}", System.IO.Path.Combine(x.GameDir, "saves", w.FolderName)))];
            World = Worlds[0];
            var mods = d.Mods.Where(m => m.Enabled && m.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).ToList();
            var ram = (long)(s.Monitor.Info?.RamTotal ?? 16UL << 30);
            // The server sees none of the pictures, so it gets by with a step less than the game itself.
            var want = PackMemory.Advise(mods.Count, null, false, ram).SuggestedMb * 3 / 4;
            Memory = Memories.LastOrDefault(m => m <= Math.Max(2048, want));
            if (x.Loader is null || mods.Count == 0) return;
            ModText = $"Looking at {Format.Count(mods.Count, "mod")}…";
            Mods = [.. mods.Select(m => new ServerMod(m.FilePath, m.Name, null))];
            IReadOnlyList<KnownFile> known = [];
            string? trouble = null;
            var files = mods.Select(m => m.FilePath).ToList();
            var inv = await s.Mods.IdentifyAsync(files, ct);
            known = inv.Known;
            if (inv.Problems.Count > 0) trouble = " Modrinth could not be asked about the others, so some may not belong on a server.";
            IReadOnlyDictionary<string, string> off;
            try { off = await Task.Run(() => s.Servers.ClientOnlyAsync(known, files, ct), ct); }
            catch (ModException) { off = await Task.Run(() => files.Where(ServerStore.SaysClientOnly).ToDictionary(f => f, _ => "Made for players only"), ct); trouble = " Modrinth could not be asked about the others, so some may not belong on a server."; }
            ct.ThrowIfCancellationRequested();
            foreach (var m in Mods) if (off.TryGetValue(m.File, out var why)) (m.Why, m.Selected) = (why, false);
            Mods = [.. Mods.OrderBy(m => m.Selected).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)];
            var n = Mods.Count(m => m.Selected);
            ModText = $"{Format.Count(n, "mod")} will be copied." + (off.Count > 0 ? $" {off.Count} {(off.Count == 1 ? "is" : "are")} for players only and stay{(off.Count == 1 ? "s" : "")} out." : "") + trouble;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (SafeIo.IsExpected(e)) { ModText = e.Message; }
    }

    [RelayCommand] private void ReadEula() { try { GameLauncher.OpenUri("https://aka.ms/MinecraftEULA"); } catch (LaunchException e) { Problem = e.Message; } }
    [RelayCommand] private void Stop() => _cts.Cancel();

    [RelayCommand]
    private async Task Create()
    {
        if (Busy is not null) return;
        Problem = null;
        if (!Eula) { Problem = "Minecraft's licence has to be accepted before a server may run."; return; }
        var x = Source?.Pack;
        var version = x?.MinecraftVersion ?? Version;
        if (version is null) { Problem = "Choose a Minecraft version."; return; }
        if (x?.Loader is not null && x.LoaderVersion is null) { Problem = "Prism does not say which loader version this pack uses. Open the pack in Prism once and try again."; return; }
        _cts = new();
        Busy = "Getting ready";
        try
        {
            await _looking.WaitAsync(_cts.Token); // Stop also ends the wait for the list of mods
            var used = s.Servers.All().Select(s.Servers.Port).ToHashSet();
            var port = 25565;
            while (used.Contains(port)) port++;
            var progress = new Progress<string>(p => { if (Busy is not null) Busy = p; });
            var plan = new ServerPlan
            {
                Name = Name, Minecraft = version, Loader = x?.Loader, LoaderVersion = x?.LoaderVersion, MemoryMb = Memory, Port = port, Difficulty = Difficulty.ToLowerInvariant(), Whitelist = Whitelist, AcceptedEula = Eula,
                FromGameDir = x?.GameDir, Mods = [.. Mods.Where(m => m.Selected).Select(m => m.File)], World = World?.Dir,
            };
            Made = await Task.Run(() => s.Servers.CreateAsync(plan, s.Javas(), progress, _cts.Token));
            Busy = null;
            Finish(true);
        }
        catch (OperationCanceledException) { Problem = "Stopped. Nothing was left behind."; }
        catch (ModException e) { s.Log.Error("New server", e); Problem = e.Message; }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is System.ComponentModel.Win32Exception) { s.Log.Error("New server", e); Problem = "The server was not made. " + e.Message; }
        finally { Busy = null; }
    }
}

public sealed record BackupRow(string Name, string Details, IRelayCommand Restore, IRelayCommand Delete);
public sealed partial class ServerViewModel : PageViewModel
{
    public override string Title => Info.Name;
    public override string Section { get; }
    public ServerInfo Info { get; private set; }
    public string Version => Info.Version;
    public ObservableCollection<string> Lines { get; } = [];
    [ObservableProperty] public partial ServerState State { get; private set; }
    [ObservableProperty] public partial string StateText { get; private set; } = "Stopped";
    [ObservableProperty] public partial IReadOnlyList<string> Players { get; private set; } = [];
    [ObservableProperty] public partial string? Trouble { get; private set; }
    [ObservableProperty] public partial bool Orphaned { get; private set; }
    [ObservableProperty] public partial string Command { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<BackupRow> Backups { get; private set; } = [];
    [ObservableProperty] public partial string? Busy { get; private set; }
    [ObservableProperty] public partial string Address { get; private set; } = "";
    public bool Off => State == ServerState.Stopped;
    public bool On => !Off;
    public bool Up => State == ServerState.Running;

    public IReadOnlyList<int> Memories { get; } = [2048, 3072, 4096, 6144, 8192, 10240, 12288, 16384];
    [ObservableProperty] public partial int Memory { get; set; }
    [ObservableProperty] public partial string Port { get; set; } = "";
    [ObservableProperty] public partial string MaxPlayers { get; set; } = "";
    [ObservableProperty] public partial bool Whitelist { get; set; }
    [ObservableProperty] public partial string? SaveNote { get; private set; }
    private ServerRun? _run;
    private bool _filling;

    public ServerViewModel(ShellViewModel shell, ServerInfo s) : base(shell) { Section = shell.Page?.Section ?? "Tools"; Info = s; }

    public override void Enter()
    {
        S.ServerRuns.Changed += Queue;
        Fill();
        Attach();
        Refresh();
        LoadBackups();
        _ = Task.Run(ServerStore.LanAddress).ContinueWith(t => OnUi(() => { _lan = t.Result; ShowAddress(); }), TaskScheduler.Default);
    }
    public override void Leave() { S.ServerRuns.Changed -= Queue; Detach(); }
    public override void Rest() => Leave();
    public override void Wake() => Enter();
    private string? _lan;
    private void ShowAddress() { var p = S.Servers.Port(Info); var tail = p == 25565 ? "" : $":{p}"; Address = _lan is null ? "localhost" + tail : _lan + tail; }

    private void Fill()
    {
        _filling = true;
        Memory = Info.MemoryMb;
        Port = S.Servers.Port(Info).ToString();
        MaxPlayers = S.Servers.Property(Info, "max-players") ?? "20";
        Whitelist = S.Servers.Property(Info, "white-list") == "true";
        SaveNote = null;
        _filling = false;
    }

    // ---------- the console ----------
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _new = new();
    private bool _queued;
    private void Attach()
    {
        Detach();
        if ((_run = S.ServerRuns.Get(Info.Id)) is not { } r) return;
        r.Line += OnLine;
        Lines.Clear();
        _new.Clear();
        foreach (var l in r.Lines) Lines.Add(l);
    }
    private void Detach() { if (_run is { } r) r.Line -= OnLine; _run = null; }
    /// <summary>A starting server writes hundreds of lines a second, so they are added in batches.</summary>
    private void OnLine(string l)
    {
        _new.Enqueue(l);
        if (Interlocked.Exchange(ref _queued, true)) return;
        _ = Task.Delay(150).ContinueWith(_ => OnUi(() =>
        {
            Interlocked.Exchange(ref _queued, false);
            while (_new.TryDequeue(out var x)) Lines.Add(x);
            while (Lines.Count > ServerRun.KeepLines) Lines.RemoveAt(0);
        }), TaskScheduler.Default);
    }

    private void Queue() => OnUi(Refresh);
    private void Refresh()
    {
        if (_run is null && S.ServerRuns.Get(Info.Id) is not null) Attach();
        var r = _run;
        State = r?.State ?? ServerState.Stopped;
        Players = r?.Players ?? [];
        Trouble = r?.Trouble ?? (r is { State: ServerState.Stopped, ExitCode: not (0 or null) } ? $"The server stopped by itself (code {r.ExitCode}). The last lines of the console usually say why." : null);
        using var o = Off ? ServerRun.Orphan(S.Servers.All().FirstOrDefault(x => x.Id == Info.Id) ?? Info) : null;
        Orphaned = o is not null;
        StateText = Orphaned ? "Still running from before" : State switch { ServerState.Running => $"Running since {r!.StartedUtc.ToLocalTime():HH:mm}", ServerState.Starting => "Starting. The first time takes a few minutes", ServerState.Stopping => "Saving and stopping", _ => "Stopped" };
        OnPropertyChanged(nameof(Off)); OnPropertyChanged(nameof(On)); OnPropertyChanged(nameof(Up));
    }

    [RelayCommand]
    private void Start()
    {
        if (On || Orphaned || Busy is not null) return;
        try { S.ServerRuns.Start(Info); Attach(); Refresh(); }
        catch (ModException e) { S.Toasts.Error("The server did not start", e); }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is System.ComponentModel.Win32Exception) { S.Log.Error("Starting a server", e); S.Toasts.Error("The server did not start", e); }
    }
    [RelayCommand]
    private async Task Stop()
    {
        if (_run is not { } r) return;
        if (r.Players.Count > 0 && !await S.Dialogs.ConfirmAsync("Stop the server?", $"{string.Join(", ", r.Players)} {(r.Players.Count == 1 ? "is" : "are")} still playing. The world is saved first.", "Stop")) return;
        if (await r.StopAsync(TimeSpan.FromSeconds(60))) return;
        if (await S.Dialogs.ConfirmAsync("The server does not stop", "It has had a minute to save. Ending it now can lose what was built in the last few minutes.", "End it anyway", true)) r.Kill();
    }
    [RelayCommand]
    private async Task EndOrphan()
    {
        if (!await S.Dialogs.ConfirmAsync("End this server?", "SleekHub closed without stopping it, so it can no longer ask it to save. Minecraft saves by itself every five minutes. Anything newer is lost.", "End it", true)) return;
        using var p = ServerRun.Orphan(S.Servers.All().FirstOrDefault(x => x.Id == Info.Id) ?? Info);
        try { p?.Kill(true); p?.WaitForExit(5000); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { S.Toasts.Error("The server was not ended", e); }
        Refresh();
    }
    [RelayCommand] private void Send() { if (!Up || Command.Trim().Length == 0) return; _run?.Send(Command); Command = ""; }
    [RelayCommand] private void CopyAddress() => Shell.Actions.Try(() => { try { System.Windows.Clipboard.SetText(Address); } catch (System.Runtime.InteropServices.COMException) { throw new IOException("Another app is using the clipboard. Try again."); } S.Toasts.Show("Address copied", "Friends in the same network use it under Multiplayer › Direct Connection.", ToastKind.Success); }, "The address was not copied");
    [RelayCommand] private void OpenFolder() => Shell.Actions.Try(() => Platform.Shell.OpenFolder(S.Servers.Dir(Info)), "The folder did not open");
    [RelayCommand] private void ShowMap() => Shell.Open(new WorldMapViewModel(Shell, S.Servers.WorldDir(Info)));
    [RelayCommand] private Task HowFriendsJoin() => S.Dialogs.ConfirmAsync("How friends join", $"In the same home network they use {Address}. For friends elsewhere, one of these is needed. SleekHub does not change your router or firewall, so these steps are yours.", "Got it",
        items: [$"Port forwarding: in your router's settings, send port {S.Servers.Port(Info)} (TCP) to this PC, then give friends your public address", "A tunnel such as playit.gg or e4mc: easier, nothing to change on the router", "A private network such as Tailscale or Radmin VPN: everyone installs it once"],
        note: "Windows asks once whether Java may use the network. Allow it for private networks. Friends need the same modpack: the Share button on the pack makes a file for them.");

    // ---------- settings ----------
    partial void OnMemoryChanged(int value) => Changed();
    partial void OnPortChanged(string value) => Changed();
    partial void OnMaxPlayersChanged(string value) => Changed();
    partial void OnWhitelistChanged(bool value) => Changed();
    private void Changed() { if (!_filling) SaveNote = "Not saved yet"; }
    [RelayCommand]
    private void SaveSettings()
    {
        if (!int.TryParse(Port, out var port) || port is < 1024 or > 65535) { S.Toasts.Show("That port cannot be used", "Choose a number from 1024 to 65535. Minecraft's own is 25565.", ToastKind.Error); return; }
        if (!int.TryParse(MaxPlayers, out var max) || max is < 1 or > 1000) { S.Toasts.Show("That number of players cannot be used", "Choose from 1 to 1000.", ToastKind.Error); return; }
        Shell.Actions.Try(() =>
        {
            S.Servers.SetProperties(Info, new Dictionary<string, string> { ["server-port"] = port.ToString(), ["max-players"] = max.ToString(), ["white-list"] = Whitelist ? "true" : "false", ["enforce-whitelist"] = Whitelist ? "true" : "false" });
            var now = S.Servers.All().FirstOrDefault(x => x.Id == Info.Id) ?? Info;
            Info = now with { MemoryMb = Memory };
            S.Servers.Save(Info);
            ShowAddress();
            SaveNote = On ? "Saved. It counts from the next start" : "Saved";
        }, "The settings were not saved");
    }

    // ---------- backups ----------
    private void LoadBackups() => Backups = [.. S.Servers.Backups(Info).Select(f => new BackupRow($"{f.CreationTime:d MMMM yyyy, HH:mm}", Format.Bytes(f.Length), new AsyncRelayCommand(() => RestoreAsync(f)), new AsyncRelayCommand(() => DeleteAsync(f))))];
    [RelayCommand]
    private async Task BackUp()
    {
        if (Busy is not null) return;
        if (Orphaned) { S.Toasts.Show("End this server first", "SleekHub cannot ask it to save, so a copy made now could be broken.", ToastKind.Error); return; }
        Busy = "Backing up";
        try
        {
            var progress = new Progress<string>(p => { if (Busy is not null) Busy = p; });
            if (_run is { State: ServerState.Running } r) await r.BackUpAsync(progress, default);
            else if (Off) await Task.Run(() => S.Servers.BackUp(Info, progress, default));
            else { S.Toasts.Show("Wait a moment", "The server is starting or stopping. Back it up once it is done."); return; }
            S.Toasts.Show("World backed up", null, ToastKind.Success);
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { S.Toasts.Error("The world was not backed up", e); }
        finally { Busy = null; LoadBackups(); }
    }
    private async Task RestoreAsync(FileInfo f)
    {
        if (On || Orphaned) { S.Toasts.Show("Stop the server first", "A running server would write over the restored world.", ToastKind.Error); return; }
        if (Busy is not null || !await S.Dialogs.ConfirmAsync("Go back to this backup?", $"The world becomes what it was on {f.CreationTime:d MMMM, HH:mm}. The world of now is backed up first, so you can return to it.", "Go back")) return;
        Busy = "Restoring";
        try { await Task.Run(() => S.Servers.RestoreBackup(Info, f, default)); S.Toasts.Show("World restored", null, ToastKind.Success); }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { S.Toasts.Error("The world was not restored", e); }
        finally { Busy = null; LoadBackups(); }
    }
    private async Task DeleteAsync(FileInfo f)
    {
        if (!await S.Dialogs.ConfirmAsync("Delete this backup?", "It goes to the Recycle Bin.", "Delete", true)) return;
        Shell.Actions.Try(() => Platform.Shell.MoveToRecycleBin(f.FullName), "The backup was not deleted");
        LoadBackups();
    }
    [RelayCommand]
    private async Task Delete()
    {
        if (On || Orphaned) { S.Toasts.Show("Stop the server first", null, ToastKind.Error); return; }
        if (!await S.Dialogs.ConfirmAsync($"Delete {Info.Name}?", "The whole server with its world goes to the Recycle Bin. Its backups stay in the folder next to it.", "Delete", true)) return;
        try { await Task.Run(() => Platform.Shell.MoveToRecycleBin(S.Servers.Dir(Info))); S.ServerRuns.Forget(Info.Id); Shell.GoBack(); }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException) { S.Toasts.Error("The server was not deleted", e); }
    }
}
