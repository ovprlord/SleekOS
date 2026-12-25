using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class SaveBackupItem(SaveBackup b, SavesViewModel owner)
{
    public string When { get; } = $"{b.CreatedUtc.ToLocalTime():d MMMM yyyy, HH:mm}";
    public string Details { get; } = $"{Format.Bytes(b.SizeBytes)}  ·  {(b.Automatic ? "After playing" : "Made by you, or before a restore")}";
    [RelayCommand] private Task Restore() => owner.RestoreAsync(b, When);
    [RelayCommand] private Task Delete() => owner.DeleteAsync(b, When);
}

/// <summary>Backups of one game's saves, for any game that keeps them in a folder.</summary>
public sealed partial class SavesViewModel(ShellViewModel shell, Game game) : ObservableObject
{
    private AppServices S => shell.S;
    private bool _loaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFolder))] public partial string? Folder { get; private set; }
    public bool HasFolder => Folder is not null;
    [ObservableProperty] public partial bool Automatic { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> Suggestions { get; private set; } = [];
    [ObservableProperty] public partial bool Looking { get; private set; }
    [ObservableProperty] public partial bool NoneFound { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<SaveBackupItem> Backups { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Ready))] public partial string? Busy { get; private set; }
    public bool Ready => Busy is null;

    public async Task LoadAsync()
    {
        if (!_loaded)
        {
            var f = S.Saves.Folder(game.Id);
            (Folder, Automatic) = (f?.Path, f?.Automatic ?? false);
            _loaded = true;
        }
        Refresh();
        if (Folder is null) await SuggestAsync();
    }
    private void Refresh() => Backups = [.. S.Saves.List(game.Id).Select(b => new SaveBackupItem(b, this))];

    private async Task SuggestAsync()
    {
        (Looking, NoneFound) = (true, false);
        Suggestions = await Task.Run(() => S.Saves.Suggest(game, S.Steam.FindSteam()));
        (Looking, NoneFound) = (false, Suggestions.Count == 0);
    }

    partial void OnAutomaticChanged(bool value) { if (_loaded && Folder is { } f) S.Saves.SetFolder(game.Id, new SaveFolder(f, value)); }

    [RelayCommand]
    private void Use(string folder)
    {
        if (S.Saves.Problem(folder) is { } why) { S.Toasts.Show("That folder cannot be used", why, ToastKind.Error); return; }
        S.Saves.SetFolder(game.Id, new SaveFolder(folder, Automatic));
        Folder = folder;
        Refresh();
    }
    [RelayCommand]
    private void Choose()
    {
        var d = new OpenFolderDialog { Title = $"Where does {game.Title} keep its saves?" };
        if (Folder is { } f && Directory.Exists(f)) d.InitialDirectory = f;
        if (d.ShowDialog() == true) Use(d.FolderName);
    }
    [RelayCommand] private void OpenFolder() { if (Folder is { } f) shell.Actions.Try(() => Shell.OpenFolder(f), "The folder did not open"); }

    private bool Blocked()
    {
        if (S.Library.Running.All(r => r.Game.Id != game.Id)) return false;
        S.Toasts.Show($"Close {game.Title} first", "Saves copied while the game writes them can come out broken.", ToastKind.Error);
        return true;
    }

    private async Task Work(string text, Func<IProgress<string>, (string Title, string? Text)> work, string failed)
    {
        if (Busy is not null || Blocked()) return;
        Busy = text;
        var p = new Progress<string>(t => { if (Busy is not null) Busy = t; });
        try { var (title, more) = await Task.Run(() => work(p)); S.Toasts.Show(title, more, ToastKind.Success); }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException) { S.Log.Error("Save backup", e); S.Toasts.Error(failed, e); }
        finally { Busy = null; }
        Refresh();
    }

    [RelayCommand] private Task BackUp() => Work("Backing up…", p => ($"{game.Title} backed up", S.Saves.Create(game.Id, false, null, p) is { } b ? Format.Bytes(b.SizeBytes) : null), "The saves were not backed up");

    public async Task RestoreAsync(SaveBackup b, string when)
    {
        if (Blocked() || !await S.Dialogs.ConfirmAsync($"Go back to the saves from {when}?", "Your current saves are backed up first, so you can return to them. If the game syncs saves online, it may ask which ones to keep.", "Restore")) return;
        await Work("Restoring…", p =>
        {
            var old = S.Saves.Restore(game.Id, b, p);
            // The old folder is in a backup by now. The Recycle Bin holds it a second time; if that fails it simply stays where it is.
            if (old is not null) try { Shell.MoveToRecycleBin(old); } catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException) { return ("Saves restored", $"The previous folder is still at {old}."); }
            return ("Saves restored", "Your previous saves are the newest backup in this list.");
        }, "The saves were not restored");
    }
    public async Task DeleteAsync(SaveBackup b, string when)
    {
        if (!await S.Dialogs.ConfirmAsync("Delete this backup?", $"The backup from {when} goes to the Recycle Bin.", "Delete")) return;
        shell.Actions.Try(() => Shell.MoveToRecycleBin(b.Path), "The backup was not deleted");
        Refresh();
    }
}

public sealed partial class NewsItem(GameNews n, ShellViewModel shell, bool open) : ObservableObject
{
    public string Title => n.Title;
    public string When => Format.Ago(n.DateUtc);
    public IReadOnlyList<DocBlock> Text => n.Text;
    public bool HasLink => n.Url.Length > 0;
    [ObservableProperty] public partial bool Expanded { get; set; } = open;
    [RelayCommand] private void Toggle() => Expanded = !Expanded;
    [RelayCommand] private void Open() => shell.Actions.Try(() => GameLauncher.OpenUri(n.Url), "The page did not open");
}

public sealed partial class NewsViewModel(ShellViewModel shell, Game game) : ObservableObject
{
    [ObservableProperty] public partial IReadOnlyList<NewsItem> Items { get; private set; } = [];
    [ObservableProperty] public partial bool Loading { get; private set; }
    [ObservableProperty] public partial string? Message { get; private set; }
    [RelayCommand]
    public async Task LoadAsync()
    {
        if (Loading || Items.Count > 0) return;
        (Loading, Message) = (true, null);
        try
        {
            var l = await SteamNews.LatestAsync(shell.S.Http, game.PlatformId, default);
            Items = [.. l.Select((n, i) => new NewsItem(n, shell, i == 0))];
            if (Items.Count == 0) Message = "Its developer has posted nothing on Steam yet.";
        }
        catch (ModException e) { Message = e.Message; }
        finally { Loading = false; }
    }
}

public sealed partial class GameSpaceItem(Game g, GameSpaceViewModel owner) : ObservableObject
{
    public Game Game => g;
    public string Title => g.Title;
    public string? Cover => g.EffectiveCover;
    public string? Icon => g.IconPath;
    public string Details => string.Join("  ·  ", PlatformInfo.Name(g.Platform), g.LastPlayedUtc is { } d ? "Played " + Format.Ago(d) : "Not played yet", g.Playtime > TimeSpan.Zero ? Format.Playtime(g.Playtime) + " in all" : "No playtime recorded");
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Size))] public partial long? Bytes { get; set; } = g.SizeBytes is > 0 ? g.SizeBytes : null;
    public string Size => Bytes is { } b ? Format.Bytes(b) : "Measuring…";
    [ObservableProperty] public partial double Share { get; set; }
    public string RemoveText => g.Platform switch { GamePlatform.Steam => "Uninstall in Steam", GamePlatform.Prism => "Open in Prism", GamePlatform.Epic => "Uninstall in Epic", GamePlatform.Itch => "Uninstall in itch", _ => "Uninstall in Windows" };
    [RelayCommand] private void Open() => owner.Shell.Actions.Open(g);
    [RelayCommand] private void Remove() => owner.Remove(g);
}

/// <summary>Installed games by size. Removing one is left to the launcher or Windows, which ask first and do it cleanly.</summary>
public sealed partial class GameSpaceViewModel(ShellViewModel shell) : ObservableObject
{
    public ShellViewModel Shell => shell;
    [ObservableProperty] public partial IReadOnlyList<GameSpaceItem> Items { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial bool Working { get; private set; }
    [ObservableProperty] public partial bool Nothing { get; private set; }
    private CancellationTokenSource? _cts;
    private readonly Dictionary<long, long> _measured = [];

    public async Task LoadAsync()
    {
        Stop();
        var ct = (_cts = new CancellationTokenSource()).Token;
        // Games added by hand can sit in a folder with other things, so their size would mean little.
        var list = shell.S.Library.Games.Where(g => g is { Hidden: false, Installed: true, InstallDir.Length: > 3 } && g.Platform is not (GamePlatform.Manual or GamePlatform.Roblox)).Select(g => new GameSpaceItem(g, this)).ToList();
        foreach (var i in list) if (_measured.TryGetValue(i.Game.Id, out var b)) i.Bytes = b;
        Nothing = list.Count == 0;
        Sort(list);
        Working = list.Any(i => i.Bytes is null);
        try
        {
            foreach (var i in list.Where(i => i.Bytes is null).ToList())
            {
                var n = await Task.Run(() => Measure(i.Game.InstallDir!, ct), ct);
                i.Bytes = _measured[i.Game.Id] = n;
                Sort(list);
            }
        }
        catch (OperationCanceledException) { return; }
        Working = false;
    }
    public void Stop() => _cts?.Cancel();

    private void Sort(List<GameSpaceItem> list)
    {
        var most = Math.Max(1, list.Max(i => i.Bytes) ?? 1);
        foreach (var i in list) i.Share = 100.0 * (i.Bytes ?? 0) / most;
        Items = [.. list.OrderByDescending(i => i.Bytes ?? -1).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)];
        var old = list.Where(i => i.Bytes is not null && (i.Game.LastPlayedUtc ?? i.Game.AddedUtc) < DateTime.UtcNow.AddDays(-180)).ToList();
        Summary = $"{Format.Count(list.Count, "game")}, {Format.Bytes(list.Sum(i => i.Bytes ?? 0))} in all." + (old.Count > 0 ? $" {Format.Bytes(old.Sum(i => i.Bytes!.Value))} of that in {Format.Count(old.Count, "game")} not played for six months." : "");
    }

    private static long Measure(string dir, CancellationToken ct)
    {
        long n = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            { ct.ThrowIfCancellationRequested(); try { n += f.Length; } catch (FileNotFoundException) { } }
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { }
        return n;
    }

    public void Remove(Game g)
    {
        if (g.Platform == GamePlatform.Prism && shell.S.Minecraft.FindPrism(g) is var (i, x)) { shell.Actions.Start(Core.Minecraft.PrismService.Show(i, x.Id), "Prism Launcher"); return; }
        shell.Actions.Try(() => GameLauncher.OpenUri(g.Platform switch
        {
            GamePlatform.Steam when g.PlatformId.All(char.IsAsciiDigit) => "steam://uninstall/" + g.PlatformId,
            // These two do not tell Windows about their games.
            GamePlatform.Epic => "com.epicgames.launcher://store/library",
            GamePlatform.Itch => "itch://library",
            _ => "ms-settings:appsfeatures",
        }), "It did not open");
    }
}
