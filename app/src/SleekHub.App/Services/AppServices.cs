using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using SleekHub.Core;
using SleekHub.Core.Changes;
using SleekHub.Core.Cleanup;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Monitoring;
using SleekHub.Core.Mods;
using SleekHub.Platform;

namespace SleekHub.App.Services;

/// <summary>Creates and owns everything long-lived, in dependency order. Plain construction keeps startup fast and easy to follow.</summary>
public sealed class AppServices : IAsyncDisposable
{
    public string DataDir { get; }
    public KnownPaths Paths { get; }
    public FileLog Log { get; }
    public SettingsStore Settings { get; }
    public Database Database { get; }
    public GameStore Games { get; }
    public PinStore Pins { get; }
    public ChangeEngine Changes { get; }
    public HardwareMonitor Monitor { get; }
    public LibraryService Library { get; }
    public ArtworkService Artwork { get; }
    public PrismService Prism { get; }
    public MinecraftTargets Minecraft { get; }
    public ModManager Mods { get; }
    public WorldBackups Worlds { get; }
    public GameSaves Saves { get; }
    public SteamScanner Steam { get; }
    public ModSets ModSets { get; }
    public StoreApps StoreApps { get; }
    public StartupApps Startup { get; }
    public FindingScanner NewFindingScanner() => new(Startup, StoreApps, Log);
    public Cleaner Cleaner { get; }
    public StorageAnalyzer Storage { get; }
    public SelfUpdate Updates { get; }
    public HttpClient Http { get; }
    public FreeGamesService FreeGames { get; }
    public Wishlist Wishlist { get; }
    public DriveLog DriveLog { get; }
    public PcInventory Inventory { get; }
    public SleekHub.Core.Monitoring.PcChanges PcChanges { get; }
    public Core.Anime.AnimeStore Anime { get; }
    public Core.Series.SeriesStore Series { get; }
    public Backlog Backlog { get; }
    public GameNight GameNight { get; }
    public Measurements Measurements { get; }
    public Skins Skins { get; }
    public LikedPictures LikedPictures { get; }
    public PlayLimits PlayLimits { get; }
    public KeyEdits KeyEdits { get; }
    public SleekHost SleekHost { get; }
    public SleekHub.Core.CounterStrike.CsFiles CounterStrike { get; }
    public SleekHub.Core.CounterStrike.CrosshairStore Crosshairs { get; }
    public ServerStore Servers { get; }
    public ServerRuns ServerRuns { get; }
    /// <summary>Two letters, such as DE. Shops use it to answer in the right currency.</summary>
    public static string Country { get; } = GetCountry();
    private static string GetCountry() { try { return new System.Globalization.RegionInfo(System.Globalization.CultureInfo.CurrentCulture.Name).TwoLetterISORegionName is { Length: 2 } c ? c : "US"; } catch (ArgumentException) { return "US"; } }
    public IReadOnlyList<JavaHome> Javas() => JavaFinder.Find(Paths, Prism.FindInstalls().Select(i => i.DataDir));
    public DialogService Dialogs { get; } = new();
    public ToastService Toasts { get; } = new();

    public static string Version { get; } = (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0").Split('+')[0];

    public AppServices(string? dataDir = null, KnownPaths? paths = null)
    {
        Paths = paths ?? KnownPaths.FromSystem();
        DataDir = dataDir ?? OwnFolder.In(Paths.LocalAppData, OwnFolder.DatabaseBefore);
        Log = new FileLog(Path.Combine(DataDir, "logs", "sleekhub.log"));
        Database = new Database(OwnFolder.Database(DataDir));
        Settings = new SettingsStore(Database);
        FreeGames = new FreeGamesService(this);
        Games = new GameStore(Database);
        Pins = new PinStore(Database);
        // Identifies the app and nothing else: no user or machine details.
        Http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(100) };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"SleekHub/{Version}");

        var reg = new RegistryReader();
        var safety = SafetyContext.FromSystem();
        Changes = new ChangeEngine(Database, new SystemOps(safety, Log), Settings, Log, safety);
        StoreApps = new StoreApps(Log);
        Startup = new StartupApps(safety, Log);
        Cleaner = new Cleaner(Paths);
        Storage = new StorageAnalyzer(Paths);
        Monitor = new HardwareMonitor(Settings, Log);
        Prism = new PrismService(reg, Paths, () => Settings.Current.PrismPath);
        Minecraft = new MinecraftTargets(Prism, Paths);
        Mods = new ModManager([new ModrinthSource(Http), new CurseForgeSource(Http, () => CurseForgeKey)], Http, Path.Combine(DataDir, "mod-backups"), Log);
        ModSets = new ModSets(Database);
        Worlds = new WorldBackups(Path.Combine(DataDir, "world-backups"), Log);
        Saves = new GameSaves(Database, Paths, Path.Combine(DataDir, "save-backups"), Log);
        Steam = new SteamScanner(reg, Paths);
        (Wishlist, Backlog, GameNight, Measurements) = (new Wishlist(Database), new Backlog(Database), new GameNight(Database), new Measurements(Database));
        Anime = new Core.Anime.AnimeStore(Database);
        Series = new Core.Series.SeriesStore(Database);
        DriveLog = new DriveLog(Database);
        (Inventory, PcChanges) = (new PcInventory(Startup, Log), new SleekHub.Core.Monitoring.PcChanges(Database));
        Skins = new Skins(Path.Combine(DataDir, "skins"));
        (LikedPictures, PlayLimits) = (new LikedPictures(Database), new PlayLimits(Database));
        KeyEdits = new KeyEdits(Path.Combine(DataDir, "key-backups"));
        SleekHost = new SleekHost(() => Assembly.GetExecutingAssembly().GetManifestResourceStream("sleek-host.jar")!, Path.Combine(DataDir, "sleek-host"));
        CounterStrike = new SleekHub.Core.CounterStrike.CsFiles(Steam, Path.Combine(DataDir, "cs2-settings"));
        Crosshairs = new SleekHub.Core.CounterStrike.CrosshairStore(Database);
        Servers = new ServerStore(Http, Path.Combine(DataDir, "servers"), Log);
        ServerRuns = new ServerRuns(Servers, Javas, Log);
        Artwork = new ArtworkService(Http, Games, Settings, Path.Combine(DataDir, "covers"), Log);
        Updates = new SelfUpdate(Http);
        Library = new LibraryService(Games, Settings,
        [
            Steam, new EpicScanner(reg, Paths), new GogScanner(reg, Paths), new XboxScanner(StoreApps, Paths, Log), new PrismScanner(Prism), new MinecraftScanner(Paths, StoreApps.AppId),
            new EaScanner(reg, Paths), new UbisoftScanner(reg), new BattleNetScanner(reg), new RiotScanner(Paths), new RockstarScanner(reg, Paths), new AmazonScanner(Paths), new ItchScanner(Paths), new RobloxScanner(reg, Paths),
            new WindowsKnownGamesScanner(reg, Paths, ProductName),
        ], Monitor, Log);
    }

    private static string? ProductName(string exe)
    {
        try { var v = FileVersionInfo.GetVersionInfo(exe); return string.IsNullOrWhiteSpace(v.ProductName) ? v.FileDescription : v.ProductName; }
        catch (Exception e) when (SafeIo.IsExpected(e)) { return null; }
    }

    /// <summary>Stored encrypted with Windows' per-user data protection, so the database file alone does not reveal it.</summary>
    public string? CurseForgeKey
    {
        get
        {
            if (Settings.Current.CurseForgeKeyProtected is not { Length: > 0 } p) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
        }
        set => Settings.Update(s => s.CurseForgeKeyProtected = string.IsNullOrWhiteSpace(value) ? null : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser)));
    }

    // SleekHub's own "start with Windows" choice: the documented Run value, for this user only, set only from Settings.
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool StartsWithWindows
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("SleekHub") is string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("SleekHub", $"\"{Environment.ProcessPath}\" --minimized"); else k.DeleteValue("SleekHub", false);
        }
    }

    /// <summary>Set by the app: closes this copy and opens the program at the same place again.</summary>
    public Action? Restart { get; set; }
    /// <summary>What the last look at the release page found.</summary>
    public Release? FoundUpdate { get; set; }
    public static Version VersionNumber { get; } = System.Version.Parse(Version.Split('-')[0]);
    public static bool IsUpdateProblem(Exception e) => e is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException or JsonException;

    /// <summary>Why SleekHub cannot put a new version in its own place right now, or null when it can.</summary>
    public string? WhyNotReplace()
    {
        if (Environment.ProcessPath is not { } exe || File.Exists(Path.ChangeExtension(exe, ".dll"))) return "This copy was built from source, so it cannot update itself.";
        if (Library.Running.Count > 0) return "Close your game first. SleekHub is still counting its playtime.";
        if (ServerRuns.Active.Any()) return "Stop your Minecraft server first.";
        return Dialogs.Current is not null ? "Finish what is open first." : null;
    }

    /// <summary>Downloads a new version and puts it in this one's place. The caller has asked the user, and restarts afterwards.</summary>
    public async Task InstallUpdateAsync(Release r, IProgress<double> progress, CancellationToken ct)
    {
        if (WhyNotReplace() is { } no) throw new IOException(no);
        var exe = Environment.ProcessPath!;
        var fresh = await Task.Run(() => Updates.FetchAsync(r, exe, progress, ct), ct);
        try
        {
            var v = FileVersionInfo.GetVersionInfo(fresh);
            if (v.ProductName != "SleekHub" || new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart) != r.Version) throw new IOException("The program in the download is not the version it says it is.");
            if (WhyNotReplace() is { } now) throw new IOException(now); // much can happen during a download
            SelfUpdate.Swap(exe, fresh);
            Log.Info($"Updated from {Version} to {r.Version}");
        }
        catch { try { File.Delete(fresh); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
    }

    /// <summary>The user's own choice from when the program was called SleekOS, carried over to the new name and place.</summary>
    public static void MoveStartEntry()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (k?.GetValue(OwnFolder.Before) is not string old || !old.Contains("SleekOS.exe", StringComparison.OrdinalIgnoreCase)) return;
        StartsWithWindows = true;
        k.DeleteValue(OwnFolder.Before, false);
    }

    private readonly object _filling = new();
    /// <summary>Names of the modpacks that just got the Sleek Host mod.</summary>
    public event Action<IReadOnlyList<string>>? PacksFilled;

    /// <summary>
    /// Every modpack gets the Sleek Host mod, unless the user turned that off. The official launcher's folder is left out: all its versions
    /// share one mods folder, so it is no pack. Packs that are being played are done after a later look at the library.
    /// </summary>
    public void FillPacks()
    {
        try
        {
            lock (_filling)
            {
                if (!Settings.Current.SleekHostInPacks) return;
                var playing = Library.Running.Select(r => r.Game.Id).ToHashSet();
                var packs = Library.Games.Where(g => g.Installed && !playing.Contains(g.Id) && (g.Platform == GamePlatform.Prism || g.Platform == GamePlatform.Minecraft && g.PlatformId != "java")).Select(Minecraft.Resolve).OfType<MinecraftTarget>().ToList();
                var before = Settings.Current.SleekHostPacks;
                var seen = new Dictionary<string, string>(before, StringComparer.OrdinalIgnoreCase);
                var added = SleekHost.Fill(packs, seen, Platform.Shell.MoveToRecycleBin, (t, e) => Log.Error($"Sleek Host for {t.Name}", e));
                if (seen.Count != before.Count || seen.Except(before).Any()) Settings.Update(s => s.SleekHostPacks = seen);
                if (added.Count == 0) return;
                Log.Info($"Sleek Host {SleekHost.Version} put into {string.Join(", ", added)}");
                PacksFilled?.Invoke(added);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Error("Sleek Host for the modpacks", e); }
    }
    /// <summary>The user took the mod out of this pack, so it is not put there again.</summary>
    public void KeepOut(MinecraftTarget t)
    {
        lock (_filling) Settings.Update(s => s.SleekHostPacks = new(s.SleekHostPacks, StringComparer.OrdinalIgnoreCase) { [t.GameDir] = SleekHost.Version });
    }

    public async ValueTask DisposeAsync()
    {
        Library.Dispose();
        await Monitor.DisposeAsync();
        Http.Dispose();
    }
}
