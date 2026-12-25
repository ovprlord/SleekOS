using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.Core;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;

namespace SleekHub.App.ViewModels;

public sealed partial class ShotTile : ObservableObject
{
    private readonly PicturesViewModel _owner;
    private readonly ShotItem _shot;
    public ShotTile(Screenshot s, bool liked, PicturesViewModel owner, ShellViewModel shell)
    {
        (Shot, Liked, _owner) = (s, liked, owner);
        _shot = new ShotItem(s.Path, shell, () => owner.Removed(this));
        Taken = s.TakenUtc.ToLocalTime();
    }
    public Screenshot Shot { get; }
    public DateTime Taken { get; }
    public string File => Shot.Path;
    public string Name => $"{Shot.Game}, {Taken:g}";
    public string FileName => Path.GetFileName(Shot.Path);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LikeLabel))] public partial bool Liked { get; set; }
    public string LikeLabel => Liked ? "Remove from favourites" : "Add to favourites";
    public IRelayCommand OpenInAppCommand => _shot.OpenCommand;
    public IRelayCommand CopyCommand => _shot.CopyCommand;
    public IRelayCommand ShowInFolderCommand => _shot.ShowInFolderCommand;
    public IAsyncRelayCommand DeleteCommand => _shot.DeleteCommand;
    [RelayCommand] private void Open() => _owner.Current = this;
    [RelayCommand] private void ToggleLike() => _owner.Like(this);
}
public sealed record PictureHeading(string Text, string Count);
public sealed record PictureRow(IReadOnlyList<ShotTile> Items);
public sealed record PictureGame(string? Game, int Count) { public override string ToString() => $"{Game ?? "All games"}  ({Count:N0})"; }

/// <summary>All screenshots of all games. Pictures are read small and only while they are on screen, so thousands cost no more than a page of them.</summary>
public sealed partial class PicturesViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public override string Title => "Screenshots";
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<object> Rows { get; private set; } = [];
    [ObservableProperty] public partial int Columns { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool LikedOnly { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PictureGame> Games { get; private set; } = [];
    [ObservableProperty] public partial PictureGame? Game { get; set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial bool Empty { get; private set; }
    [ObservableProperty] public partial bool NoMatches { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Position), nameof(HasPrevious), nameof(HasNext))] public partial ShotTile? Current { get; set; }

    private List<ShotTile> _all = [], _shown = [];
    private CancellationTokenSource _cts = new();
    private bool _here;

    public override void Enter() { _here = true; _cts = new(); Build(); _ = Load(); }
    public override void Leave() { _here = false; _cts.Cancel(); Current = null; Rows = []; Controls.ThumbCache.Clear(); }
    public override void Rest() => Controls.ThumbCache.Clear();
    partial void OnColumnsChanged(int value) => Build();
    partial void OnSearchChanged(string value) => Build();
    partial void OnLikedOnlyChanged(bool value) => Build();
    partial void OnGameChanged(PictureGame? value) { if (value is not null) Build(); }
    [RelayCommand] private void ClearFilters() { (Search, LikedOnly) = ("", false); Game = Games.FirstOrDefault(); }

    [RelayCommand]
    private async Task Load()
    {
        if (Busy) return;
        Busy = true;
        var ct = _cts.Token;
        try
        {
            var games = S.Library.Games.ToList();
            var (found, liked) = await Task.Run(() =>
            {
                // Read Prism's instances once; looking them up game by game would read them all again each time.
                var prism = new Dictionary<(bool Prism, string Id), string>();
                if (games.Any(g => g.Platform == GamePlatform.Prism))
                    foreach (var i in S.Prism.FindInstalls())
                        foreach (var x in PrismService.ReadInstances(i)) prism.TryAdd((i.Flavor == PrismFlavor.Prism, x.Id), x.GameDir);
                string? Folder(Game g) => g.Platform switch
                {
                    GamePlatform.Prism => g.PlatformId.Split(':', 2) is [var flavor, var id] ? prism.GetValueOrDefault((flavor == "prism", id)) : null,
                    GamePlatform.Minecraft => S.Minecraft.Resolve(g)?.GameDir,
                    _ => null,
                };
                return (ScreenshotLibrary.Find(games, S.Paths, S.Steam.FindSteam(), Folder, ct), S.LikedPictures.All());
            }, ct);
            var old = _all.ToDictionary(p => p.File, StringComparer.OrdinalIgnoreCase);
            _all = [.. found.Select(s => old.TryGetValue(s.Path, out var o) && o.Shot == s ? o : new ShotTile(s, liked.Contains(s.Path), this, Shell))];
            Count();
            Build();
        }
        catch (OperationCanceledException) { }
        finally { Busy = false; }
        if (_here && ct.IsCancellationRequested) _ = Load(); // left and came back while it was still looking
    }
    private void Count()
    {
        var was = Game?.Game;
        Games = [new(null, _all.Count), .. _all.GroupBy(p => p.Shot.Game).Select(g => new PictureGame(g.Key, g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Game, StringComparer.CurrentCultureIgnoreCase)];
        Game = Games.FirstOrDefault(g => g.Game == was) ?? Games[0];
        Empty = _all.Count == 0;
        var known = Games.Count(g => g.Game is not (null or ScreenshotLibrary.OtherSteam or ScreenshotLibrary.OtherCaptures));
        Summary = Empty ? "" : Format.Count(_all.Count, "picture") + (known > 0 ? $" from {Format.Count(known, "game")}" : "");
    }

    private void Build()
    {
        if (!_here) return;
        var q = Search.Trim();
        _shown = [.. _all.Where(p => (Game?.Game is not { } g || p.Shot.Game == g) && (!LikedOnly || p.Liked)
            && (q.Length == 0 || p.Shot.Game.Contains(q, StringComparison.CurrentCultureIgnoreCase) || p.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)))];
        NoMatches = _shown.Count == 0 && _all.Count > 0;
        if (Current is { } c && _all.Contains(c)) { if (!_shown.Contains(c)) Current = null; else { OnPropertyChanged(nameof(Position)); OnPropertyChanged(nameof(HasPrevious)); OnPropertyChanged(nameof(HasNext)); } }
        if (Columns < 1) return; // the list has not been measured yet
        var rows = new List<object>();
        var today = DateTime.Today;
        foreach (var g in _shown.GroupBy(p => ScreenshotLibrary.Heading(p.Taken, today)))
        {
            var l = g.ToList();
            rows.Add(new PictureHeading(g.Key, Format.Count(l.Count, "picture")));
            foreach (var part in l.Chunk(Columns)) rows.Add(new PictureRow(part));
        }
        Rows = rows;
    }

    public void Like(ShotTile p)
    {
        Shell.Actions.Try(() => { S.LikedPictures.Set(p.File, !p.Liked); p.Liked = !p.Liked; }, "The picture was not marked");
        if (LikedOnly && Current is null) Build();
    }
    public void Removed(ShotTile p)
    {
        var at = _shown.IndexOf(p);
        _all.Remove(p);
        S.LikedPictures.Set(p.File, false);
        Count();
        Build();
        if (Current == p) Current = _shown.Count == 0 ? null : _shown[Math.Clamp(at, 0, _shown.Count - 1)];
    }

    // ---------- one picture, large ----------
    private int At => Current is { } c ? _shown.IndexOf(c) : -1;
    public string Position => $"{At + 1:N0} of {_shown.Count:N0}";
    public bool HasPrevious => At > 0;
    public bool HasNext => At >= 0 && At < _shown.Count - 1;
    [RelayCommand] private void Next() { if (HasNext) Current = _shown[At + 1]; }
    [RelayCommand] private void Previous() { if (HasPrevious) Current = _shown[At - 1]; }
    [RelayCommand] private void Close() { Current = null; if (LikedOnly) Build(); }
    [RelayCommand] private Task DeleteCurrent() => Current?.DeleteCommand.ExecuteAsync(null) ?? Task.CompletedTask;
}
