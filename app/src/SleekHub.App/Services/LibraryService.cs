using System.IO;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Platform;

namespace SleekHub.App.Services;

public sealed record RunningGame(Game Game, DateTime StartUtc, IReadOnlySet<int> Pids, PlayClock Clock)
{
    public TimeSpan Played => Clock.At(Awake.Now);
}
public sealed record ScanReport(int Added, int Removed, IReadOnlyList<string> Warnings, IReadOnlyList<Game> NewGames);

/// <summary>
/// The game library: finds games by itself at startup and whenever a launcher's folder changes, notices which game is running,
/// keeps playtime, and starts games with their profile.
/// </summary>
public sealed class LibraryService : IDisposable
{
    private readonly GameStore _store;
    private readonly SettingsStore _settings;
    private readonly IAppLog _log;
    private readonly IReadOnlyList<IGameScanner> _scanners;
    private readonly HardwareMonitor _monitor;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _broken = new(StringComparer.OrdinalIgnoreCase); // guarded by _watchers
    private DateTime _watched;
    private readonly Dictionary<GamePlatform, InstalledLauncher> _launchers = [];
    private readonly Dictionary<string, (GamePlatform Platform, DateTime Due)> _due = [];
    private volatile List<Game> _games;

    public GameStore Store => _store;
    public IReadOnlyList<Game> Games => _games;
    public IReadOnlyList<InstalledLauncher> Launchers { get { lock (_launchers) return [.. _launchers.Values.OrderBy(l => l.Platform)]; } }
    public bool Scanning { get; private set; }
    public DateTime? LastScanUtc { get; private set; }
    public IReadOnlyList<string> LastWarnings { get; private set; } = [];

    /// <summary>These may fire on any thread.</summary>
    public event Action? Changed;
    public event Action? RunningChanged;
    public event Action<Game, TimeSpan>? SessionEnded;
    /// <summary>A play session passed another multiple of the reminder time the user chose.</summary>
    public event Action<Game, TimeSpan>? BreakDue;
    public event Action<IReadOnlyList<Game>>? NewGamesFound;

    public LibraryService(GameStore store, SettingsStore settings, IReadOnlyList<IGameScanner> scanners, HardwareMonitor monitor, IAppLog log)
    {
        (_store, _settings, _scanners, _monitor, _log) = (store, settings, scanners, monitor, log);
        _games = Wanted();
    }

    public void Start()
    {
        RestorePowerPlan(); // left over if SleekHub or the PC went down during a game
        _ = Task.Run(async () =>
        {
            // A failed first scan must not cost the whole session its playtime.
            try { if (_settings.Current.ScanOnStartup) await ScanAsync(announce: _games.Count > 0); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { _log.Error("First library scan", e); }
            if (_settings.Current.WatchLibraries) StartWatching(first: true);
            await TrackLoopAsync();
        });
    }

    public void Reload() { _games = Wanted(); Changed?.Invoke(); }
    /// <summary>Games of a launcher the user turned off stay in the database, so everything about them is there again when it is turned back on.</summary>
    private List<Game> Wanted()
    {
        var off = _settings.Current.DisabledPlatforms;
        return off.Count == 0 ? _store.All() : [.. _store.All().Where(g => !off.Contains(g.Platform.ToString()))];
    }
    public void SetPlatform(GamePlatform p, bool on)
    {
        // A new set rather than a changed one: a scan may be reading the old one.
        _settings.Update(s => { var off = s.DisabledPlatforms.ToHashSet(); if (on) off.Remove(p.ToString()); else off.Add(p.ToString()); s.DisabledPlatforms = off; });
        if (!on) lock (_launchers) _launchers.Remove(p);
        Reload();
        RestartWatching();
        if (on) Due("on:" + p, p);
    }

    // ---------- scanning ----------

    public async Task<ScanReport> ScanAsync(GamePlatform? only = null, bool announce = false)
    {
        await _scanGate.WaitAsync(_stop.Token);
        Scanning = true;
        Changed?.Invoke();
        try
        {
            var before = _games.Select(g => g.Id).ToHashSet();
            var active = _scanners.Where(s => (only is null || s.Platform == only) && !_settings.Current.DisabledPlatforms.Contains(s.Platform.ToString())).ToList();
            var results = await Task.WhenAll(active.Select(s => Task.Run(() =>
            {
                try { return (s.Platform, Result: s.Scan(_stop.Token)); }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    _log.Error($"{s.Platform} scan failed", e);
                    return (s.Platform, Result: new ScanResult([], Warning: $"{PlatformInfo.Name(s.Platform)} could not be scanned."));
                }
            })));
            int added = 0, removed = 0;
            var warnings = new List<string>();
            // The same game can be reported twice, e.g. a Ubisoft game bought on Steam. The store it was bought from wins.
            var claimed = only is null ? new List<string>() : _games.Where(g => g.Platform != only && g.Installed && g.InstallDir is not null && Rank(g.Platform) < Rank(only.Value)).Select(g => g.InstallDir!).ToList();
            foreach (var (platform, r) in results.OrderBy(r => Rank(r.Platform)))
            {
                if (r.Warning is not null) warnings.Add(r.Warning);
                lock (_launchers) { if (r.Launcher is { } l) _launchers[platform] = l; else if (r.Warning is null) _launchers.Remove(platform); }
                var games = r.Games.Where(g => g.InstallDir is null || platform is GamePlatform.Minecraft or GamePlatform.Prism
                    || !claimed.Any(c => SafeIo.IsInside(g.InstallDir, c) || string.Equals(Trim(c), Trim(g.InstallDir), StringComparison.OrdinalIgnoreCase))).ToList();
                claimed.AddRange(games.Select(g => g.InstallDir).OfType<string>().Where(d => d.Length > 3));
                var m = _store.Merge(platform, games, r.Warning is null);
                added += m.Added;
                removed += m.Uninstalled;
            }
            _games = Wanted();
            LastWarnings = warnings;
            LastScanUtc = DateTime.UtcNow;
            var fresh = _games.Where(g => !before.Contains(g.Id)).ToList();
            _log.Info($"Library scan: {added} added, {removed} no longer installed, {warnings.Count} warnings");
            if (announce && fresh.Count > 0) NewGamesFound?.Invoke(fresh);
            return new ScanReport(added, removed, warnings, fresh);
        }
        finally { Scanning = false; _scanGate.Release(); Changed?.Invoke(); }
        static string Trim(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
    }

    private static int Rank(GamePlatform p) => p switch { GamePlatform.Steam => 0, GamePlatform.Epic => 1, GamePlatform.Xbox => 2, GamePlatform.Gog => 3, GamePlatform.Prism => 4, GamePlatform.Minecraft => 5, GamePlatform.Other => 99, _ => 10 };

    /// <summary>Also run now and then, for folders that came later, such as a new Steam library, and for watchers that Windows ended.</summary>
    private void StartWatching(bool first = false)
    {
        _watched = DateTime.UtcNow;
        lock (_watchers)
        {
            foreach (var f in _broken) if (_watchers.Remove(f, out var w)) w.Dispose();
            _broken.Clear();
        }
        foreach (var s in _scanners.Where(s => !_settings.Current.DisabledPlatforms.Contains(s.Platform.ToString())))
        {
            IReadOnlyList<string> folders;
            try { folders = s.WatchFolders; } catch (Exception e) when (SafeIo.IsExpected(e)) { continue; }
            foreach (var f in folders)
            {
                lock (_watchers)
                try
                {
                    if (_stop.IsCancellationRequested || !_settings.Current.WatchLibraries || _watchers.ContainsKey(f)) continue;
                    var w = new FileSystemWatcher(f) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, IncludeSubdirectories = false };
                    void Queue(object _, FileSystemEventArgs e) => Due(f, s.Platform);
                    w.Created += Queue; w.Deleted += Queue; w.Renamed += Queue;
                    // Too many changes at once, or the folder went away: something was missed, so look again and watch anew.
                    w.Error += (_, e) => { _log.Error("Watching " + f, e.GetException()); lock (_watchers) if (_watchers.GetValueOrDefault(f) == w) _broken.Add(f); Due(f, s.Platform); };
                    _watchers[f] = w;
                    w.EnableRaisingEvents = true;
                    if (!first) Due(f, s.Platform);
                }
                catch (Exception e) when (SafeIo.IsExpected(e)) { if (_watchers.Remove(f, out var bad)) bad.Dispose(); _log.Error("Watching " + f, e); }
            }
        }
    }

    private void Due(string key, GamePlatform p) { lock (_due) _due[key] = (p, DateTime.UtcNow.AddSeconds(4)); }

    public void RestartWatching()
    {
        lock (_watchers) { foreach (var w in _watchers.Values) w.Dispose(); _watchers.Clear(); }
        if (_settings.Current.WatchLibraries) Task.Run(() => StartWatching(first: true));
    }

    // ---------- running games ----------

    private sealed class Session { public required Game Game; public DateTime Start; public required PlayClock Clock; public long Row; public HashSet<int> Pids = []; public DateTime LastSeen, LastSaved; public TimeSpan Played; public int Reminded = -1; }
    private readonly Dictionary<long, Session> _sessions = [];
    private readonly Dictionary<int, (long Created, long? GameId)> _known = [];
    private List<Game>? _knownFor;
    public IReadOnlyList<RunningGame> Running { get; private set; } = [];

    /// <summary>Set while the window is hidden or a game has the PC's attention.</summary>
    public bool Quiet { get; set; }

    private async Task TrackLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                try
                {
                    Track();
                    // Playtime does not need better than a few seconds, and every look costs a list of all programs.
                    timer.Period = TimeSpan.FromSeconds(Quiet ? 8 : 4);
                    List<GamePlatform> ready;
                    lock (_due)
                    {
                        var hits = _due.Where(d => d.Value.Due <= DateTime.UtcNow).ToList();
                        hits.ForEach(h => _due.Remove(h.Key));
                        ready = [.. hits.Select(h => h.Value.Platform).Distinct()];
                    }
                    foreach (var p in ready) await ScanAsync(p, announce: true);
                    bool broken;
                    lock (_watchers) broken = _broken.Count > 0;
                    if (_settings.Current.WatchLibraries && DateTime.UtcNow - _watched > (broken ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(5))) StartWatching();
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { _log.Error("Library tracking", e); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private static readonly string[] Helpers = ["crash", "redist", "vcredist", "dxsetup", "setup", "install", "unins", "easyanticheat", "battleye", "beservice", "launcherpatcher", "cefprocess", "webhelper", "updater"];

    /// <summary>Runs one step of what follows a change. A fault in one listener must not stop the others or leave a game shown as running.</summary>
    private void Safe(Action a)
    {
        try { a(); } catch (Exception e) when (e is not OutOfMemoryException) { _log.Error("After a change in the running games", e); }
    }

    private readonly object _tracking = new();
    private bool _closed; // guarded by _tracking
    private void Track()
    {
        // Listeners are told once the lock is free again: they may wait for the window, and the window may be waiting to close.
        var tell = new List<Action>();
        lock (_tracking) { if (_closed) return; Track(tell); }
        tell.ForEach(Safe);
    }

    private void Track(List<Action> tell)
    {
        var now = DateTime.UtcNow;
        var list = ProcessList.Read();
        var alive = new HashSet<int>(list.Count);
        var games = _games;
        var awake = Awake.Now;
        // A program that belonged to no game may belong to one now: the library has changed since.
        if (_knownFor != games) { foreach (var pid in _known.Where(k => k.Value.GameId is null).Select(k => k.Key).ToList()) _known.Remove(pid); _knownFor = games; }
        foreach (var p in list)
        {
            alive.Add(p.Pid);
            if (_known.TryGetValue(p.Pid, out var k) && k.Created == p.CreateTime) continue;
            var id = Match(p, games, out var unread);
            // A program that has only just started may not tell yet where it lies. Ask again on the next look, but not for ever: some never tell.
            if (unread && p.CreateTime > 0 && now - DateTime.FromFileTimeUtc(p.CreateTime) < TimeSpan.FromSeconds(30)) _known.Remove(p.Pid);
            else _known[p.Pid] = (p.CreateTime, id);
        }
        foreach (var gone in _known.Keys.Where(k => !alive.Contains(k)).ToList()) _known.Remove(gone);

        var changed = false;
        foreach (var g in _known.Where(k => k.Value.GameId is not null).GroupBy(k => k.Value.GameId!.Value))
        {
            if (!_sessions.TryGetValue(g.Key, out var s))
            {
                if (games.FirstOrDefault(x => x.Id == g.Key) is not { } game) continue;
                // A game that was already running when SleekHub opened counts from its real start.
                var start = g.Min(x => x.Value.Created) is > 0 and var ft ? DateTime.FromFileTimeUtc(ft) : now;
                if (start > now || now - start > TimeSpan.FromHours(48)) start = now;
                _sessions[g.Key] = s = new Session { Game = game, Start = start, Clock = new PlayClock(now - start, awake), LastSaved = now };
                if (_settings.Current.TrackPlaytime) Safe(() => _sessions[g.Key].Row = _store.BeginSession(g.Key, start));
                _log.Info($"Now playing {game.Title}");
                changed = true;
            }
            var pids = g.Select(x => x.Key).ToHashSet();
            if (!pids.SetEquals(s.Pids)) { s.Pids = pids; changed = true; }
            s.LastSeen = now;
            var played = s.Played = s.Clock.At(awake);
            if (_settings.Current.BreakReminderMinutes is > 0 and var every)
            {
                var n = (int)(played.TotalMinutes / every);
                if (s.Reminded >= 0 && n > s.Reminded) foreach (var h in BreakDue?.GetInvocationList() ?? []) tell.Add(() => ((Action<Game, TimeSpan>)h)(s.Game, played));
                s.Reminded = n; // a first look, or a changed interval, only sets the starting point
            }
            else s.Reminded = -1;
            if (s.Row != 0 && now - s.LastSaved > TimeSpan.FromSeconds(60)) { Safe(() => _store.UpdateSession(s.Row, played)); s.LastSaved = now; }
        }
        var ended = new List<Action>();
        // Many games hand over from a launcher process to the real one; wait before calling it finished.
        foreach (var s in _sessions.Values.Where(s => now - s.LastSeen > TimeSpan.FromSeconds(12)).ToList())
        {
            _sessions.Remove(s.Game.Id);
            var length = s.Played;
            if (s.Row != 0) Safe(() => _store.UpdateSession(s.Row, length));
            changed = true;
            _log.Info($"Finished {s.Game.Title} after {Format.Playtime(length)}");
            Safe(() => EndProfile(s.Game.Id));
            ended.Add(Reload);
            foreach (var h in SessionEnded?.GetInvocationList() ?? []) ended.Add(() => ((Action<Game, TimeSpan>)h)(s.Game, length));
            if (s.Game.Platform is GamePlatform.Prism or GamePlatform.Steam) lock (_due) _due["end:" + s.Game.Platform] = (s.Game.Platform, now.AddSeconds(6)); // pick up the launcher's own playtime
        }
        IReadOnlyList<long> late;
        lock (_plans) late = _plans.Before(now - TimeSpan.FromMinutes(5));
        foreach (var id in late) if (!_sessions.ContainsKey(id)) Safe(() => EndProfile(id)); // never appeared
        if (!changed) return;
        Running = [.. _sessions.Values.Select(s => new RunningGame(s.Game, s.Start, s.Pids, s.Clock))];
        foreach (var h in RunningChanged?.GetInvocationList() ?? []) tell.Add((Action)h);
        tell.AddRange(ended);
    }

    /// <param name="unread">Windows did not say enough about the program to tell.</param>
    private static long? Match(RawProcess p, List<Game> games, out bool unread)
    {
        unread = false;
        if (p.SessionId == 0 || p.Pid == Environment.ProcessId) return null;
        if (p.Name.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("java.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Every Minecraft instance runs the same javaw.exe; its command line names the instance folder.
            var cmd = ProcessList.CommandLineOf(p.Pid)?.Replace('/', '\\');
            if (cmd is null) { unread = true; return null; }
            return games.Where(g => g.Platform is GamePlatform.Prism or GamePlatform.Minecraft && g.InstallDir is { Length: > 4 } d && ContainsPath(cmd, d.Replace('/', '\\').TrimEnd('\\')))
                .OrderByDescending(g => g.InstallDir!.Length).FirstOrDefault()?.Id;
        }
        if (Helpers.Any(h => p.Name.Contains(h, StringComparison.OrdinalIgnoreCase))) return null;
        if (ProcessList.ImagePath(p.Pid) is not { } path) { unread = true; return null; }
        Game? best = null;
        foreach (var g in games)
        {
            if (!g.Installed || g.Platform is GamePlatform.Prism) continue;
            var hit = g.Platform is GamePlatform.Roblox or GamePlatform.Manual or GamePlatform.Other
                // Roblox Studio shares the player's folder, and a manual entry may sit in a folder with unrelated programs.
                ? g.ExePath is not null && (g.Platform == GamePlatform.Roblox ? Path.GetFileName(path).Equals("RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase) : path.Equals(g.ExePath, StringComparison.OrdinalIgnoreCase))
                : g.InstallDir is { Length: > 4 } d && SafeIo.IsInside(path, d) && !(g.Platform == GamePlatform.Minecraft && g.PlatformId == "java");
            if (hit && (best is null || (g.InstallDir?.Length ?? 0) > (best.InstallDir?.Length ?? 0))) best = g;
        }
        return best?.Id;
    }

    public static bool ContainsPath(string cmd, string dir)
    {
        for (var i = cmd.IndexOf(dir, StringComparison.OrdinalIgnoreCase); i >= 0; i = cmd.IndexOf(dir, i + 1, StringComparison.OrdinalIgnoreCase))
            if (i + dir.Length == cmd.Length || cmd[i + dir.Length] is '\\' or '"' or ' ') return true; // so "ATM9" is not mistaken for "ATM9 copy"
        return false;
    }

    // ---------- launching ----------

    private readonly PlanQueue _plans = new(); // also the lock for switching plans
    public event Action<Game, GameProfile>? Launched;

    /// <summary>Applies the game's profile and starts it. Throws <see cref="LaunchException"/> with a readable reason.</summary>
    public void Launch(Game g, LaunchSpec? variant = null)
    {
        var spec = variant ?? (g.Platform == GamePlatform.Roblox ? Refresh(g) : g.Launch);
        var profile = _store.Profile(g.Id);
        if (profile.PowerScheme is { } want)
        {
            try
            {
                lock (_plans)
                {
                    var now = Power.Active();
                    if (now != want)
                    {
                        // Written down first, so the old plan comes back even after a crash.
                        if (_settings.Current.PowerSchemeToRestore is null) _settings.Update(s => s.PowerSchemeToRestore = now);
                        Power.SetActive(want);
                    }
                    _plans.Add(g.Id, want, DateTime.UtcNow); // also when the plan is on already, because another game may have set it
                }
            }
            catch (System.ComponentModel.Win32Exception e) { _log.Error("Profile power plan", e); }
        }
        _log.Info($"Launching {g.Title}: {spec.Kind} {spec.Target} {CommandLine.Join(spec.Args)}");
        Efficiency.Set(false); // the game must not start under any limit SleekHub has put on itself
        try { GameLauncher.Launch(spec); }
        catch { if (Running.All(r => r.Game.Id != g.Id)) EndProfile(g.Id); throw; }
        Launched?.Invoke(g, profile);
    }

    // Roblox replaces its version folder on every update.
    private LaunchSpec Refresh(Game g) => g.Launch.Kind == LaunchKind.Uri || File.Exists(g.Launch.Target) ? g.Launch
        : _scanners.OfType<RobloxScanner>().FirstOrDefault()?.Scan(default).Games.FirstOrDefault()?.Launch ?? g.Launch;

    private void EndProfile(long gameId)
    {
        lock (_plans)
        {
            var (restore, next) = _plans.End(gameId);
            if (restore) RestorePowerPlan();
            else if (next is { } p)
                try { if (Power.Active() != p) Power.SetActive(p); }
                catch (System.ComponentModel.Win32Exception e) { _log.Error("Power plan of the game that is still open", e); }
        }
    }

    private void RestorePowerPlan()
    {
        if (_settings.Current.PowerSchemeToRestore is not { } old) return;
        try { Power.SetActive(old); _log.Info("Power plan restored after a game"); }
        catch (System.ComponentModel.Win32Exception e) { _log.Error("Restoring power plan", e); }
        _settings.Update(s => s.PowerSchemeToRestore = null);
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_watchers) { foreach (var w in _watchers.Values) w.Dispose(); _watchers.Clear(); }
        // Windows gives a closing app only seconds, so a slow look at the programs is not waited for without end.
        var mine = Monitor.TryEnter(_tracking, TimeSpan.FromSeconds(3));
        try
        {
            if (_closed) return; // both signing out and quitting end here
            _closed = true;
            Safe(() => { foreach (var s in _sessions.Values.ToArray()) if (s.Row != 0) Safe(() => _store.UpdateSession(s.Row, s.Clock.At(Awake.Now))); });
            lock (_plans) RestorePowerPlan();
        }
        finally { if (mine) Monitor.Exit(_tracking); }
    }
}
