using System.Text.Json;

namespace SleekHub.Core.Changes;

public sealed class SafetyException(string message) : Exception(message);

/// <summary>Folders the shortcut operation may use. All-users backups live under ProgramData, in a folder only administrators can write to.</summary>
public sealed record SafetyContext(string UserBackup, string MachineBackup, string UserStartup, string CommonStartup)
{
    public static SafetyContext FromSystem() => new(
        Path.Combine(OwnFolder.In(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), OwnFolder.DatabaseBefore), "StartupBackup"),
        Path.Combine(OwnFolder.In(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "StartupBackup"), "StartupBackup"),
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
}

public sealed record PolicyValue(RegRoot Root, string Key, string Name, string DocsUrl);

/// <summary>
/// The hard limits. Everything is deny-by-default: a change must match an allowlist here or it cannot run, no matter which screen asked for it.
/// The elevated helper runs the same checks again on its side.
/// </summary>
public static class SafetyPolicy
{
    private const StringComparison Ic = StringComparison.OrdinalIgnoreCase;

    // ---------- drivers ----------

    /// <summary>
    /// Words that identify graphics, chipset, audio, input and network driver software. Anything matching is left alone everywhere:
    /// startup entries, Store apps, services and cleanup.
    /// </summary>
    private static readonly string[] DriverMarkers =
    [
        "nvidia", "geforce", "nvcontainer", "nvdisplay", "nvbackend", "nvtray", "nvcpl", "nvtopps", "physx",
        "advancedmicrodevices", "amdradeon", "radeon", "amdrsserv", "atieclxx", "amd software", "amdnoisesuppression", "amdow", "amd external",
        "igfx", "intelgraphics", "intel(r) graphics", "intelarc", "arccontrol", "intel graphics", "intelgraphicsexperience", "appup.intel",
        "realtek", "rtkaud", "rthdv", "ravcpl", "ravbg", "maxxaudio", "waves audio", "nahimic", "dolby", "dts", "thunderbolt",
        "synaptics", "syntp", "elantech", "etdctrl", "precision touchpad", "killernetwork", "intel wireless", "displaylink", "wacom", "chipset",
        @"\drivers\", "driverstore", "display driver", "graphics driver",
    ];

    public static bool IsDriverRelated(params string?[] texts)
    {
        foreach (var t in texts)
        {
            if (string.IsNullOrEmpty(t)) continue;
            var norm = t.Replace('/', '\\');
            foreach (var m in DriverMarkers)
            {
                // Very short markers must stand alone, otherwise "dts" would match unrelated words.
                if (m.Length <= 3 ? ContainsWord(norm, m) : norm.Contains(m, Ic)) return true;
            }
        }
        return false;
    }

    private static bool ContainsWord(string s, string w)
    {
        for (var i = s.IndexOf(w, Ic); i >= 0; i = s.IndexOf(w, i + 1, Ic))
        {
            var before = i == 0 || !char.IsLetterOrDigit(s[i - 1]);
            var after = i + w.Length >= s.Length || !char.IsLetterOrDigit(s[i + w.Length]);
            if (before && after) return true;
        }
        return false;
    }

    // ---------- security software ----------

    private static readonly string[] SecurityMarkers =
    [
        "securityhealth", "windows defender", "windowsdefender", "msmpeng", "mpcmdrun", "windows security", "sechealthui", "firewall",
        "malwarebytes", "bitdefender", "kaspersky", "norton", "mcafee", "avast", "avgui", "sophos", "crowdstrike", "sentinelone",
        "easyanticheat", "battleye", "vgtray", "vanguard", "faceit", "vgc.exe",
    ];

    public static bool IsSecurityRelated(params string?[] texts) =>
        texts.Any(t => !string.IsNullOrEmpty(t) && (SecurityMarkers.Any(m => t.Contains(m, Ic)) || ContainsWord(t, "eset")));

    /// <summary>Why a startup entry or app may not be changed, or null when it may.</summary>
    public static string? ProtectedReason(params string?[] texts) =>
        IsDriverRelated(texts) ? "Part of a hardware driver. SleekHub leaves drivers alone."
        : IsSecurityRelated(texts) ? "Security or anti-cheat software. SleekHub never disables it."
        : null;

    // ---------- registry ----------

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    public static bool IsRunKey(string key) => key.Equals(RunKey, Ic) || key.Equals(RunKey32, Ic);

    /// <summary>Policy values Microsoft documents publicly. No other registry value outside the Run keys can be written.</summary>
    public static readonly IReadOnlyList<PolicyValue> Policies =
    [
        new(RegRoot.CurrentUser, @"Software\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData", Csp("experience#allowtailoredexperienceswithdiagnosticdata")),
        new(RegRoot.CurrentUser, @"Software\Policies\Microsoft\Windows\CloudContent", "DisableThirdPartySuggestions", Csp("experience#allowthirdpartysuggestionsinwindowsspotlight")),
        new(RegRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", Csp("experience#allowwindowsconsumerfeatures")),
        new(RegRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding", Csp("experience#allowwindowstips")),
        new(RegRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy", Csp("privacy#disableadvertisingid")),
        new(RegRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", Csp("newsandinterests#allownewsandinterests")),
        new(RegRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", Csp("applicationmanagement#allowgamedvr")),
    ];

    public const string AppPrivacyKey = @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy";
    public const string BackgroundDenyList = "LetAppsRunInBackground_ForceDenyTheseApps";
    public static string BackgroundDocs => Csp("privacy#letappsruninbackground_forcedenytheseapps");

    private static string Csp(string area) => "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-" + area;

    // ---------- services / features / apps ----------

    /// <summary>Optional services. The only change ever offered is Automatic -> Manual, so Windows can still start them on demand.</summary>
    public static readonly IReadOnlyDictionary<string, (string Name, string Why)> OptionalServices =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Fax"] = ("Fax", "Only needed to send and receive faxes with a fax modem."),
            ["MapsBroker"] = ("Downloaded Maps Manager", "Keeps offline maps updated. Not needed unless an app uses offline maps."),
            ["WMPNetworkSvc"] = ("Windows Media Player Network Sharing", "Streams your media library to other devices on the network."),
            ["RetailDemo"] = ("Retail Demo Service", "Runs the demo mode used on display PCs in shops."),
            ["RemoteRegistry"] = ("Remote Registry", "Lets other computers on the network edit this PC's registry. Home PCs do not need it."),
        };

    public static readonly IReadOnlyDictionary<string, (string Name, string Why)> OptionalFeatures =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SMB1Protocol"] = ("SMB 1.0 file sharing", "An outdated, insecure file-sharing protocol that Microsoft recommends removing. Only very old network devices need it."),
            ["WorkFolders-Client"] = ("Work Folders client", "Syncs files with a company server that has Work Folders set up."),
            ["TelnetClient"] = ("Telnet client", "A legacy, unencrypted remote terminal."),
            ["TFTP"] = ("TFTP client", "A legacy file transfer tool for network equipment."),
            ["MicrosoftWindowsPowerShellV2Root"] = ("Windows PowerShell 2.0", "A deprecated engine kept for old scripts. Current PowerShell is not affected."),
            ["FaxServicesClientPackage"] = ("Windows Fax and Scan", "Only needed for faxing or its legacy scan window."),
            ["Printing-XPSServices-Features"] = ("Microsoft XPS Document Writer", "Prints to the little-used XPS format. Printing to PDF is not affected."),
        };

    /// <summary>Store packages that may never be removed: Windows itself, the Store, security, runtimes and what games depend on.</summary>
    private static readonly string[] ProtectedPackages =
    [
        "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.Services.Store", "Microsoft.DesktopAppInstaller", "Microsoft.SecHealthUI",
        "Microsoft.Windows.", "MicrosoftWindows.", "Windows.", "Microsoft.UI.", "Microsoft.VCLibs", "Microsoft.NET.", "Microsoft.WindowsAppRuntime",
        "Microsoft.WinAppRuntime", "Microsoft.DirectX", "Microsoft.AAD", "Microsoft.AccountsControl", "Microsoft.LockApp", "Microsoft.Win32WebViewHost",
        "Microsoft.MicrosoftEdge", "Microsoft.ECApp", "Microsoft.CredDialogHost", "Microsoft.AsyncTextService", "Microsoft.BioEnrollment",
        "Microsoft.Xbox", "Microsoft.GamingServices", "Microsoft.GamingApp", "Microsoft.HEIF", "Microsoft.HEVC", "Microsoft.VP9", "Microsoft.AV1",
        "Microsoft.Webp", "Microsoft.WebMedia", "Microsoft.RawImage", "Microsoft.MPEG2", "Microsoft.WindowsTerminal", "Microsoft.WindowsNotepad",
        "Microsoft.WindowsCalculator", "Microsoft.Paint", "Microsoft.ScreenSketch", "Microsoft.WindowsCamera", "Microsoft.ApplicationCompatibility",
        "Microsoft.LanguageExperiencePack", "Microsoft.4297127D64EC6", "Microsoft.MinecraftUWP", "c5e2524a-", "1527c705-", "E2A4F912-", "F46D4000-",
    ];

    /// <summary>Preinstalled apps that are safe to remove. An app not on this list is never offered.</summary>
    public static readonly IReadOnlyList<RemovableApp> RemovableApps =
    [
        new("Microsoft.BingNews", "Microsoft News", "News feed app.", true),
        new("Microsoft.BingWeather", "Weather", "Weather forecasts.", false),
        new("Microsoft.BingSearch", "Bing Search", "Adds Bing web results to Windows Search.", false),
        new("Microsoft.GetHelp", "Get Help", "Microsoft support chat. Some Windows troubleshooters open in it.", false),
        new("Microsoft.Getstarted", "Tips", "Introductory tips for Windows.", true),
        new("Microsoft.MicrosoftSolitaireCollection", "Solitaire & Casual Games", "Card games with adverts.", true),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 Copilot (Office hub)", "A shortcut to Microsoft 365 online. Installed Office apps are not affected.", true),
        new("Microsoft.People", "People", "Old contacts app.", true),
        new("Microsoft.WindowsFeedbackHub", "Feedback Hub", "Sends feedback to Microsoft.", true),
        new("Microsoft.WindowsMaps", "Windows Maps", "Discontinued maps app.", true),
        new("Microsoft.ZuneVideo", "Movies & TV", "Plays video files and purchased films.", false),
        new("Microsoft.MixedReality.Portal", "Mixed Reality Portal", "For discontinued Windows Mixed Reality headsets.", true),
        new("Microsoft.Microsoft3DViewer", "3D Viewer", "Views 3D model files.", true),
        new("Microsoft.3DBuilder", "3D Builder", "Prepares models for 3D printing.", true),
        new("Microsoft.Print3D", "Print 3D", "Old 3D printing app.", true),
        new("Microsoft.SkypeApp", "Skype", "Skype has been shut down.", true),
        new("Microsoft.Todos", "Microsoft To Do", "Task lists.", false),
        new("Microsoft.PowerAutomateDesktop", "Power Automate", "Desktop automation tool.", false),
        new("Microsoft.OutlookForWindows", "Outlook (new)", "Mail and calendar. Keep it if you read email in it.", false),
        new("Microsoft.Windows.DevHome", "Dev Home", "Discontinued developer dashboard.", true),
        new("Clipchamp.Clipchamp", "Clipchamp", "Video editor.", false),
        new("MSTeams", "Microsoft Teams", "Chat and meetings.", false),
        new("MicrosoftTeams", "Microsoft Teams (personal)", "The older personal version of Teams.", true),
        new("Microsoft.LinkedInforWindows", "LinkedIn", "Promotional LinkedIn shortcut.", true),
        new("7EE7776C.LinkedInforWindows", "LinkedIn", "Promotional LinkedIn shortcut.", true),
        new("king.com.", "Candy Crush and other King games", "Preinstalled promotional game.", true),
        new("Facebook.", "Facebook apps", "Preinstalled promotional app.", false),
        new("BytedancePte.Ltd.TikTok", "TikTok", "Preinstalled promotional app.", false),
        new("Disney.", "Disney+", "Preinstalled promotional app.", false),
        new("AmazonVideo.PrimeVideo", "Prime Video", "Preinstalled promotional app.", false),
        new("McAfeeWPSSparsePackage", "McAfee (promotion)", "", false) { NeverOffer = true },
    ];

    public static RemovableApp? FindRemovable(string packageName)
    {
        var a = RemovableApps.FirstOrDefault(r => !r.NeverOffer && (r.Package.EndsWith('.') ? packageName.StartsWith(r.Package, Ic) : packageName.Equals(r.Package, Ic)));
        if (a is null || IsDriverRelated(packageName) || IsSecurityRelated(packageName)) return null;
        // An exact catalogue entry (Dev Home) may sit under a protected prefix; prefix entries may not.
        return a.Package.EndsWith('.') && ProtectedPackages.Any(p => packageName.StartsWith(p, Ic)) ? null : a;
    }

    // ---------- validation ----------

    /// <summary>Throws <see cref="SafetyException"/> unless the change is on an allowlist.</summary>
    public static void Validate(ChangeOp op, SafetyContext ctx)
    {
        switch (op)
        {
            case RegistryValueOp r when IsRunKey(r.Key):
                if (r.New.Exists) Deny("SleekHub only removes startup entries, it never adds them.");
                if (string.IsNullOrEmpty(r.Name)) Deny("Missing startup entry name.");
                if (ProtectedReason(r.Name) is { } why) Deny(why);
                break;
            case RegistryValueOp r:
                if (!Policies.Any(p => p.Root == r.Root && p.Key.Equals(r.Key, Ic) && p.Name.Equals(r.Name, Ic))) Deny($"{r.Key}\\{r.Name} is not an approved setting.");
                if (!r.New.Exists || r.New.Kind != RegKind.DWord || r.New.Number is < 0 or > 2) Deny("Unexpected policy value.");
                break;
            case RegistryListOp l:
                if (l.Root != RegRoot.LocalMachine || !l.Key.Equals(AppPrivacyKey, Ic) || !l.Name.Equals(BackgroundDenyList, Ic)) Deny("That list is not an approved setting.");
                if (l.Item.Length is 0 or > 200 || !l.Item.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) Deny("Not a valid package family name.");
                if (ProtectedReason(l.Item) is { } lw) Deny(lw);
                if (ProtectedPackages.Any(p => l.Item.StartsWith(p, Ic))) Deny("That app is part of Windows.");
                break;
            case ServiceStartOp s:
                if (!OptionalServices.ContainsKey(s.Service)) Deny($"{s.Service} is not on the list of optional services.");
                if (s.Start != ServiceStart.Manual) Deny("Services may only be set to Manual.");
                break;
            case PowerSchemeOp p:
                if (p.Scheme == Guid.Empty) Deny("Invalid power plan.");
                break;
            case OptionalFeatureOp f:
                if (!OptionalFeatures.ContainsKey(f.Feature)) Deny($"{f.Feature} is not on the list of optional features.");
                break;
            case StartupShortcutOp s:
                var folder = s.AllUsers ? ctx.CommonStartup : ctx.UserStartup;
                if (folder.Length == 0 || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(s.Source)), Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), Ic)) Deny("That file is not in a Startup folder.");
                if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(s.Backup)), Path.GetFullPath(s.AllUsers ? ctx.MachineBackup : ctx.UserBackup), Ic)) Deny("Invalid backup location."); // directly in it, not in a folder someone added
                if (ProtectedReason(Path.GetFileName(s.Source)) is { } sw) Deny(sw);
                break;
            case RemoveAppOp a:
                if (FindRemovable(a.PackageName) is null || !a.PackageFullName.StartsWith(a.PackageName + "_", Ic) || !a.PackageFamilyName.StartsWith(a.PackageName + "_", Ic))
                    Deny($"{a.PackageName} is not on the list of removable apps.");
                break;
            default: Deny("Unknown change type."); break;
        }
    }

    /// <summary>The saved original comes from the side without administrator rights, so the elevated helper checks it as well before writing it.</summary>
    public static void ValidateUndo(ChangeOp op, string before)
    {
        try
        {
            switch (op)
            {
                case ServiceStartOp:
                    using (var d = JsonDocument.Parse(before))
                        if (d.RootElement.GetProperty("Start").GetInt32() is < (int)ServiceStart.Automatic or > (int)ServiceStart.Disabled) Deny("The saved start type is not one an ordinary service has.");
                    break;
                case RegistryValueOp r when IsRunKey(r.Key):
                    if (JsonSerializer.Deserialize<RegData>(before) is not { } v || v.Exists && (v.Kind is not (RegKind.String or RegKind.ExpandString) || string.IsNullOrWhiteSpace(v.Text))) Deny("The saved startup entry is not valid.");
                    break;
                case RegistryListOp:
                    if (JsonSerializer.Deserialize<RegData>(before) is not { } l || l.Exists && l.Kind != RegKind.MultiString) Deny("The saved list is not valid.");
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { Deny("The saved original value is damaged."); }
    }

    private static void Deny(string why) => throw new SafetyException(why);
}

/// <param name="Package">Exact package name, or a publisher prefix when it ends with a dot.</param>
public sealed record RemovableApp(string Package, string Name, string Description, bool Recommended)
{
    public bool NeverOffer { get; init; }
}
