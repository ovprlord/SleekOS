using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Minecraft;

/// <summary>What the user chose for a new server.</summary>
public sealed record ServerPlan
{
    public required string Name { get; init; }
    public required string Minecraft { get; init; }
    public string? Loader { get; init; }
    public string? LoaderVersion { get; init; }
    public int MemoryMb { get; init; } = 4096;
    public int Port { get; init; } = 25565;
    public int MaxPlayers { get; init; } = 8;
    public string Difficulty { get; init; } = "normal";
    public string GameMode { get; init; } = "survival";
    public bool Whitelist { get; init; }
    /// <summary>The pack the mods and settings come from, and the mods to copy.</summary>
    public string? FromGameDir { get; init; }
    public IReadOnlyList<string> Mods { get; init; } = [];
    /// <summary>An existing world to copy. The original is only read.</summary>
    public string? World { get; init; }
    public bool AcceptedEula { get; init; }
}

public sealed record ServerInfo(string Id, string Name, string Minecraft, string? Loader, string? LoaderVersion, int JavaMajor, int MemoryMb, IReadOnlyList<string> Launch, DateTime CreatedUtc)
{
    /// <summary>Set while it runs, to recognise a server that outlived SleekHub.</summary>
    public int? Pid { get; init; }
    public DateTime? StartedUtc { get; init; }
    public string Version => $"{Loader ?? "Vanilla"} {Minecraft}";
}

public sealed record JavaHome(string Exe, int Major);

public static partial class JavaFinder
{
    /// <summary>Every Java on the PC that Minecraft launchers or the usual installers put there.</summary>
    public static IReadOnlyList<JavaHome> Find(KnownPaths p, IEnumerable<string> prismDirs)
    {
        var roots = new List<string>();
        foreach (var d in prismDirs) roots.AddRange(SafeIo.Dirs(Path.Combine(d, "java")));
        foreach (var rt in new[]
        {
            Path.Combine(p.LocalAppData, "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe", "LocalCache", "Local", "runtime"), Path.Combine(p.ProgramFilesX86, "Minecraft Launcher", "runtime"),
            Path.Combine(p.RoamingAppData, ".minecraft", "runtime"), Path.Combine(p.UserProfile, "curseforge", "minecraft", "Install", "runtime"), Path.Combine(p.RoamingAppData, "ModrinthApp", "meta", "java_versions"),
        })
        foreach (var kind in SafeIo.Dirs(rt))
        {
            roots.Add(kind);
            foreach (var os in SafeIo.Dirs(kind)) roots.AddRange(SafeIo.Dirs(os)); // runtime/<kind>/windows-x64/<kind>
        }
        foreach (var maker in new[] { "Java", "Eclipse Adoptium", "Microsoft", "Zulu", "Amazon Corretto", "BellSoft", "Semeru", "Eclipse Foundation" })
            roots.AddRange(SafeIo.Dirs(Path.Combine(p.ProgramFiles, maker)));
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home) roots.Add(home);
        var l = new List<JavaHome>();
        foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            if (SafeIo.FirstExisting(Path.Combine(r, "bin", "java.exe"), Path.Combine(r, "bin", "java")) is { } exe && Major(r) is { } m) l.Add(new JavaHome(exe, m));
        return l;
    }

    /// <summary>Every Java carries a small text file with its version, so nothing has to be started to find out.</summary>
    public static int? Major(string home)
    {
        if (SafeIo.ReadText(Path.Combine(home, "release")) is not { } t || Version().Match(t) is not { Success: true } m) return null;
        var parts = m.Groups[1].Value.Split('.', '_', '+', '-');
        return int.TryParse(parts[0], out var a) ? a == 1 && parts.Length > 1 && int.TryParse(parts[1], out var b) ? b : a : null;
    }
    [GeneratedRegex("JAVA_VERSION=\"([^\"]+)\"")] private static partial Regex Version();

    /// <summary>The version Minecraft asks for, or the next newer one. Old loaders only run on exactly theirs.</summary>
    public static JavaHome? Pick(IReadOnlyList<JavaHome> all, int needed) =>
        all.FirstOrDefault(j => j.Major == needed) ?? (needed <= 8 ? null : all.Where(j => j.Major > needed).OrderBy(j => j.Major).FirstOrDefault());
}

/// <summary>Builds and keeps Minecraft servers: each is a folder with the official server files, the pack's mods and one small description.</summary>
public sealed partial class ServerStore(HttpClient http, string root, IAppLog log)
{
    private const string File_ = "sleekos-server.json"; // from the program's old name; servers made then must keep opening
    public string Root => root;
    public string Dir(ServerInfo s) => Path.Combine(root, s.Id);
    public string BackupDir(ServerInfo s) => Path.Combine(root, "backups", s.Id);

    public IReadOnlyList<ServerInfo> All()
    {
        var l = new List<ServerInfo>();
        foreach (var d in SafeIo.Dirs(root))
            if (SafeIo.ReadText(Path.Combine(d, File_)) is { } t)
                try { if (JsonSerializer.Deserialize<ServerInfo>(t) is { Name: not null, Launch: not null } s) l.Add(s with { Id = Path.GetFileName(d) }); } catch (JsonException) { }
        return [.. l.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
    public void Save(ServerInfo s) => WriteAtomic(Path.Combine(Dir(s), File_), JsonSerializer.Serialize(s, Indented));
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static void WriteAtomic(string f, string text) { File.WriteAllText(f + ".tmp", text); File.Move(f + ".tmp", f, true); }

    // ---------- making one ----------

    public sealed record Needs(string ServerUrl, string? Sha1, int JavaMajor);
    /// <summary>Asks Mojang where this version's official server is and which Java it wants.</summary>
    public async Task<Needs> NeedsAsync(string minecraft, CancellationToken ct)
    {
        using var all = await Http.JsonAsync(http, "Mojang", () => new HttpRequestMessage(HttpMethod.Get, "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json"), ct);
        var url = all.RootElement.TryGetProperty("versions", out var vs) && vs.ValueKind == JsonValueKind.Array ? vs.EnumerateArray().Where(v => v.Str("id") == minecraft).Select(v => v.Str("url")).FirstOrDefault() : null;
        if (url is null) throw new ModException($"Mojang does not list Minecraft {minecraft}.");
        CheckHost(url);
        using var one = await Http.JsonAsync(http, "Mojang", () => new HttpRequestMessage(HttpMethod.Get, url), ct);
        return ParseNeeds(one.RootElement) ?? throw new ModException($"Mojang offers no server for Minecraft {minecraft}.");
    }
    public static Needs? ParseNeeds(JsonElement v)
    {
        if (!v.TryGetProperty("downloads", out var d) || !d.TryGetProperty("server", out var s) || s.Str("url") is not { } url) return null;
        return new Needs(url, s.Str("sha1"), v.TryGetProperty("javaVersion", out var j) && j.Long("majorVersion") is > 0 and var m ? (int)m : 8);
    }

    private static readonly string[] Hosts = ["piston-meta.mojang.com", "piston-data.mojang.com", "launcher.mojang.com", "launchermeta.mojang.com", "meta.fabricmc.net", "maven.fabricmc.net", "maven.quiltmc.org", "maven.neoforged.net", "maven.minecraftforge.net"];
    private static void CheckHost(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !Hosts.Contains(u.Host)) throw new ModException("The download address is not one of the official ones, so SleekHub did not use it.");
    }

    /// <summary>Loaders come with their own installer, which fetches everything a server needs from the loader's own site.</summary>
    public static string InstallerUrl(string loader, string minecraft, string version) => loader switch
    {
        // The very first NeoForge still carried Forge's name and numbering.
        "NeoForge" when minecraft == "1.20.1" => $"https://maven.neoforged.net/releases/net/neoforged/forge/1.20.1-{version}/forge-1.20.1-{version}-installer.jar",
        "NeoForge" => $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{version}/neoforge-{version}-installer.jar",
        // Some old versions carry the Minecraft version twice.
        "Forge" when minecraft is "1.7.10" or "1.8.9" or "1.8.8" or "1.9" => $"https://maven.minecraftforge.net/net/minecraftforge/forge/{minecraft}-{version}-{minecraft}/forge-{minecraft}-{version}-{minecraft}-installer.jar",
        "Forge" => $"https://maven.minecraftforge.net/net/minecraftforge/forge/{minecraft}-{version}/forge-{minecraft}-{version}-installer.jar",
        _ => throw new ModException($"SleekHub cannot make {loader} servers."),
    };

    public async Task<ServerInfo> CreateAsync(ServerPlan p, IReadOnlyList<JavaHome> javas, IProgress<string>? progress, CancellationToken ct)
    {
        if (!p.AcceptedEula) throw new ModException("Minecraft's licence has to be accepted first.");
        var name = p.Name.Trim();
        if (name.Length is 0 or > 60 || name.Any(char.IsControl)) throw new ModException("Give the server a name of up to 60 letters.");
        if (!SafeVersion().IsMatch(p.Minecraft) || p.LoaderVersion is { } lv && !SafeVersion().IsMatch(lv)) throw new ModException("That version cannot be used.");
        progress?.Report("Asking Mojang about this version");
        var needs = await NeedsAsync(p.Minecraft, ct);
        var java = JavaFinder.Pick(javas, needs.JavaMajor) ?? throw new ModException($"This version needs Java {needs.JavaMajor}, and none was found on this PC. Start a Minecraft {p.Minecraft} pack once in Prism, which downloads the right one, and try again.");

        var id = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '-')]).Trim();
        if (id.Length == 0 || id == "backups") id = "Server " + id;
        var free = id;
        for (var n = 2; Directory.Exists(Path.Combine(root, free)); n++) free = $"{id} {n}";
        var tmp = Path.Combine(root, ".new-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            progress?.Report("Downloading the server from " + (p.Loader ?? "Mojang"));
            var launch = await InstallAsync(p, needs, java, tmp, progress, ct);
            progress?.Report("Copying mods and settings");
            await Task.Run(() => CopyPack(p, tmp, ct), ct);
            File.WriteAllText(Path.Combine(tmp, "eula.txt"), "# Accepted by the user in SleekHub. https://aka.ms/MinecraftEULA\neula=true\n");
            File.WriteAllText(Path.Combine(tmp, "server.properties"), Properties(p));
            var info = new ServerInfo(free, name, p.Minecraft, p.Loader, p.LoaderVersion, needs.JavaMajor, p.MemoryMb, launch, DateTime.UtcNow);
            File.WriteAllText(Path.Combine(tmp, File_), JsonSerializer.Serialize(info, Indented));
            Directory.Move(tmp, Path.Combine(root, free));
            log.Info($"Made server {free} ({info.Version})");
            return info;
        }
        catch { try { Directory.Delete(tmp, true); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
    }

    private async Task<IReadOnlyList<string>> InstallAsync(ServerPlan p, Needs needs, JavaHome java, string dir, IProgress<string>? progress, CancellationToken ct)
    {
        switch (p.Loader)
        {
            case null:
                await DownloadAsync(needs.ServerUrl, Path.Combine(dir, "server.jar"), needs.Sha1, ct);
                return ["-jar", "server.jar", "nogui"];
            case "Fabric":
            {
                using var doc = await Http.JsonAsync(http, "Fabric", () => new HttpRequestMessage(HttpMethod.Get, "https://meta.fabricmc.net/v2/versions/installer"), ct);
                var inst = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().OrderByDescending(x => x.TryGetProperty("stable", out var s) && s.ValueKind == JsonValueKind.True).Select(x => x.Str("version")).FirstOrDefault() : null;
                if (inst is null || !SafeVersion().IsMatch(inst)) throw new ModException("Fabric sent an unexpected reply.");
                await DownloadAsync($"https://meta.fabricmc.net/v2/versions/loader/{p.Minecraft}/{p.LoaderVersion}/{inst}/server/jar", Path.Combine(dir, "fabric-server-launch.jar"), null, ct);
                // Fabric's launcher would fetch this itself on the first start. Having it now means the first start cannot fail on it.
                await DownloadAsync(needs.ServerUrl, Path.Combine(dir, "server.jar"), needs.Sha1, ct);
                return ["-jar", "fabric-server-launch.jar", "nogui"];
            }
            case "Quilt":
            {
                using var doc = await Http.JsonAsync(http, "Quilt", () => new HttpRequestMessage(HttpMethod.Get, "https://meta.quiltmc.org/v3/versions/installer"), ct);
                var url = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().Select(x => x.Str("url")).FirstOrDefault(u => u is not null) : null;
                if (url is null) throw new ModException("Quilt sent an unexpected reply.");
                await RunInstallerAsync(url, java, dir, ["install", "server", p.Minecraft, p.LoaderVersion!, "--install-dir=.", "--download-server"], progress, ct);
                return File.Exists(Path.Combine(dir, "quilt-server-launch.jar")) ? ["-jar", "quilt-server-launch.jar", "nogui"] : throw new ModException("Quilt's installer finished without making a server.");
            }
            default:
                await RunInstallerAsync(InstallerUrl(p.Loader, p.Minecraft, p.LoaderVersion!), java, dir, ["--installServer"], progress, ct);
                return ForgeLaunch(dir) ?? throw new ModException($"{p.Loader}'s installer finished without making a server.");
        }
    }

    /// <summary>Since 1.17 the installer writes a file with all arguments. Before that it left one jar to start.</summary>
    public static IReadOnlyList<string>? ForgeLaunch(string dir)
    {
        var name = OperatingSystem.IsWindows() ? "win_args.txt" : "unix_args.txt";
        var libs = Path.Combine(dir, "libraries");
        if (Directory.Exists(libs) && Directory.EnumerateFiles(libs, name, SearchOption.AllDirectories).FirstOrDefault() is { } args) return ["@" + Path.GetRelativePath(dir, args).Replace('\\', '/'), "nogui"];
        var jar = SafeIo.Files(dir, "*forge-*.jar").Select(Path.GetFileName).FirstOrDefault(f => !f!.Contains("installer", StringComparison.Ordinal));
        return jar is null ? null : ["-jar", jar, "nogui"];
    }

    private async Task RunInstallerAsync(string url, JavaHome java, string dir, string[] args, IProgress<string>? progress, CancellationToken ct)
    {
        var jar = Path.Combine(dir, "installer.jar");
        await DownloadAsync(url, jar, await PublishedHashAsync(url, ct), ct);
        progress?.Report("The loader is setting up the server. This takes a minute or two");
        var si = new ProcessStartInfo(java.Exe) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-jar", "installer.jar" }.Concat(args)) si.ArgumentList.Add(a);
        using var p = Process.Start(si) ?? throw new ModException("Java did not start.");
        var tail = new Queue<string>();
        void Line(object _, DataReceivedEventArgs e) { if (e.Data is { Length: > 0 } l) lock (tail) { tail.Enqueue(l); if (tail.Count > 12) tail.Dequeue(); } }
        p.OutputDataReceived += Line;
        p.ErrorDataReceived += Line;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); await p.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { } throw; }
        if (p.ExitCode != 0) { lock (tail) log.Error("Server installer: " + string.Join("\n", tail)); throw new ModException($"The loader's own installer failed (code {p.ExitCode}). Its last words are in SleekHub's log."); }
        foreach (var f in SafeIo.Files(dir, "installer.jar*")) try { File.Delete(f); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
    }

    private async Task<string?> PublishedHashAsync(string url, CancellationToken ct)
    {
        CheckHost(url);
        try { return (await http.GetStringAsync(url + ".sha1", ct)).Trim().Split(' ')[0] is { Length: 40 } h && h.All(char.IsAsciiHexDigit) ? h : null; }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new ModException("The loader's site took too long to answer. Try again.", e); }
    }

    private async Task DownloadAsync(string url, string file, string? sha1, CancellationToken ct)
    {
        CheckHost(url);
        try
        {
            using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (r.StatusCode == HttpStatusCode.NotFound) throw new ModException("There is no server for this combination of Minecraft and loader.");
            r.EnsureSuccessStatusCode();
            await using (var o = File.Create(file)) await Http.CopyAsync(r.Content, o, long.MaxValue, null, ct);
            if (sha1 is null) return;
            await using var i = File.OpenRead(file);
            if (!Convert.ToHexString(await SHA1.HashDataAsync(i, ct)).Equals(sha1, StringComparison.OrdinalIgnoreCase)) throw new ModException("The download arrived damaged. Try again.");
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException) { throw new ModException("The server could not be downloaded. Check your internet connection.", e); }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new ModException("The download took too long. Try again.", e); }
    }
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,60}$")] private static partial Regex SafeVersion();

    private static readonly string[] PackFolders = ["config", "defaultconfigs", "kubejs", "scripts", "global_packs"];
    private static void CopyPack(ServerPlan p, string dir, CancellationToken ct)
    {
        if (p.Loader is not null)
        {
            Directory.CreateDirectory(Path.Combine(dir, "mods"));
            foreach (var m in p.Mods) { ct.ThrowIfCancellationRequested(); File.Copy(m, Path.Combine(dir, "mods", Path.GetFileName(m)), true); }
            if (p.FromGameDir is { } g) foreach (var f in PackFolders) if (Directory.Exists(Path.Combine(g, f))) CopyTree(Path.Combine(g, f), Path.Combine(dir, f), ct);
        }
        if (p.World is { } w)
        {
            if (!File.Exists(Path.Combine(w, "level.dat"))) throw new ModException("That folder is not a complete world.");
            CopyTree(w, Path.Combine(dir, "world"), ct);
        }
    }
    private static void CopyTree(string from, string to, CancellationToken ct)
    {
        foreach (var f in FolderZip.Files(from).Where(f => f.Name != "session.lock"))
        {
            ct.ThrowIfCancellationRequested();
            var t = Path.Combine(to, Path.GetRelativePath(from, f.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            using var i = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var o = File.Create(t);
            i.CopyTo(o);
        }
    }

    // ---------- settings ----------

    private static string Properties(ServerPlan p) => string.Join("\n", $"motd={Escape(p.Name.Trim())}", $"server-port={p.Port}", $"max-players={p.MaxPlayers}", $"difficulty={p.Difficulty}", $"gamemode={p.GameMode}",
        $"white-list={(p.Whitelist ? "true" : "false")}", $"enforce-whitelist={(p.Whitelist ? "true" : "false")}", "online-mode=true", "level-name=world", "");
    /// <summary>Java reads this file as plain Latin letters, so everything else is written as \uXXXX.</summary>
    public static string Escape(string s) => string.Concat(s.Select(c => c == '\\' ? "\\\\" : c is < ' ' or > '~' ? $"\\u{(int)c:x4}" : c.ToString()));

    public string? Property(ServerInfo s, string key) => SafeIo.ReadText(Path.Combine(Dir(s), "server.properties"))?.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith(key + "=", StringComparison.Ordinal)).Select(l => l[(key.Length + 1)..]).LastOrDefault();
    public void SetProperties(ServerInfo s, IReadOnlyDictionary<string, string> values)
    {
        var f = Path.Combine(Dir(s), "server.properties");
        // Unreadable is not the same as missing: writing now would throw away every other setting.
        var lines = (SafeIo.ReadText(f) ?? (File.Exists(f) ? throw new IOException("server.properties could not be read, so nothing was changed. Another program may have it open.") : "")).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        foreach (var (k, v) in values)
        {
            var i = lines.FindIndex(l => l.StartsWith(k + "=", StringComparison.Ordinal));
            if (i >= 0) lines[i] = $"{k}={v}"; else lines.Add($"{k}={v}");
        }
        WriteAtomic(f, string.Join("\n", lines) + "\n");
    }
    public int Port(ServerInfo s) => int.TryParse(Property(s, "server-port"), out var p) && p is > 0 and < 65536 ? p : 25565;

    // ---------- backups ----------

    public string WorldDir(ServerInfo s)
    {
        var d = Path.GetFullPath(Path.Combine(Dir(s), Property(s, "level-name") is { Length: > 0 } n ? n : "world"));
        return SafeIo.IsInside(d, Dir(s)) ? d : Path.Combine(Dir(s), "world");
    }
    public IReadOnlyList<FileInfo> Backups(ServerInfo s) => [.. SafeIo.Files(BackupDir(s), "*.zip").Select(f => new FileInfo(f)).OrderByDescending(f => f.Name, StringComparer.Ordinal)];
    public FileInfo BackUp(ServerInfo s, IProgress<string>? progress, CancellationToken ct)
    {
        var w = WorldDir(s);
        if (!File.Exists(Path.Combine(w, "level.dat"))) throw new IOException("This server has no world yet. Start it once first.");
        var f = Path.Combine(BackupDir(s), DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture) + ".zip");
        FolderZip.Pack(w, [.. FolderZip.Files(w).Where(x => x.Name != "session.lock")], f, [".mca"], progress, ct);
        return new FileInfo(f);
    }
    /// <summary>The world in use is backed up first and then swapped, so going back is itself reversible.</summary>
    public void RestoreBackup(ServerInfo s, FileInfo zip, CancellationToken ct)
    {
        var w = WorldDir(s);
        var fresh = w + ".new";
        var old = w + ".old";
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        var keep = false;
        try
        {
            FolderZip.Unpack(zip.FullName, fresh, ct);
            if (!File.Exists(Path.Combine(fresh, "level.dat"))) throw new InvalidDataException("The backup has no level.dat.");
            if (Directory.Exists(w))
            {
                // A world that lost its level.dat cannot be backed up like a whole one, and it is just the one that needs replacing. Its folder is kept.
                if (File.Exists(Path.Combine(w, "level.dat"))) BackUp(s, null, ct);
                else (keep, old) = (true, $"{w} damaged {DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture)}");
                if (Directory.Exists(old)) Directory.Delete(old, true);
                Directory.Move(w, old);
            }
        }
        catch { try { if (Directory.Exists(fresh)) Directory.Delete(fresh, true); } catch (Exception e) when (SafeIo.IsExpected(e)) { } throw; }
        try { Directory.Move(fresh, w); }
        catch { if (Directory.Exists(old)) Directory.Move(old, w); throw; }
        if (keep) log.Info("The damaged world was kept in " + old);
        else if (Directory.Exists(old)) Directory.Delete(old, true);
    }

    // ---------- which mods belong on a server ----------

    /// <summary>Mods that only change what a player sees or hears. The mod file says so itself, or Modrinth's page does.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ClientOnlyAsync(IReadOnlyList<KnownFile> known, IEnumerable<string> files, CancellationToken ct)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) if (SaysClientOnly(f)) d[f] = "Made for players only";
        foreach (var part in known.Where(k => k.Current.Source == ModSource.Modrinth && !d.ContainsKey(k.Path)).Chunk(100))
        {
            var ids = JsonSerializer.Serialize(part.Select(k => k.Current.ProjectId).Distinct());
            using var doc = await Http.JsonAsync(http, "Modrinth", () => new HttpRequestMessage(HttpMethod.Get, $"https://api.modrinth.com/v2/projects?ids={Uri.EscapeDataString(ids)}"), ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
            var off = doc.RootElement.EnumerateArray().Where(p => p.Str("server_side") == "unsupported").Select(p => p.Str("id")).ToHashSet();
            foreach (var k in part) if (off.Contains(k.Current.ProjectId)) d[k.Path] = "Modrinth lists it for players only";
        }
        return d;
    }
    public static bool SaysClientOnly(string jar)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jar);
            if (zip.GetEntry("fabric.mod.json") is { Length: < 1 << 20 } f)
            {
                using var r = new StreamReader(f.Open());
                using var doc = JsonDocument.Parse(r.ReadToEnd(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                return doc.RootElement.Str("environment") == "client";
            }
            if ((zip.GetEntry("META-INF/neoforge.mods.toml") ?? zip.GetEntry("META-INF/mods.toml")) is { Length: < 1 << 20 } t)
            {
                using var r = new StreamReader(t.Open());
                return ClientToml().IsMatch(r.ReadToEnd());
            }
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException or JsonException) { }
        return false;
    }
    [GeneratedRegex(@"^\s*clientSideOnly\s*=\s*true", RegexOptions.Multiline)] private static partial Regex ClientToml();

    /// <summary>This PC's address in the home network, for friends on the same Wi-Fi.</summary>
    public static string? LanAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
                .Select(n => n.GetIPProperties()).Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .SelectMany(p => p.UnicastAddresses).FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
        }
        catch (NetworkInformationException) { return null; }
    }
}

public enum ServerState { Stopped, Starting, Running, Stopping }

/// <summary>One running server. Its console is read line by line and commands go in the same way a person would type them.</summary>
public sealed partial class ServerRun : IDisposable
{
    public const int KeepLines = 500;
    private readonly Process _p;
    private readonly ServerStore _store;
    private readonly Lock _gate = new();
    private readonly Queue<string> _lines = new();
    private readonly List<string> _players = [];
    private TaskCompletionSource? _saved;
    public ServerInfo Info { get; }
    public ServerState State { get; private set; } = ServerState.Starting;
    public string? Trouble { get; private set; }
    public IReadOnlyList<string> Lines { get { lock (_gate) return [.. _lines]; } }
    public IReadOnlyList<string> Players { get { lock (_gate) return [.. _players]; } }
    public DateTime StartedUtc { get; } = DateTime.UtcNow;
    public int? ExitCode { get; private set; }
    public event Action<string>? Line;
    public event Action? Changed;

    public static ServerRun Start(ServerStore store, ServerInfo s, JavaHome java)
    {
        var si = new ProcessStartInfo(java.Exe) { WorkingDirectory = store.Dir(s), UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8, StandardInputEncoding = new System.Text.UTF8Encoding(false) };
        foreach (var a in new[] { $"-Xms{Math.Min(1024, s.MemoryMb)}M", $"-Xmx{s.MemoryMb}M", "-Dfile.encoding=UTF-8", "-Dstdout.encoding=UTF-8", "-Dstdin.encoding=UTF-8" }.Concat(s.Launch)) si.ArgumentList.Add(a);
        return new ServerRun(store, s, si);
    }

    private ServerRun(ServerStore store, ServerInfo s, ProcessStartInfo si)
    {
        (_store, Info) = (store, s);
        _p = new Process { StartInfo = si, EnableRaisingEvents = true };
        _p.OutputDataReceived += (_, e) => Read(e.Data);
        _p.ErrorDataReceived += (_, e) => Read(e.Data);
        _p.Exited += (_, _) => Ended();
        _p.Start();
        // Without this note nobody could find the server again, so it must not go on running.
        try { store.Save(s with { Pid = _p.Id, StartedUtc = _p.StartTime.ToUniversalTime() }); }
        catch { Kill(); throw; }
        _p.BeginOutputReadLine();
        _p.BeginErrorReadLine();
    }

    [GeneratedRegex(@"^[^<]*\]: Done \([\d.,]+s\)!")] private static partial Regex Ready();
    [GeneratedRegex(@"^[^<]*\]: ([A-Za-z0-9_]{1,16}) (joined|left) the game")] private static partial Regex JoinLeave();
    [GeneratedRegex(@"^[^<]*\]: Saved the (?:game|world)")] private static partial Regex Saved();
    [GeneratedRegex("\u001B\\[[0-9;?]*[A-Za-z]")] private static partial Regex Ansi();

    private void Read(string? raw)
    {
        if (raw is null) return;
        var l = Ansi().Replace(raw, "").TrimEnd();
        if (l.Length > 2000) l = l[..2000];
        var changed = false;
        lock (_gate)
        {
            _lines.Enqueue(l);
            if (_lines.Count > KeepLines) _lines.Dequeue();
            if (State == ServerState.Starting && Ready().IsMatch(l)) { State = ServerState.Running; changed = true; }
            // Chat lines carry <name> before the text, so nobody can fake one of these by typing it.
            else if (JoinLeave().Match(l) is { Success: true } m) { _players.Remove(m.Groups[1].Value); if (m.Groups[2].Value == "joined") _players.Add(m.Groups[1].Value); changed = true; }
            else if (Trouble is null && Explain(l) is { } t) { Trouble = t; changed = true; }
        }
        if (Saved().IsMatch(l)) _saved?.TrySetResult();
        Line?.Invoke(l);
        if (changed) Changed?.Invoke();
    }

    public static string? Explain(string l) =>
        l.Contains("FAILED TO BIND TO PORT", StringComparison.OrdinalIgnoreCase) ? "Another program or server already uses this port. Stop it, or pick another port."
        : l.Contains("OutOfMemoryError", StringComparison.Ordinal) || l.Contains("Could not reserve enough space", StringComparison.Ordinal) ? "It ran out of memory. Close other programs or change the memory setting."
        : l.Contains("UnsupportedClassVersionError", StringComparison.Ordinal) ? "A mod or the server needs a newer Java."
        : l.Contains("invalid dist DEDICATED_SERVER", StringComparison.Ordinal) || l.Contains("Cannot load class net.minecraft.client", StringComparison.Ordinal) || l.Contains("java.lang.NoClassDefFoundError: net/minecraft/client", StringComparison.Ordinal) ? "One of the mods only works for players, not on a server. The console names it. Remove it from the server's mods folder."
        : l.Contains("Incompatible mods found", StringComparison.Ordinal) || l.Contains("Missing or unsupported mandatory dependencies", StringComparison.Ordinal) ? "Some mods do not fit together or need another mod. The console says which."
        : l.Contains("You need to agree to the EULA", StringComparison.Ordinal) ? "Minecraft's licence has not been accepted in eula.txt." : null;

    private void Ended()
    {
        try { _p.WaitForExit(2000); ExitCode = _p.ExitCode; } catch (InvalidOperationException) { }
        lock (_gate) { State = ServerState.Stopped; _players.Clear(); }
        _saved?.TrySetResult();
        try { _store.Save(Info with { Pid = null, StartedUtc = null }); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
        Changed?.Invoke();
    }

    public void Send(string command)
    {
        command = new string([.. command.Where(c => !char.IsControl(c))]).Trim().TrimStart('/');
        if (command.Length == 0 || State == ServerState.Stopped) return;
        try { _p.StandardInput.WriteLine(command); _p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
    }

    /// <returns>False when it is still running after the wait.</returns>
    public async Task<bool> StopAsync(TimeSpan wait)
    {
        lock (_gate)
        {
            if (State == ServerState.Stopped) return true;
            State = ServerState.Stopping;
        }
        Changed?.Invoke();
        Send("stop");
        using var cts = new CancellationTokenSource(wait);
        try { await _p.WaitForExitAsync(cts.Token); return true; } catch (OperationCanceledException) { return false; }
    }
    public void Kill() { try { _p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }

    /// <summary>Holds the server's own saving still while the world is copied, so the copy is all from one moment.</summary>
    public async Task<FileInfo> BackUpAsync(IProgress<string>? progress, CancellationToken ct)
    {
        if (State != ServerState.Running) return await Task.Run(() => _store.BackUp(Info, progress, ct), ct);
        _saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Send("save-off");
        try
        {
            Send("save-all flush");
            if (await Task.WhenAny(_saved.Task, Task.Delay(TimeSpan.FromSeconds(60), ct)) != _saved.Task) throw new IOException("The server did not finish saving within a minute.");
            return await Task.Run(() => _store.BackUp(Info, progress, ct), ct);
        }
        finally { _saved = null; Send("save-on"); }
    }

    /// <summary>A server from an earlier SleekHub that ended without stopping it. The start time guards against a reused process number.</summary>
    public static Process? Orphan(ServerInfo s)
    {
        if (s.Pid is not { } pid || s.StartedUtc is not { } at) return null;
        try
        {
            var p = Process.GetProcessById(pid);
            if (p.ProcessName.StartsWith("java", StringComparison.OrdinalIgnoreCase) && Math.Abs((p.StartTime.ToUniversalTime() - at).TotalSeconds) < 2) return p;
            p.Dispose();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }
    public void Dispose() => _p.Dispose();
}
