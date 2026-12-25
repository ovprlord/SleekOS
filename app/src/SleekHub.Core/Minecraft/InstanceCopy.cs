using SleekHub.Core.Mods;
using SleekHub.Core.Text;

namespace SleekHub.Core.Minecraft;

public enum CopyPart { Mods, ModSettings, ResourcePacks, Shaders, Servers, GameSettings }
/// <param name="Replaces">A file is already there. It is renamed and kept, never overwritten.</param>
public sealed record CopyItem(CopyPart Part, string From, string To, bool Replaces);

/// <summary>
/// Copies things from one installation to another. Mods, packs and mod settings the other one already has are left alone. Only the server
/// list and game settings, which are one file each, take the place of the old file, and that one is kept next to it.
/// </summary>
public static class InstanceCopy
{
    /// <summary>Mods are built for one loader and game version, so they only go where both are the same.</summary>
    public static bool ModsFit(MinecraftTarget from, MinecraftTarget to) => from.LoaderId is not null && from.LoaderId == to.LoaderId && from.MinecraftVersion is not null && from.MinecraftVersion == to.MinecraftVersion;

    public static IReadOnlyList<CopyItem> Plan(MinecraftTarget from, MinecraftTarget to, CancellationToken ct = default)
    {
        var list = new List<CopyItem>();
        if (Same(from.GameDir, to.GameDir)) return list;
        if (ModsFit(from, to))
        {
            var there = PrismService.ReadGameDir(to.GameDir, ct).Mods;
            var files = there.Select(m => Plain(m.FileName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // The same mod in another version would be a second copy, and the game refuses to start with two.
            var names = there.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var m in PrismService.ReadGameDir(from.GameDir, ct).Mods)
                if (files.Add(Plain(m.FileName)) && names.Add(m.Name)) list.Add(new(CopyPart.Mods, m.FilePath, Path.Combine(to.GameDir, "mods", m.FileName), false));
        }
        New(CopyPart.ModSettings, "config", true);
        New(CopyPart.ResourcePacks, "resourcepacks", false);
        New(CopyPart.Shaders, "shaderpacks", false);
        One(CopyPart.Servers, "servers.dat");
        One(CopyPart.GameSettings, "options.txt");
        return list;

        void New(CopyPart part, string folder, bool each)
        {
            var (a, b) = (Path.Combine(from.GameDir, folder), Path.Combine(to.GameDir, folder));
            // Packs go across whole; settings go file by file so existing ones stay.
            foreach (var f in each ? Files(a, ct) : SafeIo.Files(a).Concat(SafeIo.Dirs(a)))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(a, f);
                if (rel.StartsWith('.')) continue;
                var dest = Path.Combine(b, rel);
                if (!File.Exists(dest) && !Directory.Exists(dest)) list.Add(new(part, f, dest, false));
            }
        }
        void One(CopyPart part, string name)
        {
            var (a, b) = (Path.Combine(from.GameDir, name), Path.Combine(to.GameDir, name));
            if (File.Exists(a) && !Equal(a, b)) list.Add(new(part, a, b, File.Exists(b)));
        }
    }

    /// <returns>What could not be copied, in words. Everything else is in place.</returns>
    public static IReadOnlyList<string> Run(IReadOnlyList<CopyItem> items, MinecraftTarget to, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var bad = new List<string>();
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
        foreach (var i in items)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(i.To);
            progress?.Report("Copying " + name);
            try
            {
                if (!SafeIo.IsInside(i.To, to.GameDir)) throw new IOException("It would land outside the installation.");
                Directory.CreateDirectory(Path.GetDirectoryName(i.To)!);
                if (Directory.Exists(i.From))
                {
                    var isNew = !Directory.Exists(i.To);
                    try { CopyFolder(i.From, i.To, ct); }
                    // Half a pack would count as already there the next time.
                    catch { if (isNew && Directory.Exists(i.To)) Directory.Delete(i.To, true); throw; }
                }
                else
                {
                    var tmp = i.To + ".sleekhub-part";
                    string? kept = null;
                    try
                    {
                        File.Copy(i.From, tmp, true);
                        if (i.Replaces && File.Exists(i.To)) File.Move(i.To, kept = Path.Combine(Path.GetDirectoryName(i.To)!, $"{Path.GetFileNameWithoutExtension(name)} before {stamp}{Path.GetExtension(name)}"));
                        File.Move(tmp, i.To);
                    }
                    catch { if (kept is not null && File.Exists(kept) && !File.Exists(i.To)) File.Move(kept, i.To); File.Delete(tmp); throw; }
                }
                if (i.Part is CopyPart.Mods or CopyPart.ResourcePacks or CopyPart.Shaders && to.PrismIndex) PrismIndex.Copy(Path.GetDirectoryName(i.From)!, Path.GetDirectoryName(i.To)!, Plain(Path.GetFileName(i.From)));
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { bad.Add($"{name}: {e.Message}"); }
        }
        return bad;
    }

    private static string Plain(string f) => f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? f[..^".disabled".Length] : f;
    private static bool Same(string a, string b) => Path.GetFullPath(a).TrimEnd('\\', '/').Equals(Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static bool Equal(string a, string b)
    {
        try { return File.Exists(b) && new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)); }
        catch (Exception e) when (SafeIo.IsExpected(e)) { return false; }
    }

    // Linked folders are not followed: they can point anywhere, or in a circle.
    private static bool IsLink(string d) { try { return (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0; } catch (Exception e) when (SafeIo.IsExpected(e)) { return true; } }
    private static IEnumerable<string> Files(string dir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var f in SafeIo.Files(dir)) yield return f;
        foreach (var d in SafeIo.Dirs(dir)) if (!IsLink(d)) foreach (var f in Files(d, ct)) yield return f;
    }
    private static void CopyFolder(string a, string b, CancellationToken ct)
    {
        foreach (var f in Files(a, ct).ToList())
        {
            var to = Path.Combine(b, Path.GetRelativePath(a, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
    }
}
