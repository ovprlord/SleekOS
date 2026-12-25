using SleekHub.Core.Changes;

namespace SleekHub.Core.Cleanup;

public sealed record CleanupTarget(string Id, string Name, string Description, IReadOnlyList<string> Roots, TimeSpan MinAge, bool Recommended, string? BusyProcess = null);
public sealed record CleanupFile(string Path, long Size);
public sealed record CleanupScan(CleanupTarget Target, IReadOnlyList<CleanupFile> Files, long TotalBytes);
public sealed record CleanupOutcome(CleanupTarget Target, int Deleted, long FreedBytes, int Skipped, IReadOnlyList<string> SkippedSamples);

/// <summary>
/// Clears known cache folders only. Targets are a fixed list of folders apps rebuild on their own; documents, downloads and pictures
/// are not reachable from here, links are never followed, and graphics driver and shader caches are deliberately left out.
/// </summary>
public sealed class Cleaner(KnownPaths paths)
{
    public IReadOnlyList<CleanupTarget> Targets()
    {
        var l = paths.LocalAppData;
        var r = paths.RoamingAppData;
        var day = TimeSpan.FromDays(1);
        var list = new List<CleanupTarget>
        {
            new("temp", "Temporary files", "Leftovers from installers and apps, older than one day.", [paths.Temp], day, true),
            new("reports", "Crash dumps and error reports", "Diagnostic files saved when an app crashed.", [Path.Combine(l, "CrashDumps"), Path.Combine(l, "Microsoft", "Windows", "WER", "ReportArchive"), Path.Combine(l, "Microsoft", "Windows", "WER", "ReportQueue")], day, true),
            new("chrome", "Google Chrome cache", "Copies of web pages. Passwords, history and logins are kept.", Chromium(Path.Combine(l, "Google", "Chrome", "User Data")), TimeSpan.Zero, false, "chrome"),
            new("edge", "Microsoft Edge cache", "Copies of web pages. Passwords, history and logins are kept.", Chromium(Path.Combine(l, "Microsoft", "Edge", "User Data")), TimeSpan.Zero, false, "msedge"),
            new("brave", "Brave cache", "Copies of web pages. Passwords, history and logins are kept.", Chromium(Path.Combine(l, "BraveSoftware", "Brave-Browser", "User Data")), TimeSpan.Zero, false, "brave"),
            new("firefox", "Firefox cache", "Copies of web pages. Passwords, history and logins are kept.", [.. SafeIo.Dirs(Path.Combine(l, "Mozilla", "Firefox", "Profiles")).Select(p => Path.Combine(p, "cache2"))], TimeSpan.Zero, false, "firefox"),
            new("discord", "Discord cache", "Images and media Discord has already shown you.", [Path.Combine(r, "discord", "Cache"), Path.Combine(r, "discord", "Code Cache")], TimeSpan.Zero, false, "Discord"),
            new("steam", "Steam web cache", "Store and community pages. Games and library art are kept.", [Path.Combine(l, "Steam", "htmlcache", "Cache"), Path.Combine(l, "Steam", "htmlcache", "Default", "Cache")], TimeSpan.Zero, false, "steam"),
            new("epic", "Epic Games web cache", "Store pages. Games are not affected.", [.. SafeIo.Dirs(Path.Combine(l, "EpicGamesLauncher", "Saved")).Where(d => Path.GetFileName(d).StartsWith("webcache", StringComparison.OrdinalIgnoreCase))], TimeSpan.Zero, false, "EpicGamesLauncher"),
        };
        return [.. list.Select(t => t with { Roots = [.. t.Roots.Where(IsAllowedRoot)] }).Where(t => t.Roots.Count > 0)];
    }

    private static IReadOnlyList<string> Chromium(string userData) =>
        [.. SafeIo.Dirs(userData).Where(d => Path.GetFileName(d) == "Default" || Path.GetFileName(d).StartsWith("Profile ", StringComparison.Ordinal))
            .SelectMany(p => new[] { Path.Combine(p, "Cache"), Path.Combine(p, "Code Cache") })];

    /// <summary>
    /// Every root must be a real folder (not a link) inside AppData or be the user's Temp folder itself, and must not belong to a driver.
    /// </summary>
    public bool IsAllowedRoot(string root)
    {
        try
        {
            if (!Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return false;
            if (SafetyPolicy.IsDriverRelated(root) || Path.GetFileName(root.TrimEnd('\\', '/')).Equals("D3DSCache", StringComparison.OrdinalIgnoreCase)) return false;
            var isTemp = string.Equals(Trim(root), Trim(paths.Temp), StringComparison.OrdinalIgnoreCase);
            // A TEMP variable pointed somewhere odd (a drive root, the profile, Documents) must not turn into a wipe of that place.
            if (isTemp) return Path.GetFileName(Trim(root)) is { } n && (n.Equals("Temp", StringComparison.OrdinalIgnoreCase) || n.Equals("tmp", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(Path.GetDirectoryName(Trim(root))) is { } parent && parent.Equals("Temp", StringComparison.OrdinalIgnoreCase));
            return SafeIo.IsInside(root, paths.LocalAppData) || SafeIo.IsInside(root, paths.RoamingAppData);
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { return false; }
        static string Trim(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
    };

    public CleanupScan Scan(CleanupTarget t, CancellationToken ct)
    {
        var files = new List<CleanupFile>();
        long total = 0;
        var cutoff = DateTime.UtcNow - t.MinAge;
        foreach (var root in t.Roots.Where(IsAllowedRoot))
        {
            try
            {
                foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", Walk))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        // Both times matter: an extracted file can carry an old write time but have been created just now.
                        if (t.MinAge > TimeSpan.Zero && (f.LastWriteTimeUtc > cutoff || f.CreationTimeUtc > cutoff)) continue;
                        if (SafetyPolicy.IsDriverRelated(f.FullName)) continue;
                        files.Add(new CleanupFile(f.FullName, f.Length));
                        total += f.Length;
                    }
                    catch (Exception e) when (SafeIo.IsExpected(e)) { }
                }
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
        return new CleanupScan(t, files, total);
    }

    /// <summary>Deletes exactly the files that were shown in the scan. Files in use are skipped and reported.</summary>
    public CleanupOutcome Clean(CleanupScan scan, IProgress<double>? progress, CancellationToken ct)
    {
        int ok = 0, skipped = 0;
        long freed = 0;
        var samples = new List<string>();
        var roots = scan.Target.Roots.Where(IsAllowedRoot).ToList();
        for (var i = 0; i < scan.Files.Count; i++)
        {
            if (ct.IsCancellationRequested) break;
            var f = scan.Files[i];
            try
            {
                if (!roots.Any(r => SafeIo.IsInside(f.Path, r)) || PathHasLink(f.Path, roots)) throw new IOException("Outside the cleanup folder.");
                if (!File.Exists(f.Path)) continue;
                File.Delete(f.Path);
                ok++;
                freed += f.Size;
            }
            catch (Exception e) when (SafeIo.IsExpected(e))
            {
                skipped++;
                if (samples.Count < 5) samples.Add($"{f.Path} ({(e is UnauthorizedAccessException ? "no permission" : "in use")})");
            }
            if (i % 200 == 0) progress?.Report((double)i / scan.Files.Count);
        }
        foreach (var r in roots) RemoveEmptyDirs(r, scan.Target.MinAge);
        return new CleanupOutcome(scan.Target, ok, freed, skipped, samples);
    }

    /// <summary>A folder could have been swapped for a junction between scan and delete; check the whole path again.</summary>
    private static bool PathHasLink(string file, List<string> roots)
    {
        var root = roots.First(r => SafeIo.IsInside(file, r));
        for (var d = Path.GetDirectoryName(file); d is not null && SafeIo.IsInside(d, root); d = Path.GetDirectoryName(d))
            if (File.GetAttributes(d).HasFlag(FileAttributes.ReparsePoint)) return true;
        return false;
    }

    private static void RemoveEmptyDirs(string root, TimeSpan minAge)
    {
        var cutoff = DateTime.UtcNow - minAge;
        try
        {
            foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", Walk).OrderByDescending(d => d.FullName.Length).ToList())
            {
                try { if (d.CreationTimeUtc <= cutoff && !d.EnumerateFileSystemInfos().Any()) d.Delete(false); }
                catch (Exception e) when (SafeIo.IsExpected(e)) { }
            }
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { }
    }
}
