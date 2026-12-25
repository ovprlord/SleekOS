using System.IO.Compression;

namespace SleekHub.Core;

/// <summary>Packs a folder into a zip and unpacks it again, with the checks a backup needs: nothing half-written, nothing outside the folder.</summary>
public static class FolderZip
{
    /// <summary>Links are left out: they can lead anywhere, or in a circle.</summary>
    public static List<FileInfo> Files(string source) => [.. new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint })];

    /// <param name="stored">Extensions that are compressed already, where trying harder only burns processor time.</param>
    public static long Pack(string source, IReadOnlyList<FileInfo> files, string dest, string[]? stored = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var total = files.Sum(f => f.Length);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (new DriveInfo(Path.GetDirectoryName(Path.GetFullPath(dest))!).AvailableFreeSpace is var free && free < total + (200L << 20)) throw new IOException($"The drive has {Format.Bytes(free)} free, and this backup may need {Format.Bytes(total)}.");
        var tmp = dest + ".part";
        try
        {
            long done = 0;
            var shown = -1;
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
                foreach (var f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var e = zip.CreateEntry(Path.GetRelativePath(source, f.FullName).Replace('\\', '/'), stored?.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) == true ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                    if (f.LastWriteTime.Year is >= 1980 and <= 2107) e.LastWriteTime = f.LastWriteTime;
                    using (var i = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var o = e.Open()) i.CopyTo(o);
                    done += f.Length;
                    var pct = total == 0 ? 100 : (int)(100 * done / total);
                    if (pct / 5 != shown) { shown = pct / 5; progress?.Report($"Backing up, {pct}%"); }
                }
            using (var check = ZipFile.OpenRead(tmp)) if (check.Entries.Count != files.Count) throw new IOException("The backup did not come out complete.");
            File.Move(tmp, dest);
        }
        catch { try { File.Delete(tmp); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
        return total;
    }

    /// <summary>Unpacks into a new folder. If anything goes wrong the folder is removed again.</summary>
    public static void Unpack(string zipFile, string dest, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dest);
        try
        {
            using var zip = ZipFile.OpenRead(zipFile);
            foreach (var e in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var to = Path.GetFullPath(Path.Combine(dest, e.FullName));
                if (!SafeIo.IsInside(to, dest)) throw new InvalidDataException("The backup contains a file that points outside its folder.");
                if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(to); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                e.ExtractToFile(to);
            }
        }
        catch { try { Directory.Delete(dest, true); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
    }
}
