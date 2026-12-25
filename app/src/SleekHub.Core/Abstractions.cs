namespace SleekHub.Core;

public enum RegRoot { CurrentUser, LocalMachine }

/// <summary>Read-only registry access. Kept behind an interface so launcher detection can be tested off Windows.</summary>
public interface IRegistryReader
{
    string? GetString(RegRoot root, string path, string name);
    IReadOnlyList<string> SubKeys(RegRoot root, string path);
    IReadOnlyList<string> ValueNames(RegRoot root, string path);
}

/// <summary>Well-known folders used during detection and cleanup.</summary>
public sealed record KnownPaths
{
    public required string LocalAppData { get; init; }
    public required string RoamingAppData { get; init; }
    public required string ProgramData { get; init; }
    public required string ProgramFiles { get; init; }
    public required string ProgramFilesX86 { get; init; }
    public required string UserProfile { get; init; }
    public required string Temp { get; init; }
    public required string WindowsDir { get; init; }
    public IReadOnlyList<string> FixedDriveRoots { get; init; } = [];

    public static KnownPaths FromSystem()
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        List<string> drives = [];
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady) drives.Add(d.RootDirectory.FullName); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return new KnownPaths
        {
            LocalAppData = F(Environment.SpecialFolder.LocalApplicationData),
            RoamingAppData = F(Environment.SpecialFolder.ApplicationData),
            ProgramData = F(Environment.SpecialFolder.CommonApplicationData),
            ProgramFiles = F(Environment.SpecialFolder.ProgramFiles),
            ProgramFilesX86 = F(Environment.SpecialFolder.ProgramFilesX86),
            UserProfile = F(Environment.SpecialFolder.UserProfile),
            Temp = Path.GetTempPath(),
            WindowsDir = F(Environment.SpecialFolder.Windows),
            FixedDriveRoots = drives,
        };
    }
}

public interface IAppLog
{
    void Info(string message);
    void Error(string message, Exception? ex = null);
}

/// <summary>Simple size-capped text log. Never throws: logging must not take the app down.</summary>
public sealed class FileLog(string path) : IAppLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private readonly Lock _gate = new();
    public string FilePath => path;

    public void Info(string message) => Write("INFO ", message);
    public void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}{Environment.NewLine}{ex}");

    private void Write(string level, string message)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public static class Format
{
    public static string Bytes(double bytes)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        var i = 0;
        while (bytes >= 1024 && i < u.Length - 1) { bytes /= 1024; i++; }
        return i == 0 ? $"{bytes:0} B" : bytes >= 100 ? $"{bytes:0} {u[i]}" : $"{bytes:0.0} {u[i]}";
    }

    public static string Rate(double bytesPerSec) => Bytes(bytesPerSec) + "/s";

    public static string Playtime(TimeSpan t) =>
        t <= TimeSpan.Zero ? "Not played yet" : t.TotalMinutes < 1 ? "Under a minute" : t.TotalHours < 1 ? $"{t.TotalMinutes:0} min" : t.TotalHours < 10 ? $"{t.TotalHours:0.0} h" : $"{t.TotalHours:N0} h";

    public static string Ago(DateTime? utc, DateTime? nowUtc = null)
    {
        if (utc is null) return "Never";
        var d = (nowUtc ?? DateTime.UtcNow) - utc.Value;
        if (d.TotalMinutes < 2) return "just now";
        if (d.TotalHours < 1) return $"{d.TotalMinutes:0} minutes ago";
        if (d.TotalHours < 2) return "1 hour ago";
        if (d.TotalDays < 1) return $"{d.TotalHours:0} hours ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 30) return $"{d.TotalDays:0} days ago";
        return utc.Value.ToLocalTime().ToString("d MMM yyyy");
    }

    public static string Count(int n, string singular, string? plural = null) => n == 1 ? $"1 {singular}" : $"{n:N0} {plural ?? singular + "s"}";
}

/// <summary>File-system helpers that treat "missing" and "not allowed" as empty rather than fatal.</summary>
/// <summary>
/// Before 0.17 the program was called SleekOS. Whoever used it then keeps their folders where they are: saved covers, backups and undo records
/// name them, and a folder that is never moved cannot be lost half way.
/// </summary>
public static class OwnFolder
{
    public const string Name = "SleekHub", Before = "SleekOS", DatabaseBefore = "sleekos.db";
    /// <param name="holds">What the old folder must contain to count.</param>
    public static string In(string parent, string holds) =>
        Path.Combine(parent, !Directory.Exists(Path.Combine(parent, Name)) && Path.Exists(Path.Combine(parent, Before, holds)) ? Before : Name);
    public static string Database(string folder) => Path.Combine(folder, File.Exists(Path.Combine(folder, DatabaseBefore)) ? DatabaseBefore : "sleekhub.db");
}

public static class SafeIo
{
    public static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException;

    /// <summary>Unpacks a stream whose real size is only known at the end. Throws <see cref="InvalidDataException"/> past the limit.</summary>
    public static byte[] ReadAtMost(Stream from, int max, int guess)
    {
        using var ms = new MemoryStream(Math.Min(guess, max));
        var buf = new byte[32768];
        int n;
        while ((n = from.Read(buf)) > 0)
        {
            if (ms.Length + n > max) throw new InvalidDataException("There is more in this file than it should hold.");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    public static string? ReadText(string path)
    {
        try
        {
            // Launchers keep some of these files open for writing, so share generously.
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            return r.ReadToEnd();
        }
        catch (Exception e) when (IsExpected(e)) { return null; }
    }

    public static string[] Files(string dir, string pattern = "*")
    {
        try { return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : []; }
        catch (Exception e) when (IsExpected(e)) { return []; }
    }

    public static string[] Dirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : []; }
        catch (Exception e) when (IsExpected(e)) { return []; }
    }

    /// <summary>True when <paramref name="path"/> is strictly inside <paramref name="root"/> after normalisation.</summary>
    public static bool IsInside(string path, string root)
    {
        try
        {
            var p = Path.GetFullPath(path);
            var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return p.Length > r.Length && p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (IsExpected(e)) { return false; }
    }

    public static string? FirstExisting(params string?[] files) => files.FirstOrDefault(f => !string.IsNullOrEmpty(f) && File.Exists(f));
}
