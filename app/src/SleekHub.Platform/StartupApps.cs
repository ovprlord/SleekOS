using System.Diagnostics;
using System.Security;
using Microsoft.Win32;
using SleekHub.Core;
using SleekHub.Core.Changes;
using SleekHub.Core.Games;

namespace SleekHub.Platform;

public sealed record StartupEntry(string Name, string? Command, string? ExePath, string? Publisher, string Location, bool EnabledInWindows, string? ProtectedReason, ChangeOp Op)
{
    public bool FileMissing => ExePath is not null && Path.IsPathFullyQualified(ExePath) && !File.Exists(ExePath);
}

/// <summary>
/// Lists what starts with Windows. Turning an entry off removes its documented Run value or moves its shortcut, after saving the original.
/// The undocumented StartupApproved values that Task Manager uses are read, so its choices show correctly, but never written.
/// </summary>
public sealed class StartupApps(SafetyContext safety, IAppLog log)
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public IReadOnlyList<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        FromKey(list, RegRoot.CurrentUser, Run, "Run", "Your account");
        FromKey(list, RegRoot.LocalMachine, Run, "Run", "All users");
        FromKey(list, RegRoot.LocalMachine, Run32, "Run32", "All users");
        FromFolder(list, safety.UserStartup, false);
        FromFolder(list, safety.CommonStartup, true);
        return [.. list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private void FromKey(List<StartupEntry> list, RegRoot root, string key, string approvedName, string where)
    {
        try
        {
            var hive = root == RegRoot.CurrentUser ? Registry.CurrentUser : Registry.LocalMachine;
            using var k = hive.OpenSubKey(key);
            if (k is null) return;
            foreach (var name in k.GetValueNames().Where(n => n.Length > 0))
            {
                var cmd = k.GetValue(name) as string;
                if (string.IsNullOrWhiteSpace(cmd)) continue;
                list.Add(Entry(name, cmd, ResolveExe(cmd), where, IsApproved(hive, approvedName, name), new RegistryValueOp(root, key, name, RegData.Missing)));
            }
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { log.Error("Reading startup entries", e); }
    }

    private void FromFolder(List<StartupEntry> list, string folder, bool all)
    {
        foreach (var f in SafeIo.Files(folder))
        {
            if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var link = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShellLink.Read(f) : null;
            var backup = StartupShortcutOp.FreeBackup(all ? safety.MachineBackup : safety.UserBackup, Path.GetFileName(f));
            list.Add(Entry(Path.GetFileNameWithoutExtension(f), link is { } l ? $"{l.Target} {l.Arguments}".Trim() : f, link?.Target ?? f, all ? "Startup folder (all users)" : "Startup folder",
                IsApproved(all ? Registry.LocalMachine : Registry.CurrentUser, "StartupFolder", Path.GetFileName(f)), new StartupShortcutOp(f, backup, all)));
        }
    }

    private static StartupEntry Entry(string name, string? cmd, string? exe, string where, bool enabled, ChangeOp op)
    {
        string? publisher = null, product = null;
        if (exe is not null && File.Exists(exe))
        {
            try { var v = FileVersionInfo.GetVersionInfo(exe); publisher = v.CompanyName?.Trim(); product = v.ProductName; }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
        return new StartupEntry(name, cmd, exe, string.IsNullOrEmpty(publisher) ? null : publisher, where, enabled, SafetyPolicy.ProtectedReason(name, cmd, publisher, product), op);
    }

    private static string? ResolveExe(string cmd)
    {
        var exe = CommandLine.Executable(Environment.ExpandEnvironmentVariables(cmd));
        if (exe is null || Path.IsPathFullyQualified(exe)) return exe;
        var sys = Path.Combine(Environment.SystemDirectory, exe);
        return File.Exists(sys) ? sys : exe;
    }

    private static bool IsApproved(RegistryKey hive, string kind, string name)
    {
        try
        {
            using var k = hive.OpenSubKey(Approved + kind);
            return k?.GetValue(name) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return true; }
    }
}
