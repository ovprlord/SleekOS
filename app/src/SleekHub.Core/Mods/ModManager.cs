using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SleekHub.Core.Text;

namespace SleekHub.Core.Mods;

public sealed record BackupEntry(string OriginalPath, string BackupPath, string? InstalledPath);
/// <summary>One update run, with everything needed to put the old files back.</summary>
public sealed record UpdateBatch(string Id, DateTime AtUtc, string GameDir, IReadOnlyList<BackupEntry> Files);

/// <summary>
/// Installs and updates mods, resource packs and shaders. Files come only from the two sites' own download servers, are checked against
/// the published hash before they reach the game folder, and replaced versions are kept so an update can be rolled back.
/// </summary>
public sealed class ModManager(IReadOnlyList<IModSource> sources, HttpClient http, string backupRoot, IAppLog log)
{
    public IModSource Get(ModSource s) => sources.Single(x => x.Source == s);
    private static readonly string[] Hosts = ["cdn.modrinth.com", "edge.forgecdn.net", "mediafilez.forgecdn.net", "media.forgecdn.net"];
    private const long MaxDownload = 2L * 1024 * 1024 * 1024;

    // ---------- installing ----------

    /// <summary>Works out what installing a project involves, including required dependencies that are not there yet.</summary>
    public async Task<InstallPlan> PlanAsync(ModProject project, ContentKind kind, MinecraftTarget target, IReadOnlyCollection<KnownFile> installed, bool allowBeta, CancellationToken ct, ModFile? pick = null)
    {
        var queue = new Queue<(ModProject P, string? Version, bool Dep)>();
        queue.Enqueue((project, null, false));
        return await PlanAsync(Get(project.Source), queue, [], kind, target, installed, allowBeta, ct, pick);
    }

    /// <summary>What the installed mods need but do not have, going by the lists their authors published.</summary>
    /// <param name="ids">Ids that the mod files themselves ask for and that no file provides.</param>
    /// <param name="names">Names of every installed mod, so one that came from the other site is not added twice.</param>
    public async Task<InstallPlan> PlanMissingAsync(MinecraftTarget target, IReadOnlyCollection<KnownFile> installed, IReadOnlyCollection<string> names, bool allowBeta, CancellationToken ct, IReadOnlyCollection<string>? ids = null)
    {
        var steps = new List<InstallStep>();
        var problems = new List<string>();
        foreach (var g in installed.Where(k => !k.Path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)).GroupBy(k => k.Current.Source))
        {
            if (!Get(g.Key).Available) continue;
            var have = installed.Where(k => k.Current.Source == g.Key).Select(k => k.Current.ProjectId).ToHashSet();
            var need = g.SelectMany(k => k.Current.Requires).Where(d => !have.Contains(d.ProjectId)).DistinctBy(d => d.ProjectId).ToList();
            if (need.Count == 0) continue;
            var queue = new Queue<(ModProject P, string? Version, bool Dep)>();
            foreach (var p in await Get(g.Key).ProjectsAsync([.. need.Select(n => n.ProjectId)], ct))
                if (!Has(names, p.Title) && !steps.Any(s => s.Project.Title.Equals(p.Title, StringComparison.OrdinalIgnoreCase))) queue.Enqueue((p, need.First(n => n.ProjectId == p.Id).VersionId, true));
            var plan = await PlanAsync(Get(g.Key), queue, names, ContentKind.Mod, target, installed, allowBeta, ct, null);
            steps.AddRange(plan.Steps.Where(s => !steps.Any(x => x.File.FileName.Equals(s.File.FileName, StringComparison.OrdinalIgnoreCase))));
            problems.AddRange(plan.Problems);
        }
        // Mod files name what they need as well. On Modrinth a project's address is usually that same name, and only an exact match counts.
        if (ids is { Count: > 0 })
        {
            var src = Get(ModSource.Modrinth);
            var asked = ids.SelectMany(i => new[] { i, i.Replace('_', '-') }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<(ModProject P, string? Version, bool Dep)>();
            foreach (var p in await src.ProjectsAsync(asked, ct))
                if (asked.Contains(p.Slug) && !Has(names, p.Title) && !steps.Any(s => s.Project.Title.Equals(p.Title, StringComparison.OrdinalIgnoreCase))) queue.Enqueue((p, null, true));
            var plan = await PlanAsync(src, queue, names, ContentKind.Mod, target, installed, allowBeta, ct, null);
            steps.AddRange(plan.Steps.Where(s => !steps.Any(x => x.File.FileName.Equals(s.File.FileName, StringComparison.OrdinalIgnoreCase))));
            problems.AddRange(plan.Problems.Except(problems));
        }
        return new InstallPlan(steps, problems);
    }
    private static bool Has(IEnumerable<string> names, string title) => names.Any(n => n.Equals(title, StringComparison.OrdinalIgnoreCase));

    private static async Task<InstallPlan> PlanAsync(IModSource src, Queue<(ModProject P, string? Version, bool Dep)> queue, IReadOnlyCollection<string> names, ContentKind kind, MinecraftTarget target, IReadOnlyCollection<KnownFile> installed, bool allowBeta, CancellationToken ct, ModFile? pick)
    {
        var steps = new List<InstallStep>();
        var problems = new List<string>();
        var have = installed.Where(k => k.Current.Source == src.Source).Select(k => k.Current.ProjectId).ToHashSet();
        var seen = queue.Select(q => q.P.Id).ToHashSet();
        while (queue.TryDequeue(out var item))
        {
            ct.ThrowIfCancellationRequested();
            var files = await src.FilesAsync(item.P.Id, item.Dep ? ContentKind.Mod : kind, target, ct);
            // Prefer a full release; a pinned dependency version wins only if it suits this instance.
            var file = (item.Dep ? null : pick) ?? files.FirstOrDefault(f => f.VersionId == item.Version) ?? (allowBeta ? files.FirstOrDefault() : files.FirstOrDefault(f => f.Channel == ReleaseChannel.Release) ?? files.FirstOrDefault());
            if (file is null)
            {
                problems.Add($"{item.P.Title} has no version for {target.Loader ?? "Minecraft"} {target.MinecraftVersion}.");
                if (!item.Dep) break;
                continue;
            }
            if (file.Url is null) problems.Add($"{item.P.Title} can only be downloaded from its page, because its author does not allow other apps to download it.");
            steps.Add(new InstallStep(item.P, file, item.Dep ? ContentKind.Mod : kind, item.Dep));
            var need = file.Requires.Where(d => !have.Contains(d.ProjectId) && seen.Add(d.ProjectId)).ToList();
            if (need.Count == 0) continue;
            var projects = await src.ProjectsAsync([.. need.Select(n => n.ProjectId)], ct);
            foreach (var d in need)
            {
                // Quilt provides Fabric API through its own library, but Fabric API works there as well.
                if (projects.FirstOrDefault(p => p.Id == d.ProjectId) is { } p) { if (!Has(names, p.Title)) queue.Enqueue((p, d.VersionId, true)); }
                else problems.Add($"{item.P.Title} needs another mod that is no longer listed.");
            }
            if (steps.Count > 60) throw new ModException("This item has an unusually long dependency chain, so SleekHub stopped.");
        }
        return new InstallPlan(steps, problems);
    }

    public async Task<IReadOnlyList<string>> InstallAsync(InstallPlan plan, MinecraftTarget target, IProgress<string>? progress, CancellationToken ct)
    {
        var done = new List<string>();
        foreach (var s in plan.Steps.Where(s => s.File.Url is not null))
        {
            progress?.Report("Downloading " + s.Project.Title);
            var dir = target.Folder(s.Kind);
            var dest = Path.Combine(dir, SafeName(s.File.FileName, s.Kind));
            if (File.Exists(dest) || File.Exists(dest + ".disabled")) { done.Add(dest); continue; }
            Directory.CreateDirectory(dir);
            var tmp = await DownloadAsync(s.File, dir, ct);
            try { File.Move(tmp, dest); }
            catch { File.Delete(tmp); throw; }
            if (target.PrismIndex) PrismIndex.Write(dir, s.Project.Slug, s.Project.Title, s.File, Path.GetFileName(dest));
            log.Info($"Installed {s.Project.Title} {s.File.VersionName} from {s.File.Source} into {target.Name}");
            done.Add(dest);
        }
        return done;
    }

    // ---------- updating ----------

    public sealed record Inventory(IReadOnlyList<KnownFile> Known, IReadOnlyList<string> Unknown, IReadOnlyList<string> Problems);

    /// <summary>Modrinth is asked first since it needs no key; CurseForge gets whatever is left.</summary>
    public async Task<Inventory> IdentifyAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        var known = new List<KnownFile>();
        var problems = new List<string>();
        var left = files.ToList();
        foreach (var s in sources.Where(s => s.Available).OrderBy(s => s.Source))
        {
            if (left.Count == 0) break;
            try
            {
                var found = await s.IdentifyAsync(left, ct);
                known.AddRange(found);
                left = [.. left.Except(found.Select(f => f.Path))];
            }
            catch (ModException e) { problems.Add(e.Message); }
        }
        return new Inventory(known, left, problems);
    }

    /// <summary>Addresses of project icons, by site and project. A site that cannot be reached just means no icons.</summary>
    public async Task<IReadOnlyDictionary<(ModSource, string), string>> IconsAsync(IEnumerable<(ModSource Source, string Id)> projects, CancellationToken ct)
    {
        var d = new Dictionary<(ModSource, string), string>();
        foreach (var g in projects.Distinct().GroupBy(p => p.Source).Where(g => Get(g.Key).Available))
            try { foreach (var p in await Get(g.Key).ProjectsAsync([.. g.Select(x => x.Id)], ct)) if (p.IconUrl is { } u) d[(p.Source, p.Id)] = u; }
            catch (ModException e) { log.Error("Reading icons", e); }
        return d;
    }

    public async Task<(IReadOnlyList<ModUpdate> Updates, IReadOnlyList<string> Problems)> FindUpdatesAsync(IReadOnlyList<KnownFile> known, MinecraftTarget target, bool allowBeta, CancellationToken ct)
    {
        var list = new List<ModUpdate>();
        var problems = new List<string>();
        foreach (var g in known.GroupBy(k => k.Current.Source))
        {
            try
            {
                var src = Get(g.Key);
                var ups = await src.UpdatesAsync([.. g], target, allowBeta, ct);
                if (ups.Count == 0) continue;
                var names = (await src.ProjectsAsync([.. ups.Select(u => u.New.ProjectId)], ct)).ToDictionary(p => p.Id, p => p.Title);
                list.AddRange(ups.Select(u => new ModUpdate(u.Old.Path, names.GetValueOrDefault(u.New.ProjectId) ?? u.New.FileName, u.Old.Current, u.New)));
            }
            catch (ModException e) { problems.Add(e.Message); }
        }
        return ([.. list.OrderBy(u => u.Title, StringComparer.CurrentCultureIgnoreCase)], problems);
    }

    /// <param name="Fits">The newest file for the other version, or null when there is none yet.</param>
    public sealed record Readiness(KnownFile Installed, ModProject? Project, ModFile? Fits);

    /// <summary>Which of these mods already exist for another Minecraft version. Betas count, since many mods start there.</summary>
    public async Task<IReadOnlyList<Readiness>> CheckVersionAsync(IReadOnlyList<KnownFile> known, MinecraftTarget other, CancellationToken ct)
    {
        var list = new List<Readiness>();
        foreach (var g in known.GroupBy(k => k.Current.Source))
        {
            var src = Get(g.Key);
            var fits = (await src.LatestAsync([.. g], other, true, ct)).GroupBy(x => x.Old.Path).ToDictionary(x => x.Key, x => x.First().Fits);
            var projects = (await src.ProjectsAsync([.. g.Select(k => k.Current.ProjectId)], ct)).ToDictionary(p => p.Id);
            list.AddRange(g.Select(k => new Readiness(k, projects.GetValueOrDefault(k.Current.ProjectId), fits.GetValueOrDefault(k.Path))));
        }
        return list;
    }

    /// <summary>Everything that is ready for the other version, with what those files need there.</summary>
    public async Task<InstallPlan> PlanCopyAsync(IReadOnlyList<Readiness> ready, MinecraftTarget other, CancellationToken ct)
    {
        var steps = ready.Where(r => r is { Fits: not null, Project: not null }).DistinctBy(r => (r.Project!.Source, r.Project.Id)).Select(r => new InstallStep(r.Project!, r.Fits!, ContentKind.Mod, false)).ToList();
        var there = steps.Select(s => new KnownFile("", s.File)).ToList();
        var more = await PlanMissingAsync(other, there, [.. steps.Select(s => s.Project.Title)], true, ct);
        return new InstallPlan([.. steps, .. more.Steps], [.. more.Problems, .. steps.Where(s => s.File.Url is null).Select(s => $"{s.Project.Title} has to be downloaded from its page, because its author does not allow other apps to do it.")]);
    }

    public sealed record UpdateOutcome(int Updated, IReadOnlyList<string> Failures, UpdateBatch? Batch);

    /// <summary>Each file is fully downloaded and verified before the old one is moved aside, so a failed download changes nothing.</summary>
    public async Task<UpdateOutcome> UpdateAsync(IReadOnlyList<ModUpdate> updates, MinecraftTarget target, IProgress<string>? progress, CancellationToken ct)
    {
        var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var dir = Path.Combine(backupRoot, id);
        var entries = new List<BackupEntry>();
        var fails = new List<string>();
        foreach (var u in updates)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Report("Updating " + u.Title);
            try
            {
                if (u.New.Url is null) throw new ModException("its author only allows downloads from the website");
                if (!SafeIo.IsInside(u.Path, target.GameDir)) throw new ModException("the file is outside this instance");
                var folder = Path.GetDirectoryName(u.Path)!;
                var off = u.Path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                var dest = Path.Combine(folder, SafeName(u.New.FileName, ContentKind.Mod) + (off ? ".disabled" : ""));
                if (!dest.Equals(u.Path, StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) throw new ModException("the new version is already in the folder");
                var tmp = await DownloadAsync(u.New, folder, ct);
                Directory.CreateDirectory(dir);
                var backup = Path.Combine(dir, $"{entries.Count:000}-{Path.GetFileName(u.Path)}");
                try { File.Move(u.Path, backup); }
                catch { File.Delete(tmp); throw; }
                try { File.Move(tmp, dest); }
                catch { File.Move(backup, u.Path); File.Delete(tmp); throw; }
                entries.Add(new BackupEntry(u.Path, backup, dest));
                WriteBatch(dir, new UpdateBatch(id, DateTime.UtcNow, target.GameDir, entries));
                if (target.PrismIndex) PrismIndex.Replace(folder, StripDisabled(Path.GetFileName(u.Path)), u.Title, u.New, StripDisabled(Path.GetFileName(dest)));
                log.Info($"Updated {u.Title}: {u.Current.VersionName} -> {u.New.VersionName} in {target.Name}");
            }
            catch (Exception e) when (e is ModException || SafeIo.IsExpected(e))
            {
                log.Error($"Updating {u.Title} failed", e);
                fails.Add($"{u.Title}: {(e is ModException ? e.Message : "the file is in use. Close the game and try again")}");
            }
        }
        Prune();
        return new UpdateOutcome(entries.Count, fails, entries.Count == 0 ? null : new UpdateBatch(id, DateTime.UtcNow, target.GameDir, entries));
    }

    private static string StripDisabled(string n) => n.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? n[..^9] : n;
    private static void WriteBatch(string dir, UpdateBatch b) => File.WriteAllText(Path.Combine(dir, "batch.json"), JsonSerializer.Serialize(b));

    /// <summary>The most recent update for this instance that has not been rolled back.</summary>
    public UpdateBatch? LastBatch(string gameDir)
    {
        foreach (var d in SafeIo.Dirs(backupRoot).OrderByDescending(d => d, StringComparer.Ordinal))
        {
            if (SafeIo.ReadText(Path.Combine(d, "batch.json")) is not { } t) continue;
            try { if (JsonSerializer.Deserialize<UpdateBatch>(t) is { } b && b.GameDir.Equals(gameDir, StringComparison.OrdinalIgnoreCase) && b.Files.Any(f => File.Exists(f.BackupPath))) return b; }
            catch (JsonException) { }
        }
        return null;
    }

    public IReadOnlyList<string> RollBack(UpdateBatch b)
    {
        var fails = new List<string>();
        foreach (var f in b.Files.Reverse())
        {
            try
            {
                if (!File.Exists(f.BackupPath)) continue;
                // The new file only goes once the old one is back, so a failure never leaves neither.
                var aside = f.InstalledPath is { } now && File.Exists(now) ? f.BackupPath + ".new" : null;
                if (aside is not null) File.Move(f.InstalledPath!, aside, true);
                try
                {
                    if (File.Exists(f.OriginalPath)) throw new IOException("A file with the old name is already there.");
                    File.Move(f.BackupPath, f.OriginalPath);
                }
                catch { if (aside is not null) File.Move(aside, f.InstalledPath!); throw; }
                if (aside is not null) File.Delete(aside);
                var folder = Path.GetDirectoryName(f.OriginalPath)!;
                // Prism identifies the restored file again by hash the next time it checks.
                if (f.InstalledPath is not null) PrismIndex.Remove(folder, StripDisabled(Path.GetFileName(f.InstalledPath)));
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { fails.Add($"{Path.GetFileName(f.OriginalPath)}: {e.Message}"); }
        }
        log.Info($"Rolled back update {b.Id}, {fails.Count} failed");
        return fails;
    }

    /// <summary>Keeps the last ten update runs.</summary>
    private void Prune()
    {
        foreach (var d in SafeIo.Dirs(backupRoot).OrderByDescending(d => d, StringComparer.Ordinal).Skip(10))
            try { Directory.Delete(d, true); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
    }

    // ---------- downloading ----------

    /// <summary>File names come from the internet: keep only the name, and only expected types.</summary>
    public static string SafeName(string name, ContentKind kind)
    {
        var n = name.Replace('\\', '/');
        n = n[(n.LastIndexOf('/') + 1)..].Trim();
        var bad = n.Length is 0 or > 200 || n[0] == '.' || n.Any(c => c < 32 || "<>:\"|?*".Contains(c));
        string[] ext = kind switch { ContentKind.Mod => [".jar", ".zip", ".litemod"], ContentKind.Modpack => [".mrpack", ".zip"], _ => [".zip"] };
        if (bad || !ext.Contains(Path.GetExtension(n).ToLowerInvariant())) throw new ModException("the download has an unexpected file name");
        return n;
    }

    public static bool IsAllowedUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && Hosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase);

    public async Task<string> DownloadAsync(ModFile f, string folder, CancellationToken ct)
    {
        if (!IsAllowedUrl(f.Url)) throw new ModException("the download address is not one of the sites' own servers");
        if (f.Sha1 is null && f.Sha512 is null) throw new ModException("the site gave no checksum, so the file cannot be verified");
        var tmp = Path.Combine(folder, $".sleekhub-{Guid.NewGuid():N}.part");
        try
        {
            using var r = await http.GetAsync(f.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!r.IsSuccessStatusCode) throw new ModException($"the download failed (error {(int)r.StatusCode})");
            if (r.RequestMessage?.RequestUri is { } final && !IsAllowedUrl(final.ToString())) throw new ModException("the download was redirected to an unknown server");
            using var sha = IncrementalHash.CreateHash(f.Sha512 is not null ? HashAlgorithmName.SHA512 : HashAlgorithmName.SHA1);
            await using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                if (!await Http.CopyAsync(r.Content, file, MaxDownload, (b, n) => sha.AppendData(b, 0, n), ct)) throw new ModException("the download is far larger than expected");
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(f.Sha512 ?? f.Sha1, StringComparison.OrdinalIgnoreCase)) throw new ModException("the downloaded file did not match its checksum, so it was discarded");
            return tmp;
        }
        catch (Exception e)
        {
            try { File.Delete(tmp); } catch (Exception x) when (SafeIo.IsExpected(x)) { }
            // A time limit looks like the user cancelling, which would end a whole run of updates without a word.
            if (e is HttpRequestException or HttpIOException || e is OperationCanceledException && !ct.IsCancellationRequested) throw new ModException("the download was interrupted", e);
            throw;
        }
    }

    /// <summary>Downloads a modpack archive to a temporary folder so Prism can import it.</summary>
    public async Task<string> DownloadModpackAsync(ModFile f, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(folder, SafeName(f.FileName, ContentKind.Modpack));
        File.Move(await DownloadAsync(f, folder, ct), dest, true);
        return dest;
    }
}

/// <summary>
/// Prism keeps a small packwiz-format file per mod in mods/.index so it knows where each came from. Writing the same file means mods
/// installed here show up in Prism with their source, and Prism's own update check keeps working.
/// </summary>
public static class PrismIndex
{
    private static string Dir(string folder) => Path.Combine(folder, ".index");

    public static void Write(string folder, string slug, string name, ModFile f, string fileName)
    {
        slug = new string([.. slug.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')]);
        if (slug.Length == 0) slug = f.ProjectId;
        var sb = new StringBuilder();
        sb.Append($"filename = {Q(fileName)}\nname = {Q(name)}\nside = 'both'\n");
        sb.Append($"x-prismlauncher-loaders = [ {string.Join(", ", f.Loaders.Select(Q))} ]\nx-prismlauncher-mc-versions = [ {string.Join(", ", f.GameVersions.Select(Q))} ]\n");
        sb.Append($"x-prismlauncher-release-type = {Q(f.Channel.ToString().ToLowerInvariant())}\nx-prismlauncher-version-number = {Q(f.VersionName)}\n\n[download]\n");
        if (f.Source == ModSource.Modrinth) sb.Append($"hash = {Q(f.Sha512 ?? "")}\nhash-format = 'sha512'\nmode = 'url'\nurl = {Q(f.Url ?? "")}\n\n[update.modrinth]\nmod-id = {Q(f.ProjectId)}\nversion = {Q(f.VersionId)}\n");
        else sb.Append($"hash = {Q(f.Sha1 ?? "")}\nhash-format = 'sha1'\nmode = 'metadata:curseforge'\nurl = ''\n\n[update.curseforge]\nfile-id = {f.VersionId}\nproject-id = {f.ProjectId}\n");
        try
        {
            Directory.CreateDirectory(Dir(folder));
            File.WriteAllText(Path.Combine(Dir(folder), slug + ".pw.toml"), sb.ToString());
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { /* Prism rebuilds a missing entry by itself */ }
    }

    // TOML literal strings cannot contain a single quote, so fall back to a basic string.
    private static string Q(string s) => s.Contains('\'') || s.Any(char.IsControl) ? JsonSerializer.Serialize(s) : $"'{s}'";

    private static string? Find(string folder, string fileName) =>
        SafeIo.Files(Dir(folder), "*.pw.toml").FirstOrDefault(p => SafeIo.ReadText(p) is { } t && Ini.Parse(t).GetValueOrDefault("filename")?.Trim('\'', '"') == fileName);

    public static void Replace(string folder, string oldFile, string name, ModFile f, string newFile)
    {
        var old = Find(folder, oldFile);
        var slug = old is null ? f.Source == ModSource.Modrinth ? f.ProjectId : "cf-" + f.ProjectId : Path.GetFileName(old)[..^".pw.toml".Length];
        Write(folder, slug, name, f, newFile);
    }

    public static void Copy(string from, string to, string fileName)
    {
        try
        {
            if (Find(from, fileName) is not { } p) return;
            Directory.CreateDirectory(Dir(to));
            File.Copy(p, Path.Combine(Dir(to), Path.GetFileName(p)), true);
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { }
    }

    public static void Remove(string folder, string fileName)
    {
        try { if (Find(folder, fileName) is { } p) File.Delete(p); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
    }
}
