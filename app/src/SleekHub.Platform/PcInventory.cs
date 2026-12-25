using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SleekHub.Core;
using SleekHub.Core.Monitoring;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace SleekHub.Platform;

/// <summary>Reads what is installed on this PC. Nothing here writes, and a driver is only ever asked for its version number.</summary>
public sealed partial class PcInventory(StartupApps startup, IAppLog log)
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall", Uninstall32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Every list that could be read. One that failed is missing rather than empty.</summary>
    public IReadOnlyDictionary<PcKind, IReadOnlyList<PcItem>> Read()
    {
        var d = new Dictionary<PcKind, IReadOnlyList<PcItem>>();
        void Try(PcKind k, Func<IReadOnlyList<PcItem>> f)
        {
            // No PC is without programs, so an empty list of them means the reading went wrong.
            try { var l = f(); if (l.Count > 0 || k is PcKind.Startup) d[k] = l; }
            catch (Exception e) when (e is not OutOfMemoryException) { log.Error($"Reading {k}", e); }
        }
        Try(PcKind.Program, Programs);
        Try(PcKind.StoreApp, StoreApps);
        Try(PcKind.Startup, () => [.. startup.List().Select(e => new PcItem(PcKind.Startup, $"{e.Location}|{e.Name}", e.Name, e.EnabledInWindows ? "on" : "off"))]);
        Try(PcKind.Windows, () => Windows() is { } w ? [w] : []);
        Try(PcKind.Driver, DisplayDrivers);
        return d;
    }

    private static List<PcItem> Programs()
    {
        var l = new List<PcItem>();
        foreach (var (hive, path, mark) in new[] { (Registry.LocalMachine, Uninstall, "pc"), (Registry.LocalMachine, Uninstall32, "pc32"), (Registry.CurrentUser, Uninstall, "me") })
        {
            using var k = hive.OpenSubKey(path);
            foreach (var id in k?.GetSubKeyNames() ?? [])
            {
                try
                {
                    using var p = k!.OpenSubKey(id);
                    // The same rules Windows' own list follows: no parts of Windows and no patches of something else.
                    if (p?.GetValue("DisplayName") is not string name || name.Trim().Length == 0 || p.GetValue("SystemComponent") is 1 || p.GetValue("ParentKeyName") is string { Length: > 0 }) continue;
                    l.Add(new(PcKind.Program, $"{mark}|{id}", name.Trim(), (p.GetValue("DisplayVersion") as string)?.Trim(), PcChanges.InstallDate(p.GetValue("InstallDate") as string)));
                }
                catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        return l;
    }

    private static List<PcItem> StoreApps()
    {
        var l = new List<PcItem>();
        foreach (var p in new PackageManager().FindPackagesForUserWithPackageTypes("", PackageTypes.Main))
        {
            try
            {
                if (p.IsFramework || p.IsResourcePackage || p.IsStub) continue;
                var v = p.Id.Version;
                string? name = null;
                DateTime? date = null;
                try { name = p.DisplayName; } catch (Exception e) when (e is not OutOfMemoryException) { }
                try { if (p.InstalledDate is { Year: > 2000 } i) date = i.UtcDateTime; } catch (Exception e) when (e is not OutOfMemoryException) { }
                l.Add(new(PcKind.StoreApp, p.Id.FamilyName, string.IsNullOrWhiteSpace(name) ? p.Id.Name : name, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", date));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
        return l;
    }

    private static PcItem? Windows()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        if (k?.GetValue("CurrentBuild") is not string build) return null;
        var v = k.GetValue("UBR") is int patch ? $"{build}.{patch}" : build;
        return new(PcKind.Windows, "build", "Windows", k.GetValue("DisplayVersion") is string { Length: > 0 } d ? $"{d} ({v})" : v);
    }

    /// <summary>The version numbers Windows lists for display adapters.</summary>
    private static List<PcItem> DisplayDrivers()
    {
        var l = new List<PcItem>();
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var id in k?.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)) ?? [])
        {
            try
            {
                using var a = k!.OpenSubKey(id);
                if (a?.GetValue("DriverDesc") is string { Length: > 0 } name && a.GetValue("DriverVersion") is string { Length: > 0 } v) l.Add(new(PcKind.Driver, name, name, v));
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return l;
    }

    /// <summary>What Windows Update says it installed, newest first. Asking does not make it search or install anything. Null when it did not answer.</summary>
    public IReadOnlyList<PcItem>? UpdateHistory()
    {
        var l = new List<PcItem>();
        try
        {
            if (Type.GetTypeFromProgID("Microsoft.Update.Session") is not { } t || Activator.CreateInstance(t) is not { } session) return null;
            dynamic search = ((dynamic)session).CreateUpdateSearcher();
            int n = search.GetTotalHistoryCount();
            if (n == 0) return l;
            dynamic all = search.QueryHistory(0, Math.Min(n, 300));
            for (var i = 0; i < (int)all.Count; i++)
            {
                dynamic u = all.Item(i);
                string title = u.Title ?? "";
                // 1 is an installation; 2 and 3 mean it worked.
                if ((int)u.Operation != 1 || (int)u.ResultCode is not (2 or 3) || title.Length == 0 || Noise().IsMatch(title)) continue;
                l.Add(new(PcKind.Windows, $"{(string)u.UpdateIdentity.UpdateID}|{i}", title, null, DateTime.SpecifyKind((DateTime)u.Date, DateTimeKind.Utc)));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { log.Error("Reading the update history", e); return null; }
        return l;
    }
    // New virus definitions arrive several times a day, and Store apps have a list of their own.
    [GeneratedRegex(@"^[0-9A-Z]{12}-|Security Intelligence|Definition Update|KB2267602")] private static partial Regex Noise();
}
