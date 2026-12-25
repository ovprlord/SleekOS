using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class HostItem(Game game, MinecraftTarget target, string? whyNot, IReadOnlyList<HostFile> files, bool older, PlayTogetherViewModel owner)
{
    public Game Game => game;
    public MinecraftTarget Target => target;
    public IReadOnlyList<HostFile> Files => files;
    public string Name => game.Title;
    public string? Cover => game.EffectiveCover;
    public string? Icon => game.IconPath;
    public bool Fits => whyNot is null;
    public bool Added => files.Count > 0;
    /// <summary>One file, turned on and as new as the one SleekHub has.</summary>
    public bool Ready => files is [{ Enabled: true }] && !older;
    public string Status => $"{target.Loader ?? "No loader"} {target.MinecraftVersion}".TrimEnd() + "  ·  " + (whyNot is not null && !Added ? whyNot : files.Count switch
    {
        0 => "Not added",
        1 when !files[0].Enabled => "Added, but turned off",
        1 => older ? $"Version {files[0].Version ?? "unknown"} is there, a newer one is ready" : $"Added, version {files[0].Version}",
        _ => $"{files.Count} copies are there, which stops some loaders from starting",
    });
    public string? Button => whyNot is not null || Ready ? null : !Added ? "Add" : files.Count > 1 ? "Keep one" : files[0].Enabled ? "Update" : "Turn on";
    public string ButtonName => $"{Button} {Name}";
    public string RemoveName => $"Remove from {Name}";
    [RelayCommand] private Task Put() => owner.PutAsync(this);
    [RelayCommand] private Task Remove() => owner.RemoveAsync(this);
}

/// <summary>Brings the Sleek Host mod to the user's installations and starts its window. Connections are the mod's own work; SleekHub is not part of them.</summary>
public sealed partial class PlayTogetherViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Play together";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<HostItem> Items { get; private set; } = [];
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial bool Nothing { get; private set; }
    [ObservableProperty] public partial string? NoJava { get; private set; }
    [ObservableProperty] public partial string Invite { get; set; } = "";
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Opened { get; private set; }
    partial void OnInviteChanged(string value) => (Problem, Opened) = (null, null);
    public bool Everywhere { get => S.Settings.Current.SleekHostInPacks; set { S.Settings.Update(x => x.SleekHostInPacks = value); OnPropertyChanged(); if (value) _ = FillAsync(); } }
    private async Task FillAsync() { await Task.Run(S.FillPacks); await LoadAsync(); }
    public override void Enter() => _ = LoadAsync();

    private async Task LoadAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var games = S.Library.Games.Where(g => g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism or GamePlatform.Minecraft }).OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue).ToList();
            var (items, java) = await Task.Run(() => (games.Select(g => (Game: g, Target: S.Minecraft.Resolve(g))).Where(x => x.Target is not null).DistinctBy(x => x.Target!.GameDir, StringComparer.OrdinalIgnoreCase)
                .Select(x => { var f = SleekHost.Installed(x.Target!); return new HostItem(x.Game, x.Target!, SleekHost.WhyNot(x.Target!), f, f.Any(S.SleekHost.IsOlder), this); }).OrderByDescending(i => i.Fits).ToList(), SleekHost.Java(S.Javas())));
            Items = items;
            Nothing = items.Count == 0;
            NoJava = java is not null ? null : "Sleek Host's window needs Java 17 or newer, and none was found on this PC. Prism Launcher can download it: Settings, Java, Installations, Download. Starting Minecraft 1.18 or newer once also brings it along.";
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Problem = e.Message; }
        finally { Busy = false; }
    }

    private bool Running(HostItem i)
    {
        if (!S.Library.Running.Any(r => r.Game.Id == i.Game.Id)) return false;
        S.Toasts.Show($"Close {i.Name} first", "Mod files cannot be changed while the game is using them.", ToastKind.Error);
        return true;
    }
    public async Task PutAsync(HostItem i)
    {
        if (Busy || Running(i)) return;
        var put = i.Files is not [{ Enabled: false }] || i.Files.Any(S.SleekHost.IsOlder);
        try
        {
            if (put) await Task.Run(() => S.SleekHost.Put(i.Target, Platform.Shell.MoveToRecycleBin));
            else await Task.Run(() => File.Move(i.Files[0].Path, i.Files[0].Path[..^".disabled".Length]));
            S.Log.Info($"Sleek Host {S.SleekHost.Version} put into {i.Name}");
            S.Toasts.Show($"{i.Name} has Sleek Host", "Next time you open a world to LAN there, it asks whether to share it.", ToastKind.Success);
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException or InvalidDataException) { S.Toasts.Error("Sleek Host was not added", e); }
        await LoadAsync();
    }
    public async Task RemoveAsync(HostItem i)
    {
        if (Busy || Running(i) || !await S.Dialogs.ConfirmAsync($"Remove Sleek Host from {i.Name}?", $"{string.Join(", ", i.Files.Select(f => Path.GetFileName(f.Path)))} goes to the Recycle Bin. Your worlds stay as they are, and SleekHub does not add it to this pack again by itself.", "Remove")) return;
        try { await Task.Run(() => { S.KeepOut(i.Target); foreach (var f in i.Files) SleekHost.Take(i.Target, f, Platform.Shell.MoveToRecycleBin); }); }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is OperationCanceledException) { S.Toasts.Error("Sleek Host was not removed", e); }
        await LoadAsync();
    }

    [RelayCommand]
    private async Task Join()
    {
        (Problem, Opened) = (null, null);
        if (SleekHost.Invite(Invite) is not { } code)
        {
            Problem = Invite.Trim().Length == 0 ? "Paste the invite your friend sent first. It starts with sleek-join-."
                : Invite.Contains("sleek-reply-", StringComparison.Ordinal) ? "That is a reply, which goes back to the one who hosts. An invite starts with sleek-join-."
                : "No whole invite was found in that. Ask your friend to copy it again. If they sent an ordinary address instead, add it as a server in Minecraft.";
            return;
        }
        if (!await StartAsync(code)) return;
        // Emptying the box also clears the messages, so it goes first.
        Invite = "";
        Opened = "The window that opens is joining already. If it shows a reply code, send that back to your friend.";
    }
    [RelayCommand] private async Task OpenWindow() { (Problem, Opened) = (null, null); if (await StartAsync()) Opened = "Open your world to LAN in Minecraft, and the window finds it."; }

    /// <summary>The window is a program of its own and stays open when SleekHub closes, so nobody loses the connection.</summary>
    private async Task<bool> StartAsync(string? invite = null)
    {
        try
        {
            await Task.Run(() =>
            {
                var java = SleekHost.Java(S.Javas()) ?? throw new IOException("Sleek Host needs Java 17 or newer, and none was found on this PC.");
                var quiet = Path.Combine(Path.GetDirectoryName(java.Exe)!, "javaw.exe");
                var psi = new ProcessStartInfo(File.Exists(quiet) ? quiet : java.Exe) { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-jar");
                psi.ArgumentList.Add(S.SleekHost.Copy());
                if (invite is not null) { psi.ArgumentList.Add("--join"); psi.ArgumentList.Add(invite); }
                psi.Environment.Remove("JAVA_TOOL_OPTIONS");
                psi.Environment.Remove("_JAVA_OPTIONS");
                using var p = Process.Start(psi);
            });
            return true;
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is System.ComponentModel.Win32Exception or InvalidDataException) { Problem = "Sleek Host did not open. " + e.Message; return false; }
    }
}
