using SleekHub.Core.Changes;

namespace SleekHub.Core.Cleanup;

public sealed class FolderNode(string path, FolderNode? parent)
{
    public string Path => path;
    public FolderNode? Parent => parent;
    public string Name => System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path;
    public long TotalBytes { get; internal set; }
    public long OwnBytes { get; internal set; }
    public int FileCount { get; internal set; }
    public List<FolderNode> Children { get; } = [];
}

public sealed record LargeFile(string Path, long Size, DateTime ModifiedUtc, string? LockedReason)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

public sealed record StorageScan(FolderNode Root, IReadOnlyList<LargeFile> LargestFiles, int InaccessibleFolders);
public sealed record StorageProgress(int Files, long Bytes, string Folder);

/// <summary>Measures a drive or folder. Read-only: deleting goes through the Recycle Bin and is decided elsewhere.</summary>
public sealed class StorageAnalyzer(KnownPaths paths)
{
    private const int KeepLargest = 200;
    public const long LargeFileBytes = 100L * 1024 * 1024;

    /// <summary>Files SleekHub will show but not delete, with the reason. Null when the user may remove it.</summary>
    public string? DeleteBlocked(string file)
    {
        if (SafetyPolicy.IsDriverRelated(file)) return "Driver file";
        if (SafeIo.IsInside(file, paths.WindowsDir)) return "Part of Windows";
        foreach (var d in new[] { paths.ProgramFiles, paths.ProgramFilesX86, paths.ProgramData })
            if (!string.IsNullOrEmpty(d) && SafeIo.IsInside(file, d)) return "Belongs to an installed app";
        var root = Path.GetPathRoot(Path.GetFullPath(file));
        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), root, StringComparison.OrdinalIgnoreCase)) return "System file";
        if (file.Contains(@"\System Volume Information\", StringComparison.OrdinalIgnoreCase) || file.Contains(@"\$", StringComparison.Ordinal)) return "System file";
        if (file.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase) || file.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase)) return "Part of a game";
        return null;
    }

    public StorageScan Scan(string rootPath, IProgress<StorageProgress>? progress, CancellationToken ct)
    {
        var root = new FolderNode(Path.GetFullPath(rootPath), null);
        var top = new PriorityQueue<(string Path, long Size, DateTime Mod), long>();
        int files = 0, denied = 0;
        long bytes = 0;
        var last = Environment.TickCount64;
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        var stack = new Stack<FolderNode>();
        var order = new List<FolderNode>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            ct.ThrowIfCancellationRequested();
            order.Add(node);
            try
            {
                foreach (var e in new DirectoryInfo(node.Path).EnumerateFileSystemInfos("*", opts))
                {
                    // Links would count the same data twice or loop forever. OneDrive placeholders are links too and take no space.
                    if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (e is DirectoryInfo d)
                    {
                        var child = new FolderNode(d.FullName, node);
                        node.Children.Add(child);
                        stack.Push(child);
                    }
                    else if (e is FileInfo f)
                    {
                        node.OwnBytes += f.Length;
                        node.FileCount++;
                        files++;
                        bytes += f.Length;
                        if (f.Length < LargeFileBytes) continue;
                        top.Enqueue((f.FullName, f.Length, f.LastWriteTimeUtc), f.Length);
                        if (top.Count > KeepLargest) top.Dequeue();
                    }
                }
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { denied++; }
            if (progress is not null && Environment.TickCount64 - last > 200)
            {
                last = Environment.TickCount64;
                progress.Report(new StorageProgress(files, bytes, node.Path));
            }
        }
        // Children always appear after their parent, so walking backwards sums bottom-up without recursion.
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var n = order[i];
            n.TotalBytes += n.OwnBytes;
            if (n.Parent is { } p) { p.TotalBytes += n.TotalBytes; p.FileCount += n.FileCount; }
            n.Children.Sort((a, b) => b.TotalBytes.CompareTo(a.TotalBytes));
        }
        var largest = new List<LargeFile>();
        while (top.TryDequeue(out var f, out _)) largest.Add(new LargeFile(f.Path, f.Size, f.Mod, DeleteBlocked(f.Path)));
        largest.Reverse();
        return new StorageScan(root, largest, denied);
    }
}
