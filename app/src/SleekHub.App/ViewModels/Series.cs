using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleekHub.App.Services;
using SleekHub.Core;
using SleekHub.Core.Mods;
using SleekHub.Core.Series;
using SleekHub.Platform;

namespace SleekHub.App.ViewModels;

/// <summary>What can be done with a show, the same from the list and from its own page.</summary>
public static class SeriesActions
{
    /// <summary>Null when the next episode can be watched.</summary>
    public static string? Waiting(SeriesShow s)
    {
        if (s.NextIsOut(DateTime.UtcNow)) return null;
        if (s.Next is { } n) return n.AtUtc is { } at ? $"{n.Code} comes {AnimeActions.In(at)}" : $"{n.Code} has no date yet";
        return s.Info.Episodes.Count == 0 ? s.Info.Full ? "No episodes known yet" : "Episodes not loaded yet" : s.Info.Ended ? null : "You are up to date";
    }

    public static void Open(ShellViewModel shell, SeriesShow s, SeriesEpisode? e)
    {
        if (s.Where is not { } service)
        {
            if (shell.Page is not SeriesShowViewModel) shell.Open(new SeriesShowViewModel(shell, s.Info));
            shell.S.Toasts.Show("Where do you watch it?", "Choose the service on the show's page. SleekHub remembers it.");
            return;
        }
        shell.Actions.Try(() =>
        {
            var (url, on) = s.Open(service);
            Browser.Open(url);
            shell.S.Toasts.Show(e is null ? s.Info.Title : $"{s.Info.Title}: {e.Spoken}", on switch
            {
                Landing.Show => e is null ? $"{service} opens on the show." : $"{service} opens on the show. Pick the episode there.",
                Landing.Search => $"No link is known, so {service}'s search opens. You can paste the right link on the show's page.",
                _ => $"No link is known, so {service} opens on its start page. You can paste the right link on the show's page.",
            });
        }, "The show did not open");
    }

    public static void Watched(ShellViewModel shell, SeriesShow s, SeriesEpisode? upTo, Action done)
    {
        var st = shell.S.Series;
        var n = st.SetWatched(s, upTo);
        done();
        shell.S.Toasts.Show(n.State == SeriesState.Finished && s.State != SeriesState.Finished ? $"You finished {s.Info.Title}" : upTo is not null && !s.Seen(upTo) ? $"{upTo.Code} watched" : "Progress changed", s.Info.Title, ToastKind.Success, "Undo",
            () => { if (st.Get(s.Info.Id) is not null) { st.Save(s); done(); } });
    }

    public static bool Old(SeriesShow s, TimeSpan age) => !s.Info.Full || (s.State != SeriesState.Finished || !s.Info.Ended) && DateTime.UtcNow - (s.CheckedUtc ?? default) > age;

    /// <summary>New details for shows that can still change, one after the other so TVmaze is not hurried.</summary>
    public static async Task RefreshAsync(AppServices s, TimeSpan age, CancellationToken ct)
    {
        foreach (var x in s.Series.All().Where(x => Old(x, age)))
            s.Series.SetInfo(await TvMaze.ByIdAsync(s.Http, x.Info.Id, ct), DateTime.UtcNow);
    }
}

public sealed partial class SeriesItem(SeriesShow show, ShellViewModel shell, Action reload) : ObservableObject
{
    private readonly SeriesEpisode? _next = show.Next, _coming = show.Coming(DateTime.UtcNow);
    public SeriesShow Show => show;
    public string Title => show.Info.Title;
    public string? Cover => show.Info.Cover;
    public string Service => show.Where ?? "Choose a service";
    public string Progress { get; } = show.Info.Episodes.Count is > 0 and var n ? $"{show.SeenCount} of {n} watched" : "";
    public double Percent { get; } = show.Info.Episodes.Count is > 0 and var n ? 100.0 * show.SeenCount / n : 0;
    public bool HasLength => show.Info.Episodes.Count > 0;
    public string? Waiting => SeriesActions.Waiting(show);
    public bool Ready => _next is not null && Waiting is null;
    public string ContinueText => $"{(show.Watched == 0 ? "Start" : "Continue")} {_next?.Code}";
    public string WatchedText => $"Watched {_next?.Code}";
    public string? EpisodeTitle => _next?.Name;
    public string? AirsAt => _coming?.AtUtc?.ToLocalTime().ToString("t");
    public string? AirsIn => _coming?.AtUtc is { } a ? AnimeActions.In(a) : null;
    public string AirsWhat => _coming is null ? "" : _coming.Name is { } t ? $"{_coming.Code}, {t}" : _coming.Code;
    public void Tick() { OnPropertyChanged(nameof(Waiting)); OnPropertyChanged(nameof(Ready)); OnPropertyChanged(nameof(AirsIn)); }
    [RelayCommand] private void Continue() => SeriesActions.Open(shell, show, _next);
    [RelayCommand] private void Watched() { if (_next is not null) SeriesActions.Watched(shell, show, _next, reload); }
    [RelayCommand] private void Open() => shell.Open(new SeriesShowViewModel(shell, show.Info));
}
public sealed record SeriesDay(string Name, IReadOnlyList<SeriesItem> Items);

/// <summary>A cover in a grid: something found, planned or finished.</summary>
public sealed record SeriesTile(SeriesInfo Info, string? Mark, IRelayCommand Open)
{
    public string Title => Info.Title;
    public string? Cover => Info.Cover;
    public string Line => string.Join("  ·  ", new[] { Info.Year?.ToString(), Info.Score is { } s ? $"{s:0.0}" : null }.OfType<string>());
    public string? FirstOn => Info.FirstOn;
}

public sealed partial class SeriesViewModel : PageViewModel
{
    public override string Title => "Series";
    public override string Section { get; }
    [ObservableProperty] public partial string Tab { get; set; } = "Continue";
    [ObservableProperty] public partial IReadOnlyList<SeriesItem> Watching { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SeriesTile> Planned { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SeriesTile> Finished { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SeriesDay> Days { get; private set; } = [];
    [ObservableProperty] public partial string? Empty { get; private set; }
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? Checked { get; private set; }

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string? Heading { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<SeriesTile> Found { get; private set; } = [];
    private IReadOnlyList<SeriesInfo> _hits = [];

    public bool Remind { get => S.Settings.Current.NotifySeries; set { S.Settings.Update(x => x.NotifySeries = value); OnPropertyChanged(); } }
    private CancellationTokenSource _cts = new();
    private DateTime _tried;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };

    public SeriesViewModel(ShellViewModel shell) : base(shell)
    {
        Section = shell.Page?.Section ?? "Tools";
        _clock.Tick += (_, _) => { foreach (var i in Watching.Concat(Days.SelectMany(d => d.Items))) i.Tick(); };
    }

    public override void Enter()
    {
        _cts = new();
        Load();
        _clock.Start();
        if (S.Series.All().Any(s => SeriesActions.Old(s, Fresh)) && DateTime.UtcNow - _tried > TimeSpan.FromMinutes(5)) _ = Update(Fresh);
    }
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(12);
    public override void Leave() { _cts.Cancel(); _clock.Stop(); }
    public override void Rest() => _clock.Stop();
    public override void Wake() { Load(); _clock.Start(); }

    partial void OnTabChanged(string value) { Problem = null; Note(); }

    private void Load()
    {
        var all = S.Series.All();
        SeriesItem Item(SeriesShow s) => new(s, Shell, Load);
        var now = DateTime.UtcNow;
        // What can be watched now comes first, in the order it was last touched.
        Watching = [.. all.Where(s => s.State == SeriesState.Watching).OrderBy(s => s.NextIsOut(now) ? 0 : 1).Select(Item)];
        Planned = [.. all.Where(s => s.State == SeriesState.Planned).Select(s => Tile(s.Info, null))];
        Finished = [.. all.Where(s => s.State == SeriesState.Finished).Select(s => Tile(s.Info, null))];
        Days = [.. all.Where(s => s.State != SeriesState.Finished).Select(s => (s, at: s.Coming(now)?.AtUtc?.ToLocalTime())).Where(x => x.at is not null).OrderBy(x => x.at).GroupBy(x => x.at!.Value.Date)
            .Select(g => new SeriesDay(g.Key == DateTime.Today ? "Today" : g.Key == DateTime.Today.AddDays(1) ? "Tomorrow" : g.Key < DateTime.Today.AddDays(7) ? g.Key.ToString("dddd") : g.Key.ToString(g.Key.Year == DateTime.Today.Year ? "dddd d MMMM" : "d MMMM yyyy"), [.. g.Select(x => Item(x.s))]))];
        Checked = all.Select(s => s.CheckedUtc).OfType<DateTime>().ToList() is { Count: > 0 } l ? $"Dates from TVmaze, {Format.Ago(l.Max())}. They are for the first showing, so your country can get an episode later." : null;
        ShowFound();
        Note();
    }
    private void Note() => (Empty, EmptyText) = Tab switch
    {
        "Continue" when Watching.Count == 0 => ("Nothing to continue yet", "Search for a show under Find and choose Start watching. It then waits here with the next episode, whichever service it is on."),
        "Planned" when Planned.Count == 0 => ("Nothing planned", "Shows you want to see later go here. Search for one under Find and choose Watch later."),
        "Finished" when Finished.Count == 0 => ("Nothing finished yet", "A show that has ended moves here when you mark its last episode as watched."),
        "Upcoming" when Days.Count == 0 => ("Nothing is coming up", "New episodes of the shows you watch or planned show up here once TVmaze knows their date."),
        "Find" when Found.Count == 0 && Heading is null => ("Find a show", "Type a name above. Then choose where you watch it, and it joins your list."),
        _ => (null, ""),
    };
    private SeriesTile Tile(SeriesInfo i, string? mark) => new(i, mark, new RelayCommand(() => Shell.Open(new SeriesShowViewModel(Shell, i))));

    [RelayCommand] private Task Refresh() => Update(TimeSpan.Zero);
    private async Task Update(TimeSpan age)
    {
        if (Busy) return;
        (Busy, Problem, _tried) = (true, null, DateTime.UtcNow);
        try { await SeriesActions.RefreshAsync(S, age, _cts.Token); }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problem = e.Message + (Watching.Count + Planned.Count > 0 ? " Your list still works with what was saved." : ""); }
        finally { Busy = false; }
        Load();
    }
    [RelayCommand]
    private async Task Search()
    {
        var q = Query.Trim();
        if (q.Length < 2) { ClearSearch(); return; }
        if (Busy) return;
        (Busy, Problem) = (true, null);
        try { _hits = await TvMaze.SearchAsync(S.Http, q, _cts.Token); Heading = _hits.Count == 0 ? $"TVmaze found nothing for \"{q}\"" : "Search results"; ShowFound(); }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problem = e.Message; }
        finally { Busy = false; }
        Note();
    }
    [RelayCommand] private void ClearSearch() { (Query, _hits, Heading) = ("", [], null); ShowFound(); Note(); }
    private void ShowFound()
    {
        if (_hits.Count == 0) { Found = []; return; }
        var have = S.Series.All().ToDictionary(s => s.Info.Id, s => s.State.ToString());
        Found = [.. _hits.Select(i => Tile(i, have.GetValueOrDefault(i.Id)))];
    }
}

// ---------- one show ----------

public sealed record SeriesRow(SeriesEpisode Episode, bool Seen, bool Next, bool Out, IRelayCommand Mark)
{
    public string Title => Episode.Name is null ? $"Episode {Episode.Number}" : $"{Episode.Number}.  {Episode.Name}";
    public string? Date => Episode.AtUtc is { } a ? a.ToLocalTime().ToString("d MMM yyyy") : Out ? null : "No date yet";
    public string MarkText => Seen ? "Seen" : "Mark seen";
}

public sealed record SeriesSite(string Name, bool Picked, IRelayCommand Pick);

public sealed partial class SeriesShowViewModel(ShellViewModel shell, SeriesInfo info) : PageViewModel(shell)
{
    public override string Title => Info.Title;
    public override string Section { get; } = shell.Page?.Section ?? "Tools";
    [ObservableProperty] public partial IReadOnlyList<SeriesSite> Sites { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title), nameof(Facts), nameof(FirstOn))] public partial SeriesInfo Info { get; private set; } = info;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNew))] public partial SeriesItem? Mine { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<int> Seasons { get; private set; } = [];
    [ObservableProperty] public partial int? Season { get; set; }
    [ObservableProperty] public partial IReadOnlyList<SeriesRow> Episodes { get; private set; } = [];
    [ObservableProperty] public partial bool CanMarkSeason { get; private set; }
    [ObservableProperty] public partial string Link { get; set; } = "";
    [ObservableProperty] public partial string? LinkNote { get; private set; }
    [ObservableProperty] public partial string? State { get; set; }
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial string? Problem { get; private set; }
    [ObservableProperty] public partial string? NoEpisodes { get; private set; }
    private CancellationTokenSource _cts = new();
    private bool _loading, _placed;

    public string Facts => string.Join("  ·  ", new[] { Info.Year?.ToString(), Info.Genres, Seasons.Count > 0 ? Format.Count(Seasons.Count, "season") : null, Info.Score is { } s ? $"{s:0.0} on TVmaze" : null,
        Info.Status switch { "Running" => "Still running", "Ended" => "Ended", "In Development" => "Not out yet", "To Be Determined" => "Future open", _ => null } }.OfType<string>());
    public string? FirstOn => Info.FirstOn is { } f ? $"First shown on {f}" : null;
    public bool IsNew => Mine is null;

    public override void Enter()
    {
        _cts = new();
        Load();
        if (S.Series.Get(Info.Id) is { } s ? SeriesActions.Old(s, TimeSpan.FromHours(12)) : !Info.Full) _ = Fetch();
    }
    public override void Leave() => _cts.Cancel();

    [RelayCommand]
    private async Task Fetch()
    {
        if (Busy) return;
        (Busy, Problem) = (true, null);
        try { Info = await TvMaze.ByIdAsync(S.Http, Info.Id, _cts.Token); S.Series.SetInfo(Info, DateTime.UtcNow); }
        catch (OperationCanceledException) { }
        catch (ModException e) { Problem = e.Message; }
        finally { Busy = false; }
        Load();
    }

    private void Load()
    {
        _loading = true;
        var s = S.Series.Get(Info.Id);
        if (s is not null && (s.Info.Full || !Info.Full)) Info = s.Info;
        Mine = s is null ? null : new SeriesItem(s, Shell, Load);
        (State, Link) = (s?.State.ToString(), s?.Link ?? "");
        Sites = [.. Streaming.Names.Select(n => new SeriesSite(n, n == s?.Where, new RelayCommand(() => Change(x => x with { Service = n }))))];
        LinkNote = s?.Link is null ? null : $"Your own link is used for {Streaming.Read(s.Link)?.Service}.";
        var seasons = Info.Episodes.Select(e => e.Season).Distinct().ToList();
        if (!seasons.SequenceEqual(Seasons)) Seasons = seasons;
        // Opens on the season the user is in, and stays where they went after that.
        if (seasons.Count > 0 && (!_placed || Season is not { } at || !seasons.Contains(at))) (Season, _placed) = (s?.Next?.Season ?? (s is null ? seasons[0] : seasons[^1]), true);
        NoEpisodes = Info.Episodes.Count > 0 ? null : Info.Full ? "TVmaze knows no episodes of this show yet." : "The episodes could not be loaded yet.";
        _loading = false;
        OnPropertyChanged(nameof(Facts));
        ShowSeason();
    }
    private void ShowSeason()
    {
        var s = Mine?.Show;
        var next = s?.Next;
        var now = DateTime.UtcNow;
        Episodes = [.. Info.Episodes.Where(e => e.Season == Season).Select(e => new SeriesRow(e, s?.Seen(e) == true, e == next, SeriesShow.IsOut(Info, e, now), new RelayCommand(() => Mark(e))))];
        CanMarkSeason = Episodes.Any(e => e.Out && !e.Seen);
    }
    partial void OnSeasonChanged(int? value) { if (!_loading) ShowSeason(); }

    [RelayCommand] private void Start() { S.Series.Add(Info, SeriesState.Watching); Load(); S.Toasts.Show($"{Info.Title} is under Continue", null, ToastKind.Success); }
    [RelayCommand] private void Plan() { S.Series.Add(Info, SeriesState.Planned); Load(); S.Toasts.Show($"{Info.Title} is under Planned", null, ToastKind.Success); }
    [RelayCommand] private void OpenTvMaze() => Shell.Actions.Try(() => GameLauncher.OpenUri(Info.PageUrl), "The page did not open");
    [RelayCommand] private void OpenLicence() => Shell.Actions.Try(() => GameLauncher.OpenUri("https://creativecommons.org/licenses/by-sa/4.0/"), "The page did not open");
    [RelayCommand]
    private void Remove()
    {
        if (Mine?.Show is not { } s) return;
        S.Series.Remove(s.Info.Id);
        Load();
        S.Toasts.Show($"{s.Info.Title} removed from your list", null, ToastKind.Info, "Undo", () => { S.Series.Restore(s); Load(); });
    }
    private void Mark(SeriesEpisode e)
    {
        if (Mine is null) S.Series.Add(Info, SeriesState.Watching);
        // A click on a seen episode takes back that one and everything after it.
        if (S.Series.Get(Info.Id) is { } s) SeriesActions.Watched(Shell, s, s.Seen(e) ? Info.Episodes.TakeWhile(x => x != e).LastOrDefault() : e, Load);
    }
    [RelayCommand] private void MarkSeason() { if (Episodes.LastOrDefault(e => e.Out && !e.Seen) is { } e) Mark(e.Episode); }

    private void Change(Func<SeriesShow, SeriesShow> how)
    {
        if (_loading || Mine?.Show is not { } s) return;
        S.Series.Save(how(s) with { TouchedUtc = DateTime.UtcNow });
        Load();
    }
    partial void OnStateChanged(string? value) { if (Enum.TryParse<SeriesState>(value, out var v)) Change(s => s with { State = v }); }

    [RelayCommand]
    private void SaveLink()
    {
        if (Link.Trim().Length == 0) { Change(s => s with { Link = null }); return; }
        if (Streaming.Read(Link) is not { } l) { LinkNote = $"That is not an address of {string.Join(", ", Streaming.Names.SkipLast(1))} or {Streaming.Names[^1]}. Copy the whole address from your browser."; return; }
        Change(s => s with { Link = l.Url, Service = l.Service });
        S.Toasts.Show("Link saved", $"{l.Service} opens there from now on.", ToastKind.Success);
    }
}
