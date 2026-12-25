using System.Security.Cryptography;

namespace SleekHub.Core.Cleanup;

public sealed record DuplicateFile(string Path, DateTime ModifiedUtc);
/// <summary>Files with exactly the same contents, oldest first.</summary>
public sealed record DuplicateGroup(long Size, IReadOnlyList<DuplicateFile> Files)
{
    public long Wasted => Size * (Files.Count - 1);
}

/// <summary>
/// Finds identical files by comparing contents, not names. Read-only. App data, installed programs and games keep copies on purpose, so those are left out.
/// </summary>
public static class Duplicates
{
    public const long MinBytes = 1024 * 1024;
    private const int Probe = 64 * 1024;
    private static readonly HashSet<string> AppFiles = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".sys", ".ocx", ".pak", ".jar", ".mca", ".db", ".sqlite", ".lnk", ".url" };

    /// <param name="blocked">Gives a reason when a file must not be offered.</param>
    /// <param name="skip">Folders that belong to games or apps.</param>
    public static IReadOnlyList<DuplicateGroup> Find(string root, Func<string, string?> blocked, IEnumerable<string> skip, IProgress<string>? progress, CancellationToken ct)
    {
        var avoid = skip.Select(Path.GetFullPath).ToList();
        var bySize = new Dictionary<long, List<FileInfo>>();
        var stack = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
        var last = Environment.TickCount64;
        var seen = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        while (stack.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var e in dir.EnumerateFileSystemInfos("*", opts))
                {
                    if (e is DirectoryInfo d) { if (!e.Name.StartsWith('.') && !avoid.Any(a => e.FullName.Equals(a, StringComparison.OrdinalIgnoreCase) || SafeIo.IsInside(e.FullName, a)) && blocked(Path.Combine(e.FullName, "x")) is null) stack.Push(d); }
                    else if (e is FileInfo f)
                    {
                        seen++;
                        if (f.Length < MinBytes || AppFiles.Contains(f.Extension) || blocked(f.FullName) is not null) continue;
                        if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = [];
                        l.Add(f);
                    }
                }
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
            Tell($"{seen:N0} files looked at");
        }

        var groups = new List<DuplicateGroup>();
        var maybe = bySize.Where(g => g.Value.Count > 1).OrderByDescending(g => g.Key).ToList();
        long total = maybe.Sum(g => g.Key * g.Value.Count), read = 0;
        foreach (var (size, files) in maybe)
        {
            // The first and last bytes rule out most files that only share a size, so few are read in full.
            foreach (var near in files.GroupBy(f => Hash(f, true, ct)).Where(g => g.Key is not null && g.Count() > 1))
                foreach (var same in near.GroupBy(f => size <= Probe * 2 ? near.Key : Hash(f, false, ct)).Where(g => g.Key is not null && g.Count() > 1))
                    groups.Add(new DuplicateGroup(size, [.. same.Select(f => new DuplicateFile(f.FullName, f.LastWriteTimeUtc)).OrderBy(f => f.ModifiedUtc).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)]));
            read += size * files.Count;
            Tell($"Comparing, {100 * read / Math.Max(1, total)}%");
        }
        return [.. groups.OrderByDescending(g => g.Wasted)];

        void Tell(string s)
        {
            if (progress is null || Environment.TickCount64 - last < 200) return;
            last = Environment.TickCount64;
            progress.Report(s);
        }
    }

    /// <summary>Why this copy must stay for now, or null. Asked right before deleting, because files change after a scan.</summary>
    public static string? CannotRemove(DuplicateGroup g, IReadOnlySet<string> removing)
    {
        bool Same(DuplicateFile f) { try { var i = new FileInfo(f.Path); return i.Exists && i.Length == g.Size && i.LastWriteTimeUtc == f.ModifiedUtc; } catch (Exception e) when (SafeIo.IsExpected(e)) { return false; } }
        if (!g.Files.Any(f => !removing.Contains(f.Path) && Same(f))) return "the copy that would be left is gone or was changed since the scan";
        return g.Files.Any(f => removing.Contains(f.Path) && !Same(f)) ? "it was changed since the scan" : null;
    }

    private static string? Hash(FileInfo f, bool ends, CancellationToken ct)
    {
        try
        {
            using var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[ends ? Probe : 1 << 20];
            if (ends)
            {
                h.AppendData(buf, 0, s.ReadAtLeast(buf, buf.Length, false));
                s.Seek(-Math.Min(Probe, s.Length), SeekOrigin.End);
                h.AppendData(buf, 0, s.ReadAtLeast(buf, buf.Length, false));
            }
            else for (int n; (n = s.Read(buf)) > 0;) { ct.ThrowIfCancellationRequested(); h.AppendData(buf, 0, n); }
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { return null; }
    }
}
