using System.Text.Json;

namespace SleekHub.Core.Data;

public enum AppTheme { Dark, Light, System }

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public bool SidebarCollapsed { get; set; }
    public bool ReduceMotion { get; set; }
    /// <summary>Slower readings, no animation and a smaller picture cache.</summary>
    public bool SaveResources { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; }
    public string StartPage { get; set; } = "Home";

    public int MonitorIntervalMs { get; set; } = 1000;
    public bool PauseMonitoringWhenHidden { get; set; } = true;
    public HashSet<string> DashboardMetrics { get; set; } = [.. AllMetrics];
    /// <summary>Optional LibreHardwareMonitor web server; the only unprivileged way to get a CPU temperature.</summary>
    public bool ReadLibreHardwareMonitor { get; set; } = true;
    public int LibreHardwareMonitorPort { get; set; } = 8085;

    public bool NotifyGameSessions { get; set; } = true;
    public bool NotifyNewGames { get; set; } = true;
    public bool NotifyUpdates { get; set; } = true;

    /// <summary>Minutes of play between reminders. 0 is off.</summary>
    public int BreakReminderMinutes { get; set; }

    /// <summary>A system-wide shortcut such as "Ctrl+Alt+S". Null is off.</summary>
    public string? SearchHotkey { get; set; }

    /// <summary>Degrees that count as too hot while a game runs. 0 is off.</summary>
    public int WarnAboveDegrees { get; set; }
    public bool NotifyLowSpace { get; set; } = true;

    /// <summary>Off until the user turns it on: it asks Epic and Steam twice a day while SleekHub runs.</summary>
    public bool NotifyFreeGames { get; set; }
    /// <summary>Offers already announced, and offers the user has taken or does not want.</summary>
    public HashSet<string> FreeGamesTold { get; set; } = [];
    public HashSet<string> FreeGamesDone { get; set; } = [];
    /// <summary>Off until the user turns it on: it asks Steam for prices twice a day while SleekHub runs.</summary>
    public bool NotifyWishlist { get; set; }

    /// <summary>Off until the user turns it on: tells when an episode of a followed show airs.</summary>
    public bool NotifyAnime { get; set; }
    /// <summary>The same for series.</summary>
    public bool NotifySeries { get; set; }
    /// <summary>Off until the user turns it on: keeps a list of what is installed on this PC, on this PC only, to show what changed.</summary>
    public bool WatchChanges { get; set; }

    /// <summary>Opens the chosen launchers at a set time so they can update their games.</summary>
    public bool UpdateNight { get; set; }
    public int UpdateNightMinutes { get; set; } = 20 * 60;
    public HashSet<DayOfWeek> UpdateNightDays { get; set; } = [DayOfWeek.Friday];
    public HashSet<string> UpdateNightLaunchers { get; set; } = ["Steam"];
    public DateTime? UpdateNightLast { get; set; }

    public bool UseController { get; set; } = true;
    public bool ControllerTold { get; set; }

    public bool ScanOnStartup { get; set; } = true;
    public bool WatchLibraries { get; set; } = true;
    public bool TrackPlaytime { get; set; } = true;
    public bool DownloadArtwork { get; set; } = true;
    public HashSet<string> DisabledPlatforms { get; set; } = [];
    public string? PrismPath { get; set; }
    /// <summary>The user's CurseForge API key, encrypted for this Windows account.</summary>
    public string? CurseForgeKeyProtected { get; set; }
    public bool AllowBetaMods { get; set; }
    public bool BackUpWorldsAfterPlaying { get; set; }
    /// <summary>Puts the Sleek Host mod into every modpack, once each. A pack it was taken out of stays without it.</summary>
    public bool SleekHostInPacks { get; set; } = true;
    /// <summary>Folders of the packs already seen to, and the mod's version at that time.</summary>
    public Dictionary<string, string> SleekHostPacks { get; set; } = [];

    public bool CreateRestorePoints { get; set; } = true;
    public bool LookForUpdates { get; set; } = true;

    /// <summary>Set while a game profile has switched the power plan, so a crash cannot leave the PC on the wrong plan.</summary>
    public Guid? PowerSchemeToRestore { get; set; }

    public static readonly string[] AllMetrics = ["Cpu", "Gpu", "Ram", "CpuTemp", "GpuTemp", "Storage", "Network"];
}

public sealed class SettingsStore
{
    private readonly Database _db;
    private readonly Lock _gate = new();
    public AppSettings Current { get; }
    public event Action? Changed;

    public SettingsStore(Database db)
    {
        _db = db;
        using var c = db.Open();
        AppSettings? s = null;
        if (Database.Scalar(c, "SELECT value FROM settings WHERE key='app'") is string json)
        {
            try { s = JsonSerializer.Deserialize(json, Json.Default.AppSettings); } catch (JsonException) { /* fall back to defaults */ }
        }
        Current = s ?? new AppSettings();
        Current.MonitorIntervalMs = Math.Clamp(Current.MonitorIntervalMs, 500, 10000);
    }

    /// <summary>Reads everything again after a restored backup. The object stays the same, because the whole app holds on to it.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            using var c = _db.Open();
            if (Database.Scalar(c, "SELECT value FROM settings WHERE key='app'") is not string json) return;
            AppSettings? s;
            try { s = JsonSerializer.Deserialize(json, Json.Default.AppSettings); } catch (JsonException) { return; }
            if (s is null) return;
            s.MonitorIntervalMs = Math.Clamp(s.MonitorIntervalMs, 500, 10000);
            foreach (var p in typeof(AppSettings).GetProperties().Where(p => p is { CanRead: true, CanWrite: true })) p.SetValue(Current, p.GetValue(s));
        }
        Changed?.Invoke();
    }

    public void Update(Action<AppSettings> change)
    {
        lock (_gate)
        {
            change(Current);
            using var c = _db.Open();
            Database.Exec(c, "INSERT OR REPLACE INTO settings(key, value) VALUES('app', $v)", null, ("$v", JsonSerializer.Serialize(Current, Json.Default.AppSettings)));
        }
        Changed?.Invoke();
    }
}
