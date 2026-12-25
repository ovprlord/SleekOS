using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

public sealed partial class VersionItem(ModFile f, ProjectViewModel owner) : ObservableObject
{
    public ModFile File => f;
    public string Name => f.VersionName;
    public string? Channel => f.Channel == ReleaseChannel.Release ? null : f.Channel.ToString();
    public string Details => string.Join("  ·  ", new[] { Range(f.GameVersions), f.PublishedUtc is { } d ? Format.Ago(d) : null, f.Size > 0 ? Format.Bytes(f.Size) : null }.Where(x => !string.IsNullOrEmpty(x)));
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Verb), nameof(CanUse))] public partial bool InUse { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Verb))] public partial bool Other { get; set; }
    public string Verb => InUse ? "Installed" : Other ? "Switch" : owner.Owner.PacksOnly ? "Get" : "Install";
    public bool CanUse => !InUse;
    [ObservableProperty] public partial bool Expanded { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<DocBlock> Changes { get; private set; } = [];
    [ObservableProperty] public partial string? Note { get; private set; }
    private bool _asked;

    private static string Range(IReadOnlyList<string> v) => v.Count == 0 ? "" : v.Count <= 3 ? string.Join(", ", v) : $"{v[0]} to {v[^1]}";
    [RelayCommand] private Task Use() => owner.UseAsync(this);
    [RelayCommand]
    private async Task ToggleChanges()
    {
        Expanded = !Expanded;
        if (_asked || !Expanded) return;
        (_asked, Note) = (true, "Loading…");
        try { Changes = await owner.Owner.Services.Mods.Get(f.Source).ChangesAsync(f, default); Note = Changes.Count == 0 ? "The author wrote nothing about this version." : null; }
        catch (ModException e) { (_asked, Note) = (false, e.Message); }
    }
}

public sealed partial class PictureItem(ModPicture p, Action<PictureItem> open)
{
    public ModPicture Picture => p;
    public string Url => p.Url;
    public string Caption => p.Caption ?? "Picture";
    [RelayCommand] private void Open() => open(this);
}

public sealed partial class PictureDialog(string title, IReadOnlyList<ModPicture> all, int at) : DialogBase
{
    public override string Title => title;
    public override double Width => 1000;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Url), nameof(Caption))] private partial int At { get; set; } = at;
    public string Url => all[At].FullUrl;
    public string Caption => all.Count > 1 ? string.Join("  ·  ", new[] { $"{At + 1} of {all.Count}", all[At].Caption }.Where(x => !string.IsNullOrEmpty(x))) : all[At].Caption ?? "";
    public bool Several => all.Count > 1;
    [RelayCommand] private void Next() => At = (At + 1) % all.Count;
    [RelayCommand] private void Previous() => At = (At + all.Count - 1) % all.Count;
}

public sealed record LinkItem(string Name, IRelayCommand Open);

/// <summary>One mod, pack or shader: pictures, what its author says about it, and every version that fits.</summary>
public sealed partial class ProjectViewModel : PageViewModel
{
    public override string Title => R.Title;
    public override string Section { get; }
    public ModBrowserViewModel Owner { get; }
    public ModResult R { get; }
    [ObservableProperty] public partial bool Loading { get; private set; } = true;
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<DocBlock> About { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<PictureItem> Pictures { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LinkItem> Links { get; private set; } = [];
    [ObservableProperty] public partial string? Subjects { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<VersionItem> Versions { get; private set; } = [];
    [ObservableProperty] public partial string? VersionNote { get; private set; }
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public ProjectViewModel(ShellViewModel shell, ModBrowserViewModel owner, ModResult r) : base(shell) { (Owner, R, Section) = (owner, r, shell.Page?.Section ?? "Library"); }

    public override void Enter() { if (!_loaded) _ = LoadAsync(); }
    public override void Leave() => _cts?.Cancel();
    [RelayCommand] private Task Retry() => LoadAsync();

    private async Task LoadAsync()
    {
        var ct = (_cts = new CancellationTokenSource()).Token;
        (Loading, Problem, VersionNote) = (true, null, null);
        var src = S.Mods.Get(R.Project.Source);
        try
        {
            var (info, files) = (src.DetailsAsync(R.Project.Id, ct), src.FilesAsync(R.Project.Id, R.Kind, Owner.Target, ct));
            var d = await info;
            About = d.About;
            Pictures = [.. d.Pictures.Take(24).Select(p => new PictureItem(p, x => _ = S.Dialogs.ShowAsync(new PictureDialog(R.Title, d.Pictures, d.Pictures.ToList().IndexOf(x.Picture)))))];
            Links = [.. d.Links.Select(l => new LinkItem(l.Name, new RelayCommand(() => Shell.Actions.Try(() => GameLauncher.OpenUri(l.Url), "The page did not open"))))];
            Subjects = string.Join("  ·  ", d.Categories.Select(c => c.Length > 0 ? char.ToUpper(c[0]) + c[1..].Replace('-', ' ') : c).Append(d.License is { } x ? "License: " + x.Replace("LicenseRef-", "").Replace('-', ' ') : null).OfType<string>());
            var all = await files;
            Versions = [.. all.Take(40).Select(f => new VersionItem(f, this))];
            VersionNote = all.Count == 0 ? $"Nothing here fits {Owner.FitsText}." : all.Count > 40 ? $"The newest 40 of {all.Count}." : null;
            Mark();
            _loaded = true;
        }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problem = e.Message; }
        finally { if (!ct.IsCancellationRequested) Loading = false; }
    }

    private void Mark()
    {
        var have = Owner.InstalledFile(R.Project);
        foreach (var v in Versions) (v.InUse, v.Other) = (have?.Current.VersionId == v.File.VersionId, have is not null);
    }

    public async Task UseAsync(VersionItem v) { await Owner.InstallAsync(R, v.File); Mark(); }
    [RelayCommand] private async Task Install() { await Owner.InstallAsync(R); Mark(); }
}
