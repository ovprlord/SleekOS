using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SleekHub.App.Controls;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Anime;
using SleekHub.Core.Mods;
using SleekHub.Platform;
using Sites = SleekHub.Core.Anime.Services;

namespace SleekHub.App.ViewModels;

/// <summary>What can be done with a show, the same from the list and from its own page.</summary>
public static class AnimeActions
{
    public static string In(DateTime utc)
    {
        var d = utc - DateTime.UtcNow;
        return d <= TimeSpan.Zero ? "now" : d.TotalDays >= 1 ? $"in {Format.Count((int)d.TotalDays, "day")} {d.Hours} h" : d.TotalHours >= 1 ? $"in {d.Hours} h {d.Minutes} min" : $"in {Math.Max(1, d.Minutes)} min";
    }
    /// <summary>Null when the next episode can be watched.</summary>
    public static string? Waiting(AnimeShow s)
    {
        if (s.AllSeen || s.NextIsOut(DateTime.UtcNow)) return null;
        return s.Info is { NextEpisode: { } n, NextUtc: { } at } && n == s.Next ? $"Episode {n} airs {In(at)}" : s.Info.Status == "NOT_YET_RELEASED" ? "Not out yet" : $"Episode {s.Next} is not out yet";
    }

    public static void Open(ShellViewModel shell, AnimeShow s, string service, int episode) => shell.Actions.Try(() =>
    {
        if (service == Sites.Files)
        {
            _ = OpenFile(shell, s, episode);
            return;
        }
        var (url, on) = s.Open(service, episode);
        Browser.Open(url);
        if (on != Landing.Episode) shell.S.Toasts.Show($"{s.Info.Title}: episode {episode}", on == Landing.Show ? $"{service} opens on the show. Pick episode {episode} there." : $"No link is known, so {service}'s search opens. You can paste the right link on the show's page.");
    }, "The show did not open");
    /// <summary>The folder may be on a slow network drive, so it is never read while the window waits.</summary>
    private static async Task OpenFile(ShellViewModel shell, AnimeShow s, int episode)
    {
        var from = shell.Page;
        var found = await Task.Run(() => EpisodeFiles.In(s.Folder).FirstOrDefault(f => f.Number == episode));
        if (shell.Page != from) return; // went elsewhere meanwhile
        if (found is { } f) shell.Open(new EpisodeViewModel(shell, s.Info.Id, f));
        else shell.S.Toasts.Show($"There is no file for episode {episode}", s.Folder is null ? "Choose the folder with your files on the show's page." : "SleekHub looks for the number in the file names. Open the show to see all files.", ToastKind.Error);
    }

    public static void Watched(ShellViewModel shell, AnimeShow s, int upTo, Action done)
    {
        var st = shell.S.Anime;
        var n = st.SetWatched(s, upTo);
        done();
        shell.S.Toasts.Show(n.State == AnimeState.Finished && s.State != AnimeState.Finished ? $"You finished {s.Info.Title}" : upTo > s.Watched ? $"Episode {upTo} watched" : "Progress changed", s.Info.Title, ToastKind.Success, "Undo", () => { if (st.Get(s.Info.Id) is not null) { st.Save(s); done(); } });
    }

    /// <summary>New details for shows that can still change. A finished series is left alone.</summary>
    public static async Task RefreshAsync(AppServices s, CancellationToken ct)
    {
        var ids = s.Anime.All().Where(x => x.State != AnimeState.Finished || x.Info.Status != "FINISHED").Select(x => x.Info.Id).ToList();
        if (ids.Count > 0) s.Anime.SetInfo(await AniList.ByIdAsync(s.Http, ids, ct), DateTime.UtcNow);
    }
}

public sealed partial class AnimeItem(AnimeShow show, ShellViewModel shell, Action reload) : ObservableObject
{
    public AnimeShow Show => show;
    public string Title => show.Info.Title;
    public string? Cover => show.Info.Cover;
    public string Service => show.Where;
    public string Progress => show.Info.Episodes is { } n ? $"{show.Watched} of {n} watched" : show.Watched == 0 ? "Not started" : $"{Format.Count(show.Watched, "episode")} watched";
    public double Percent => show.Info.Episodes is > 0 and var n ? 100.0 * show.Watched / n : 0;
    public bool HasLength => show.Info.Episodes is > 0;
    public string? Waiting => AnimeActions.Waiting(show);
    public bool Ready => Waiting is null && !show.AllSeen;
    public string ContinueText => show.Watched == 0 ? "Start episode 1" : $"Continue episode {show.Next}";
    public string WatchedText => $"Watched {show.Next}";
    public string? EpisodeTitle => show.Info.EpisodeLinks.FirstOrDefault(e => e.Number == show.Next)?.Title;
    public string? AirsAt => show.Info.NextUtc?.ToLocalTime().ToString("t");
    public string? AirsIn => show.Info.NextUtc is { } a ? AnimeActions.In(a) : null;
    public string AirsWhat => $"Episode {show.Info.NextEpisode}";
    public void Tick() { OnPropertyChanged(nameof(Waiting)); OnPropertyChanged(nameof(Ready)); OnPropertyChanged(nameof(AirsIn)); }
    [RelayCommand] private void Continue() => AnimeActions.Open(shell, show, show.Where, show.Next);
    [RelayCommand] private void Watched() => AnimeActions.Watched(shell, show, show.Next, reload);
    [RelayCommand] private void Open() => shell.Open(new AnimeShowViewModel(shell, show.Info));
}
public sealed record AnimeDay(string Name, IReadOnlyList<AnimeItem> Items);

/// <summary>A cover in a grid: something found, planned or finished.</summary>
public sealed record AnimeTile(AnimeInfo Info, string? Mark, IRelayCommand Open)
{
    public string Title => Info.Title;
    public string? Cover => Info.Cover;
    public bool OnCrunchyroll => Info.LinkOf(Sites.Crunchyroll) is not null;
    public bool OnNetflix => Info.LinkOf(Sites.Netflix) is not null;
    public string Line => string.Join("  ·  ", new[] { Info.Score is { } s ? $"{s}%" : null, Info.Episodes is { } n ? Format.Count(n, "episode") : null }.OfType<string>());
}

public sealed partial class AnimeViewModel : PageViewModel
{
    public override string Title => "Anime";
    public override string Section => "Anime";
    [ObservableProperty] public partial string Tab { get; set; } = "Continue";
    [ObservableProperty] public partial IReadOnlyList<AnimeItem> Watching { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AnimeTile> Planned { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AnimeTile> Finished { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AnimeDay> Days { get; private set; } = [];
    [ObservableProperty] public partial string? Empty { get; private set; }
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Checked { get; private set; }

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Filter { get; set; } = "All";
    [ObservableProperty] public partial string Heading { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<AnimeTile> Found { get; private set; } = [];
    private IReadOnlyList<AnimeInfo> _hits = [], _season = [];
    private bool _searched;

    public bool Remind { get => S.Settings.Current.NotifyAnime; set { S.Settings.Update(x => x.NotifyAnime = value); OnPropertyChanged(); } }
    private CancellationTokenSource _cts = new();
    private DateTime _tried;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };

    public AnimeViewModel(ShellViewModel shell) : base(shell) => _clock.Tick += (_, _) => { foreach (var i in Watching.Concat(Days.SelectMany(d => d.Items))) i.Tick(); };

    public override void Enter()
    {
        _cts = new();
        Load();
        _clock.Start();
        var old = S.Anime.All().Where(s => s.State != AnimeState.Finished).Any(s => s.CheckedUtc is not { } at || DateTime.UtcNow - at > TimeSpan.FromHours(6) || (s.Info.NextUtc is { } n && n < DateTime.UtcNow && at < n));
        if (old && DateTime.UtcNow - _tried > TimeSpan.FromMinutes(5)) _ = Refresh();
        if (Tab == "Discover") _ = LoadSeason();
    }
    public override void Leave() { _cts.Cancel(); _clock.Stop(); }
    public override void Rest() => _clock.Stop();
    public override void Wake() { Load(); _clock.Start(); }

    partial void OnTabChanged(string value) { Problem = null; Note(); if (value == "Discover") _ = LoadSeason(); }
    partial void OnFilterChanged(string value) => ShowFound();

    private void Load()
    {
        var all = S.Anime.All();
        AnimeItem Item(AnimeShow s) => new(s, Shell, Load);
        var now = DateTime.UtcNow;
        // What can be watched now comes first, in the order it was last touched.
        Watching = [.. all.Where(s => s.State == AnimeState.Watching).OrderBy(s => s.NextIsOut(now) ? 0 : 1).Select(Item)];
        Planned = [.. all.Where(s => s.State == AnimeState.Planned).Select(s => Tile(s.Info, null))];
        Finished = [.. all.Where(s => s.State == AnimeState.Finished).Select(s => Tile(s.Info, null))];
        Days = [.. all.Where(s => s.State != AnimeState.Finished && s.Info.NextUtc > now).OrderBy(s => s.Info.NextUtc).GroupBy(s => s.Info.NextUtc!.Value.ToLocalTime().Date)
            .Select(g => new AnimeDay(g.Key == DateTime.Today ? "Today" : g.Key == DateTime.Today.AddDays(1) ? "Tomorrow" : g.Key < DateTime.Today.AddDays(7) ? g.Key.ToString("dddd") : g.Key.ToString("dddd d MMMM"), [.. g.Select(Item)]))];
        Checked = all.Select(s => s.CheckedUtc).OfType<DateTime>().ToList() is { Count: > 0 } l ? $"Air times from AniList, {Format.Ago(l.Max())}. Crunchyroll and Netflix can add an episode later than it airs in Japan." : null;
        ShowFound();
        Note();
    }
    private void Note() => (Empty, EmptyText) = Tab switch
    {
        "Continue" when Watching.Count == 0 => ("Nothing to continue yet", "Find a show under Discover and choose Start watching. It then waits here with the next episode, whichever service it is on."),
        "Planned" when Planned.Count == 0 => ("Nothing planned", "Shows you want to see later go here. Find one under Discover and choose Watch later."),
        "Finished" when Finished.Count == 0 => ("Nothing finished yet", "A show moves here when you mark its last episode as watched."),
        "Airing" when Days.Count == 0 => ("Nothing is airing", "New episodes of the shows you watch or planned show up here with their day and time."),
        _ => (null, ""),
    };
    private AnimeTile Tile(AnimeInfo i, string? mark) => new(i, mark, new RelayCommand(() => Shell.Open(new AnimeShowViewModel(Shell, i))));

    [RelayCommand]
    private async Task Refresh()
    {
        if (Busy) return;
        (Busy, Problem, _tried) = (true, null, DateTime.UtcNow);
        try { await AnimeActions.RefreshAsync(S, _cts.Token); Load(); }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problem = e.Message + (Watching.Count + Planned.Count > 0 ? " Your list still works with what was saved." : ""); }
        finally { Busy = false; }
        if (Tab == "Discover" && Problem is null) await LoadSeason();
    }

    private async Task LoadSeason()
    {
        if (_season.Count > 0 || _searched || Busy) { ShowFound(); return; }
        (Busy, Problem) = (true, null);
        try { _season = await AniList.SeasonAsync(S.Http, DateTime.Now, _cts.Token); ShowFound(); }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problem = e.Message; }
        finally { Busy = false; }
    }
    [RelayCommand]
    private async Task Search()
    {
        var q = Query.Trim();
        if (q.Length < 2) { ClearSearch(); return; }
        if (Busy) return;
        (Busy, Problem) = (true, null);
        try { _hits = await AniList.SearchAsync(S.Http, q, _cts.Token); _searched = true; ShowFound(); }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problem = e.Message; }
        finally { Busy = false; }
    }
    [RelayCommand] private void ClearSearch() { (Query, _hits, _searched) = ("", [], false); _ = LoadSeason(); }
    private void ShowFound()
    {
        var have = S.Anime.All().ToDictionary(s => s.Info.Id, s => s.State);
        var from = _searched ? _hits : _season;
        Found = [.. from.Where(i => Filter == "All" || i.LinkOf(Filter) is not null).Select(i => Tile(i, have.TryGetValue(i.Id, out var s) ? s switch { AnimeState.Watching => "Watching", AnimeState.Finished => "Finished", _ => "Planned" } : null))];
        Heading = _searched ? Found.Count == 0 ? $"Nothing found{(Filter == "All" ? "" : $" on {Filter}")}" : "Search results"
            : from.Count == 0 ? "" : Found.Count == 0 ? $"Nothing popular on {Filter} this season" : $"Popular this season, {AniList.SeasonName(DateTime.Now)}";
    }
}

// ---------- one show ----------

public sealed record AnimeEpisode(int Number, string? Name, bool Seen, bool Next, bool Out, IRelayCommand Open, IRelayCommand Mark)
{
    public string Title => Name is null ? $"Episode {Number}" : $"{Number}.  {Name}";
    public string MarkText => Seen ? "Seen" : "Mark seen";
}
public sealed record AnimeFile(EpisodeFile File, Spot? Spot, IRelayCommand Play, IRelayCommand Outside)
{
    public string Name => File.Name;
    public string Line => (File.Number is { } n ? $"Episode {n}" : "No episode number found") + (Spot is { Seen: true } ? "  ·  watched" : Spot is { Seconds: > 5 } s ? $"  ·  stopped at {EpisodePlayer.Clock(s.Seconds)}" : "");
}

public sealed partial class AnimeShowViewModel(ShellViewModel shell, AnimeInfo info) : PageViewModel(shell)
{
    private const int Step = 50;
    public override string Title => Info.Title;
    public override string Section => "Anime";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title))] public partial AnimeInfo Info { get; private set; } = info;
    [ObservableProperty] public partial AnimeItem? Mine { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<AnimeEpisode> Episodes { get; private set; } = [];
    [ObservableProperty] public partial string? Range { get; private set; }
    [ObservableProperty] public partial bool HasEarlier { get; private set; }
    [ObservableProperty] public partial bool HasLater { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<AnimeFile> Files { get; private set; } = [];
    [ObservableProperty] public partial string? Folder { get; private set; }
    [ObservableProperty] public partial string? FolderNote { get; private set; }
    [ObservableProperty] public partial string Link { get; set; } = "";
    [ObservableProperty] public partial string? LinkNote { get; private set; }
    private int _first;
    private bool _loading;

    public string Facts => string.Join("  ·  ", new[] { Info.Season, Info.Episodes is { } n ? Format.Count(n, "episode") : null, Info.Score is { } s ? $"{s}% on AniList" : null,
        Info.Status switch { "RELEASING" => "Airing now", "NOT_YET_RELEASED" => "Not out yet", "HIATUS" => "On a break", "CANCELLED" => "Cancelled", _ => null } }.OfType<string>());
    public bool OnCrunchyroll => Info.LinkOf(Sites.Crunchyroll) is not null;
    public bool OnNetflix => Info.LinkOf(Sites.Netflix) is not null;
    public string? Nowhere => OnCrunchyroll || OnNetflix ? null : "AniList lists neither Crunchyroll nor Netflix for this show. It may still be there in your country.";
    public bool IsNew => Mine is null;

    [ObservableProperty] public partial string? State { get; set; }
    [ObservableProperty] public partial string? Service { get; set; }

    public override void Enter() { _first = -1; Load(); }

    private void Load()
    {
        _loading = true;
        var s = S.Anime.Get(Info.Id);
        if (s is not null) Info = s.Info;
        Mine = s is null ? null : new AnimeItem(s, Shell, Load);
        (State, Service, Link, LinkNote) = (s?.State.ToString(), s?.Where, s?.Link ?? "", s?.Link is null ? null : $"Your own link is used for {Sites.Read(s.Link)?.Service}.");
        _loading = false;
        foreach (var p in new[] { nameof(IsNew), nameof(Facts), nameof(OnCrunchyroll), nameof(OnNetflix), nameof(Nowhere) }) OnPropertyChanged(p);

        var aired = Info.Aired(DateTime.UtcNow);
        var count = Info.Episodes ?? Math.Max(aired ?? 0, Math.Max(Info.EpisodeLinks.LastOrDefault()?.Number ?? 0, (s?.Next) ?? 1));
        var next = s is null ? 0 : s.Next;
        if (_first < 0) _first = (Math.Clamp(next, 1, Math.Max(1, count)) - 1) / Step * Step;
        _first = Math.Clamp(_first, 0, Math.Max(0, count - 1) / Step * Step);
        Episodes = [.. Enumerable.Range(_first + 1, Math.Max(0, Math.Min(Step, count - _first))).Select(n => new AnimeEpisode(n, Info.EpisodeLinks.FirstOrDefault(e => e.Number == n)?.Title, s is not null && n <= s.Watched, n == next, aired is not { } a || n <= a,
            new RelayCommand(() => OpenEpisode(n)), new RelayCommand(() => MarkUpTo(n))))];
        (HasEarlier, HasLater) = (_first > 0, _first + Step < count);
        Range = count > Step ? $"{_first + 1} to {Math.Min(count, _first + Step)} of {count}" : null;

        if (Folder != s?.Folder) (Files, FolderNote) = ([], null);
        Folder = s?.Folder;
        _ = LoadFiles(Folder);
    }
    private int _look;
    /// <summary>The folder may be on a slow network drive, so it is never read while the window waits.</summary>
    private async Task LoadFiles(string? folder)
    {
        var mine = ++_look;
        if (folder is null) return;
        var (files, there) = await Task.Run(() => (EpisodeFiles.In(folder).Take(500).Select(f => (File: f, Spot: S.Anime.GetSpot(f.Path))).ToList(), Directory.Exists(folder)));
        if (mine != _look) return;
        Files = [.. files.Select(x => new AnimeFile(x.File, x.Spot, new RelayCommand(() => Shell.Open(new EpisodeViewModel(Shell, Info.Id, x.File))), new RelayCommand(() => Shell.Actions.Try(() => Platform.Shell.OpenVideo(x.File.Path), "The video did not open"))))];
        FolderNote = Files.Count > 0 ? null : there ? "There are no videos in this folder." : "This folder is not there right now. If it is on another drive, connect it.";
    }

    [RelayCommand] private void Earlier() { _first -= Step; Load(); }
    [RelayCommand] private void Later() { _first += Step; Load(); }
    [RelayCommand] private void Start() { S.Anime.Add(Info, AnimeState.Watching); Load(); S.Toasts.Show($"{Info.Title} is under Continue", null, ToastKind.Success); }
    [RelayCommand] private void Plan() { S.Anime.Add(Info, AnimeState.Planned); Load(); S.Toasts.Show($"{Info.Title} is under Planned", null, ToastKind.Success); }
    [RelayCommand] private void OpenAniList() => Shell.Actions.Try(() => GameLauncher.OpenUri(Info.PageUrl), "The page did not open");
    [RelayCommand]
    private void Remove()
    {
        if (Mine?.Show is not { } s) return;
        S.Anime.Remove(s.Info.Id);
        Load();
        S.Toasts.Show($"{s.Info.Title} removed from your list", null, ToastKind.Info, "Undo", () => { S.Anime.Restore(s); Load(); });
    }
    private void OpenEpisode(int n)
    {
        var s = Mine?.Show ?? new AnimeShow(Info, AnimeState.Planned, null, null, null, 0, DateTime.UtcNow, null);
        AnimeActions.Open(Shell, s, s.Where, n);
    }
    private void MarkUpTo(int n)
    {
        if (Mine is null) S.Anime.Add(Info, AnimeState.Watching);
        // A click on a seen episode takes back that one and everything after it.
        if (S.Anime.Get(Info.Id) is { } s) AnimeActions.Watched(Shell, s, n <= s.Watched ? n - 1 : n, Load);
    }

    private void Change(Func<AnimeShow, AnimeShow> how)
    {
        if (_loading || Mine?.Show is not { } s) return;
        S.Anime.Save(how(s) with { TouchedUtc = DateTime.UtcNow });
        Load();
    }
    partial void OnStateChanged(string? value) { if (Enum.TryParse<AnimeState>(value, out var v)) Change(s => s with { State = v }); }
    partial void OnServiceChanged(string? value) { if (value is not null) Change(s => s with { Service = value }); }

    [RelayCommand]
    private void SaveLink()
    {
        if (Link.Trim().Length == 0) { Change(s => s with { Link = null }); return; }
        if (Sites.Read(Link) is not { } l) { LinkNote = "That is not a Crunchyroll or Netflix address. Copy the whole address from your browser."; return; }
        Change(s => s with { Link = l.Url, Service = l.Service });
        S.Toasts.Show("Link saved", $"{l.Service} opens there from now on.", ToastKind.Success);
    }

    [RelayCommand]
    private void ChooseFolder()
    {
        var d = new OpenFolderDialog { Title = $"Your video files of {Info.Title}" };
        if (d.ShowDialog() == true) Change(s => s with { Folder = d.FolderName });
    }
    [RelayCommand] private void ForgetFolder() => Change(s => s with { Folder = null, Service = s.Service == Sites.Files ? null : s.Service });
}

// ---------- the user's own files ----------

public sealed partial class EpisodeViewModel(ShellViewModel shell, int id, EpisodeFile file) : PageViewModel(shell), IEpisodeSpot
{
    public override string Title { get; } = file.Number is { } n ? $"{shell.S.Anime.Get(id)?.Info.Title}, episode {n}" : file.Name;
    public override string Section => "Anime";
    public string Path => file.Path;
    public string Name => file.Name;
    public double StartAt { get; private set; } = shell.S.Anime.GetSpot(file.Path)?.Seconds ?? 0;
    [ObservableProperty] public partial IEpisodeSpot? Playing { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial EpisodeFile? NextFile { get; private set; }
    private bool _marked;

    private bool _here;
    public override void Enter() { _here = true; _ = Begin(); }
    private async Task Begin()
    {
        var there = await Task.Run(() => File.Exists(file.Path)); // a network drive can take its time
        if (!_here || Playing is not null) return;
        if (!there) { Problem = "This file is no longer there."; return; }
        Problem = null;
        StartAt = S.Anime.GetSpot(file.Path)?.Seconds ?? 0;
        Playing = this;
        if (file.Number is { } n) NextFile = await Task.Run(() => EpisodeFiles.In(S.Anime.Get(id)?.Folder).FirstOrDefault(f => f.Number == n + 1));
    }
    public override void Leave() { _here = false; Playing = null; }

    public void At(double seconds, double length)
    {
        S.Anime.SetSpot(file.Path, seconds, length);
        if (_marked || !new Spot(seconds, length).Seen) return;
        _marked = true;
        // Only the episode that was next moves the list on. Watching an old one again changes nothing.
        if (file.Number is { } n && S.Anime.Get(id) is { } s && s.Next == n) AnimeActions.Watched(Shell, s, n, () => { });
    }
    public void Failed() => Problem = "Windows has no codec for this file. Your own player, such as VLC, can probably play it.";
    [RelayCommand] private void Outside() { Playing = null; Shell.Actions.Try(() => Platform.Shell.OpenVideo(file.Path), "The video did not open"); }
    [RelayCommand] private void PlayNext() { if (NextFile is { } f) { Shell.GoBack(); Shell.Open(new EpisodeViewModel(Shell, id, f)); } }
}
