using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

/// <summary>Adds a game by hand, or edits how a found one appears. Only games added by hand can have their launch details changed.</summary>
public sealed partial class EditGameDialog : DialogBase
{
    private readonly AppServices _s;
    private readonly Game? _g;
    public EditGameDialog(AppServices s, Game? g)
    {
        (_s, _g) = (s, g);
        Name = g?.Title ?? "";
        Cover = g?.CustomCoverPath;
        Notes = g?.Notes ?? "";
        Categories = g is null ? "" : string.Join(", ", g.Categories);
        Target = g?.Launch.Target ?? "";
        Arguments = g is null ? "" : CommandLine.Join(g.Launch.Args);
        ShowLaunch = g is null or { Platform: GamePlatform.Manual };
        Known = [.. s.Library.Games.SelectMany(x => x.Categories).Distinct(StringComparer.OrdinalIgnoreCase).Order()];
    }
    public override string Title => _g is null ? "Add a game" : $"Edit {_g.Title}";
    public override double Width => 560;
    public bool ShowLaunch { get; }
    public string SaveText => _g is null ? "Add game" : "Save";
    public string LaunchNote => _g is null ? "Choose the game's program, or paste a launcher link such as steam://rungameid/570." : "";
    public string? FallbackCover => _g?.CoverPath;
    public IReadOnlyList<string> Known { get; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string? Cover { get; set; }
    [ObservableProperty] public partial string Notes { get; set; }
    [ObservableProperty] public partial string Categories { get; set; }
    [ObservableProperty] public partial string Target { get; set; }
    [ObservableProperty] public partial string Arguments { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }

    [RelayCommand]
    private void BrowseTarget()
    {
        var d = new OpenFileDialog { Title = "Choose the game", Filter = "Programs and shortcuts|*.exe;*.lnk|All files|*.*", DereferenceLinks = false };
        if (d.ShowDialog() != true) return;
        Use(d.FileName);
    }

    private void Use(string file)
    {
        if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && ShellLink.Read(file) is { Target.Length: > 0 } l) { Target = l.Target; Arguments = l.Arguments; }
        else Target = file;
        if (Name.Length == 0) Name = Path.GetFileNameWithoutExtension(file);
    }

    [RelayCommand]
    private void BrowseCover()
    {
        var d = new OpenFileDialog { Title = "Choose a cover", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.ico;*.webp" };
        if (d.ShowDialog() == true) Cover = d.FileName;
    }
    [RelayCommand] private void ClearCover() => Cover = null;

    [RelayCommand]
    private void AddCategory(string c)
    {
        var list = Split();
        if (!list.Contains(c, StringComparer.OrdinalIgnoreCase)) list.Add(c);
        Categories = string.Join(", ", list);
    }
    private List<string> Split() => [.. Categories.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    [RelayCommand]
    private void Save()
    {
        Error = null;
        if (Name.Trim().Length == 0 && ShowLaunch && Target.Trim().Trim('"') is { } file && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) Name = System.IO.Path.GetFileNameWithoutExtension(file);
        if (Name.Trim().Length == 0) { Error = "Give the game a name."; return; }
        LaunchSpec? spec = null;
        var target = Target.Trim().Trim('"');
        if (ShowLaunch)
        {
            if (target.Contains("://", StringComparison.Ordinal)) spec = new LaunchSpec(LaunchKind.Uri, target);
            else if (_g?.Launch.Kind == LaunchKind.PackagedApp && target == _g.Launch.Target) spec = _g.Launch;
            else if (!File.Exists(target)) { Error = target.Length == 0 ? "Choose the game's program." : "That file does not exist."; return; }
            else if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { Error = "Choose an .exe file or a shortcut to one."; return; }
            else spec = new LaunchSpec(LaunchKind.Executable, target, CommandLine.Split(Arguments), Path.GetDirectoryName(target));
        }
        try
        {
            var cover = CopyCover();
            if (_g is null) _s.Games.AddManual(Name.Trim(), spec!, cover, Split());
            else
            {
                if (_g.Platform == GamePlatform.Manual)
                {
                    (_g.DetectedTitle, _g.CustomTitle, _g.Launch) = (Name.Trim(), null, spec!);
                    _g.ExePath = spec!.Kind == LaunchKind.Executable ? target : null;
                    _g.InstallDir = spec.WorkingDirectory;
                }
                else _g.CustomTitle = Name.Trim() == _g.DetectedTitle ? null : Name.Trim();
                _g.CustomCoverPath = cover;
                _g.Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
                _g.Categories = Split();
                _s.Games.SaveEdits(_g);
            }
            foreach (var f in _s.Games.UnusedCovers(Path.Combine(_s.DataDir, "covers"))) try { File.Delete(f); } catch (Exception e) when (SafeIo.IsExpected(e)) { } // the next save tries again
            Finish(true);
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { Error = "Could not save: " + e.Message; }
    }

    // Keep a copy, so the cover survives the original picture being moved.
    private string? CopyCover()
    {
        if (Cover is null || Cover == _g?.CustomCoverPath) return Cover;
        var dir = Path.Combine(_s.DataDir, "covers");
        Directory.CreateDirectory(dir);
        var to = Path.Combine(dir, $"custom-{Guid.NewGuid():N}{Path.GetExtension(Cover)}");
        File.Copy(Cover, to);
        return to;
    }
}

public sealed record AppChoice(string Title, LaunchSpec Launch, string? Icon);

public sealed partial class AddPinDialog : DialogBase
{
    private readonly AppServices _s;
    private IReadOnlyList<AppChoice> _apps = [];
    public AddPinDialog(AppServices s) { _s = s; _ = LoadAsync(); }
    public override string Title => "Pin a website or app";
    public override double Width => 580;
    public IReadOnlyList<(string Title, string Url)> RawSuggestions => PinStore.Suggestions;
    public IReadOnlyList<SuggestionItem> Suggestions => [.. PinStore.Suggestions.Select(x => new SuggestionItem(x.Title, x.Url))];
    [ObservableProperty] public partial string Mode { get; set; } = "Website";
    [ObservableProperty] public partial string Url { get; set; } = "";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string AppSearch { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<AppChoice> Apps { get; private set; } = [];
    [ObservableProperty] public partial bool Loading { get; private set; } = true;
    partial void OnAppSearchChanged(string value) => FilterApps();
    partial void OnModeChanged(string value) => Error = null;
    [ObservableProperty] public partial string? NoApps { get; private set; }
    private void FilterApps()
    {
        Apps = [.. _apps.Where(a => a.Title.Contains(AppSearch.Trim(), StringComparison.CurrentCultureIgnoreCase))];
        NoApps = Loading || Apps.Count > 0 ? null : _apps.Count == 0 ? "No installed apps were found. Use Browse for a program." : "No app has that name.";
    }

    private async Task LoadAsync()
    {
        _apps = await Task.Run(() => InstalledApps(_s));
        Loading = false;
        FilterApps();
    }

    /// <summary>Start menu shortcuts plus Store apps, which is where apps such as Netflix live.</summary>
    private static IReadOnlyList<AppChoice> InstalledApps(AppServices s)
    {
        var list = new List<AppChoice>();
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 };
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs) }.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(root, "*.lnk", all))
            {
                if (ShellLink.Read(f) is not { } l || !l.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(l.Target)) continue;
                if (SafeIo.IsInside(l.Target, s.Paths.WindowsDir) || Path.GetFileName(l.Target).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new AppChoice(Path.GetFileNameWithoutExtension(f), new LaunchSpec(LaunchKind.Executable, l.Target, CommandLine.Split(l.Arguments), l.WorkingDirectory.Length > 0 ? l.WorkingDirectory : Path.GetDirectoryName(l.Target)), l.Target));
            }
        try
        {
            foreach (var a in s.StoreApps.List().Where(a => !a.IsSystem))
                if (s.StoreApps.AppId(a.Name) is { } id) list.Add(new AppChoice(a.DisplayName, new LaunchSpec(LaunchKind.PackagedApp, id), a.LogoPath));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { s.Log.Error("Listing Store apps", e); }
        return [.. list.Where(a => a.Title.Length > 0).DistinctBy(a => a.Title, StringComparer.OrdinalIgnoreCase).OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    [RelayCommand] private void PickSuggestion(SuggestionItem i) => AddSite(i.Url, i.Title);
    [RelayCommand] private void PickApp(AppChoice a) { _s.Pins.Add(a.Title, a.Launch, a.Icon); Finish(true); }

    [RelayCommand]
    private void AddWebsite()
    {
        if (PinStore.NormalizeUrl(Url) is not { } u) { Error = "Enter a web address such as netflix.com."; return; }
        var host = new Uri(u).Host;
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        AddSite(u, Name.Trim().Length > 0 ? Name.Trim() : char.ToUpperInvariant(host[0]) + host[1..].Split('.')[0]);
    }

    private void AddSite(string url, string title)
    {
        var p = _s.Pins.Add(title, new LaunchSpec(LaunchKind.Uri, url), null);
        Finish(true);
        _ = Task.Run(async () => { if (await _s.Artwork.SiteIconAsync(p.Id, url, default) is { } f) { _s.Pins.SetIcon(p.Id, f); PinsChanged?.Invoke(); } });
    }
    public static event Action? PinsChanged;

    [RelayCommand]
    private void BrowseApp()
    {
        var d = new OpenFileDialog { Title = "Choose an app", Filter = "Programs|*.exe" };
        if (d.ShowDialog() == true) PickApp(new AppChoice(Path.GetFileNameWithoutExtension(d.FileName), new LaunchSpec(LaunchKind.Executable, d.FileName, null, Path.GetDirectoryName(d.FileName)), d.FileName));
    }
}
public sealed record SuggestionItem(string Title, string Url);

public sealed partial class RenameDialog(string title, string value) : DialogBase
{
    public override string Title => title;
    public override double Width => 420;
    [ObservableProperty] public partial string Value { get; set; } = value;
    [RelayCommand] private void Save() { if (Value.Trim().Length > 0) Finish(true); }
}

public sealed partial class HeavyAppItem(BackgroundApp app, AppServices s, Action removed) : ObservableObject
{
    public BackgroundApp App => app;
    public string Name => app.Title;
    public string Icon => app.Path;
    public string Usage => $"{Format.Bytes(app.MemoryBytes)} memory, {app.CpuPercent:0.#}% CPU";
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool CanForce { get; set; }
    [ObservableProperty] public partial bool Busy { get; set; }

    /// <summary>Asks the program to close, the same as pressing its X. It can still ask to save work.</summary>
    [RelayCommand]
    private async Task Close()
    {
        Busy = true;
        var asked = await Task.Run(() => app.Pids.Count(ProcessList.RequestClose));
        if (asked == 0) { Status = "It has no window to close. You can end it, but unsaved work in it would be lost."; CanForce = true; Busy = false; return; }
        Status = "Asked to close…";
        for (var i = 0; i < 10; i++) { await Task.Delay(500); if (!Alive()) { Finished(); return; } }
        Status = "Still open. It may be waiting for you to save, or it may keep running in the notification area.";
        CanForce = true; Busy = false;
    }

    /// <summary>Only reachable after a polite close did not work, and always confirmed by the button's own label.</summary>
    [RelayCommand]
    private async Task Force()
    {
        Busy = true;
        try
        {
            await Task.Run(() => { foreach (var p in app.Pids) ProcessList.Kill(p, app.ProcessName); });
            await Task.Delay(400);
            if (!Alive()) { Finished(); return; }
            Status = "Windows did not end it.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Status = "Windows did not end it: " + e.Message; }
        Busy = false;
    }
    private bool Alive() => ProcessList.Read().Any(p => app.Pids.Contains(p.Pid) && p.Name.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase));
    private void Finished() { s.Changes.RecordAction($"Closed {Name}", $"You closed {Name}, which was using {Usage}.", "Background apps", true); removed(); }
}

public sealed partial class BackgroundAppsDialog : DialogBase
{
    private readonly IDisposable _lease;
    private readonly AppServices _s;
    private readonly string _game;
    public BackgroundAppsDialog(AppServices s, string game)
    {
        (_s, _game) = (s, game);
        _lease = s.Monitor.NeedProcesses();
        _ = LoadAsync();
        _ = Result.ContinueWith(_ => _lease.Dispose(), TaskScheduler.Default);
    }
    public override string Title => $"Before {_game} starts";
    public ObservableCollection<HeavyAppItem> Items { get; } = [];
    [ObservableProperty] public partial bool Loading { get; private set; } = true;
    [ObservableProperty] public partial bool Nothing { get; private set; }

    private async Task LoadAsync()
    {
        // CPU use needs two samples to compare.
        for (var i = 0; i < 12 && _s.Monitor.Processes.Count == 0; i++) await Task.Delay(400);
        var samples = _s.Monitor.Processes;
        foreach (var a in await Task.Run(() => FindingScanner.HeavyApps(samples, new HashSet<int>(), _s.Paths.WindowsDir)))
        {
            HeavyAppItem? item = null;
            item = new HeavyAppItem(a, _s, () => { Items.Remove(item!); Nothing = Items.Count == 0; });
            Items.Add(item);
        }
        Loading = false;
        Nothing = Items.Count == 0;
        if (Nothing) Finish(true); // nothing to decide, so do not hold the game up
    }
    [RelayCommand] private void Play() => Finish(true);
}

public sealed partial class InstallPlanDialog(InstallPlan plan, string into, string needed = "Needed by the mod you chose") : DialogBase
{
    public override string Title => plan.Steps.Count == 0 ? "This cannot be installed here" : $"Install into {into}?";
    public IReadOnlyList<InstallStepRow> Steps { get; } = [.. plan.Steps.Select(s => new InstallStepRow(s.Project.Title, s.Project.IconUrl, s.File.VersionName, Format.Bytes(s.File.Size), s.IsDependency ? needed : s.File.Channel == ReleaseChannel.Release ? "" : $"{s.File.Channel} version"))];
    public IReadOnlyList<string> Problems => plan.Problems;
    public bool CanInstall => plan.Steps.Count > 0 && plan.Steps.All(s => s.File.Url is not null);
    public string InstallText => plan.Steps.Count > 1 ? $"Install {plan.Steps.Count} files" : "Install";
    /// <summary>The page to use when the author does not allow other apps to download the file.</summary>
    public string? PageUrl { get; } = plan.Steps.FirstOrDefault(s => s.File.Url is null)?.Project.PageUrl;
    [RelayCommand] private void Install() => Finish(true);
    [RelayCommand] private void OpenPage() { try { GameLauncher.OpenUri(PageUrl!); } catch (LaunchException) { } }
}
public sealed record InstallStepRow(string Title, string? Icon, string Version, string Size, string Note);
