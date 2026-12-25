using System.Diagnostics;
using Microsoft.Win32;

namespace SleekHub.Platform;

/// <summary>Opens a page in the user's own browser, where they are signed in. SleekHub never sees the page or the login.</summary>
public static class Browser
{
    // These four share one switch for a window without tabs and address bar.
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase) { "msedge.exe", "chrome.exe", "brave.exe", "vivaldi.exe" };

    /// <summary>The default browser when it can show a page as a plain window, otherwise null.</summary>
    public static string? AppWindow()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (k?.GetValue("ProgId") is not string id || id.Contains('\\')) return null;
            using var c = Registry.ClassesRoot.OpenSubKey(id + @"\shell\open\command");
            return Exe(c?.GetValue(null) as string) is { } exe && File.Exists(exe) ? exe : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    /// <summary>The program in a command such as "C:\…\chrome.exe" --single-argument %1, if it is one of the four.</summary>
    internal static string? Exe(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var c = command.Trim();
        var at = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        var exe = c[0] == '"' ? c[1..].Split('"')[0] : at > 0 ? c[..(at + 4)] : c;
        exe = Environment.ExpandEnvironmentVariables(exe);
        return Path.IsPathFullyQualified(exe) && Known.Contains(Path.GetFileName(exe)) ? exe : null;
    }

    /// <returns>True when it opened as a plain window.</returns>
    public static bool Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) throw new LaunchException("Only secure web pages are opened.");
        if (AppWindow() is not { } exe) { GameLauncher.OpenUri(u.AbsoluteUri); return false; }
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        psi.ArgumentList.Add("--app=" + u.AbsoluteUri);
        using var _ = Process.Start(psi);
        return true;
    }
}
