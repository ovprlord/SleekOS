using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Text;

namespace SleekHub.Core.Minecraft;

/// <summary>
/// Reads Prism Launcher's data folder and builds launch commands for it.
/// SleekHub never opens accounts.json: it holds Microsoft login tokens and nothing here needs it. Prism does the signing in.
/// </summary>
public sealed partial class PrismService(IRegistryReader reg, KnownPaths paths, Func<string?>? exeOverride = null)
{
    // ---------- locating ----------

    public IReadOnlyList<PrismInstall> FindInstalls()
    {
        var list = new List<PrismInstall>();
        var custom = exeOverride?.Invoke();
        var customIsMmc = custom is not null && Path.GetFileName(custom).StartsWith("MultiMC", StringComparison.OrdinalIgnoreCase);

        var prism = SafeIo.FirstExisting(
        [
            customIsMmc ? null : custom,
            Path.Combine(paths.LocalAppData, "Programs", "PrismLauncher", "prismlauncher.exe"),
            CommandLine.Executable(reg.GetString(RegRoot.CurrentUser, @"Software\Classes\prismlauncher\shell\open\command", "")),
            CommandLine.Executable(reg.GetString(RegRoot.CurrentUser, @"Software\Classes\curseforge\shell\open\command", "")) is { } h && h.EndsWith("prismlauncher.exe", StringComparison.OrdinalIgnoreCase) ? h : null,
            .. FromUninstall("PrismLauncher", "prismlauncher.exe"),
            Path.Combine(paths.ProgramFiles, "PrismLauncher", "prismlauncher.exe"),
            Path.Combine(paths.ProgramFilesX86, "PrismLauncher", "prismlauncher.exe"),
            Path.Combine(paths.UserProfile, "scoop", "apps", "prismlauncher", "current", "prismlauncher.exe"),
            .. Portable("prismlauncher.exe"),
        ]);
        if (prism is not null && Describe(PrismFlavor.Prism, prism, Path.Combine(paths.RoamingAppData, "PrismLauncher"), "prismlauncher.cfg") is { } p) list.Add(p);

        var mmc = SafeIo.FirstExisting(
        [
            customIsMmc ? custom : null,
            Path.Combine(paths.UserProfile, "scoop", "apps", "multimc", "current", "MultiMC.exe"),
            .. Portable("MultiMC.exe"),
        ]);
        if (mmc is not null && Describe(PrismFlavor.MultiMc, mmc, Path.GetDirectoryName(mmc)!, "multimc.cfg") is { } m) list.Add(m);
        return list;
    }

    private IEnumerable<string?> FromUninstall(string prefix, string exe)
    {
        const string un = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var root in new[] { RegRoot.CurrentUser, RegRoot.LocalMachine })
        foreach (var k in reg.SubKeys(root, un).Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            if (reg.GetString(root, $@"{un}\{k}", "InstallLocation") is { Length: > 0 } loc) yield return Path.Combine(loc.Trim('"'), exe);
    }

    /// <summary>Portable copies: the usual places people unzip them, one level deep only so this stays instant.</summary>
    private IEnumerable<string?> Portable(string exe)
    {
        string[] roots =
        [
            Path.Combine(paths.UserProfile, "Desktop"), Path.Combine(paths.UserProfile, "Downloads"), Path.Combine(paths.UserProfile, "Documents"),
            Path.Combine(paths.UserProfile, "Games"), .. paths.FixedDriveRoots, .. paths.FixedDriveRoots.Select(d => Path.Combine(d, "Games")),
        ];
        foreach (var r in roots)
        foreach (var d in SafeIo.Dirs(r))
        {
            var n = Path.GetFileName(d);
            if (n.Contains("prism", StringComparison.OrdinalIgnoreCase) || n.Contains("multimc", StringComparison.OrdinalIgnoreCase)) yield return Path.Combine(d, exe);
        }
    }

    private static PrismInstall? Describe(PrismFlavor flavor, string exe, string defaultData, string cfgName)
    {
        exe = Path.GetFullPath(exe);
        var exeDir = Path.GetDirectoryName(exe)!;
        var portable = flavor == PrismFlavor.MultiMc || File.Exists(Path.Combine(exeDir, "portable.txt"));
        var data = portable
            ? flavor == PrismFlavor.Prism && Directory.Exists(Path.Combine(exeDir, "UserData")) ? Path.Combine(exeDir, "UserData") : exeDir
            : defaultData;
        if (!Directory.Exists(data)) return null;
        var cfg = SafeIo.ReadText(Path.Combine(data, cfgName)) is { } t ? Ini.Parse(t) : [];
        string Dir(string key, string fallback)
        {
            var v = cfg.GetValueOrDefault(key);
            return Path.GetFullPath(Path.Combine(data, string.IsNullOrWhiteSpace(v) ? fallback : v));
        }
        return new PrismInstall(flavor, exe, data, Dir("InstanceDir", "instances"), Dir("IconsDir", "icons"));
    }

    // ---------- instances ----------

    public static IReadOnlyList<PrismInstance> ReadInstances(PrismInstall install)
    {
        var groups = ReadGroups(Path.Combine(install.InstancesDir, "instgroups.json"));
        var list = new List<PrismInstance>();
        foreach (var dir in SafeIo.Dirs(install.InstancesDir))
        {
            var id = Path.GetFileName(dir);
            if (id.StartsWith('.') || id.StartsWith('_')) continue; // .tmp / _LAUNCHER_TEMP staging folders
            if (SafeIo.ReadText(Path.Combine(dir, "instance.cfg")) is not { } text) continue;
            var cfg = Ini.Parse(text);
            var (mc, loader, loaderVer) = ReadPack(Path.Combine(dir, "mmc-pack.json"));
            list.Add(new PrismInstance
            {
                Id = id,
                Dir = dir,
                Name = cfg.GetValueOrDefault("name") is { Length: > 0 } n ? n : id,
                MinecraftVersion = mc,
                Loader = loader,
                LoaderVersion = loaderVer,
                Group = groups.GetValueOrDefault(id),
                Notes = NullIfEmpty(cfg.GetValueOrDefault("notes")),
                IconPath = FindIcon(install, dir, cfg.GetValueOrDefault("iconKey")),
                ModpackName = NullIfEmpty(cfg.GetValueOrDefault("ManagedPackName")),
                ModpackVersion = NullIfEmpty(cfg.GetValueOrDefault("ManagedPackVersionName")),
                ModpackSource = cfg.GetValueOrDefault("ManagedPackType") switch { "modrinth" => Mods.ModSource.Modrinth, "flame" => Mods.ModSource.CurseForge, _ => null },
                ModpackId = NullIfEmpty(cfg.GetValueOrDefault("ManagedPackID")),
                ModpackVersionId = NullIfEmpty(cfg.GetValueOrDefault("ManagedPackVersionID")),
                TotalPlayed = TimeSpan.FromSeconds(Math.Clamp(Long(cfg.GetValueOrDefault("totalTimePlayed")) ?? 0, 0, int.MaxValue)),
                LastLaunchUtc = Millis(Long(cfg.GetValueOrDefault("lastLaunchTime"))),
            });
        }
        return list;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static long? Long(string? s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static DateTime? Millis(long? ms) => ms is > 0 and < 32503680000000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).UtcDateTime : null;

    private static Dictionary<string, string> ReadGroups(string path)
    {
        var d = new Dictionary<string, string>();
        if (SafeIo.ReadText(path) is not { } t) return d;
        try
        {
            using var doc = JsonDocument.Parse(t);
            if (!doc.RootElement.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Object) return d;
            foreach (var g in groups.EnumerateObject())
                if (g.Name.Length > 0 && g.Value.ValueKind == JsonValueKind.Object && g.Value.TryGetProperty("instances", out var ids) && ids.ValueKind == JsonValueKind.Array)
                    foreach (var i in ids.EnumerateArray())
                        if (i.GetString() is { } id) d[id] = g.Name;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return d;
    }

    private static (string? Mc, string? Loader, string? LoaderVersion) ReadPack(string path)
    {
        string? mc = null, loader = null, ver = null;
        if (SafeIo.ReadText(path) is not { } t) return default;
        try
        {
            using var doc = JsonDocument.Parse(t);
            if (!doc.RootElement.TryGetProperty("components", out var comps) || comps.ValueKind != JsonValueKind.Array) return default;
            foreach (var c in comps.EnumerateArray())
            {
                var v = c.Str("version") ?? c.Str("cachedVersion");
                var name = c.Str("uid") switch
                {
                    "net.minecraft" => "",
                    "net.fabricmc.fabric-loader" => "Fabric",
                    "org.quiltmc.quilt-loader" => "Quilt",
                    "net.minecraftforge" => "Forge",
                    "net.neoforged" => "NeoForge",
                    "com.mumfrey.liteloader" => "LiteLoader",
                    _ => null,
                };
                if (name == "") mc = v;
                else if (name is not null) (loader, ver) = (name, v);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return (mc, loader, ver);
    }

    private static readonly string[] IconExt = [".png", ".jpg", ".jpeg", ".webp", ".ico", ".gif", ".bmp"];

    private static string? FindIcon(PrismInstall install, string dir, string? key)
    {
        if (!string.IsNullOrEmpty(key) && key.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        {
            // A pack's own icon can be saved without an extension. What it is gets read from its contents.
            if (File.Exists(Path.Combine(install.IconsDir, key)) && !key.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return Path.Combine(install.IconsDir, key);
            foreach (var e in IconExt)
                if (File.Exists(Path.Combine(install.IconsDir, key + e))) return Path.Combine(install.IconsDir, key + e);
        }
        return SafeIo.FirstExisting(Path.Combine(dir, ".minecraft", "icon.png"), Path.Combine(dir, "minecraft", "icon.png"));
    }

    // ---------- instance contents ----------

    public static PrismInstanceDetails ReadDetails(PrismInstance inst, CancellationToken ct = default) => ReadGameDir(inst.GameDir, ct);

    public static PrismInstanceDetails ReadGameDir(string game, CancellationToken ct = default)
    {
        var worlds = new List<MinecraftWorld>();
        foreach (var w in SafeIo.Dirs(Path.Combine(game, "saves")))
        {
            ct.ThrowIfCancellationRequested();
            if (ReadWorld(w) is { } world) worlds.Add(world);
        }
        var mods = new List<MinecraftMod>();
        foreach (var f in SafeIo.Files(Path.Combine(game, "mods")))
        {
            ct.ThrowIfCancellationRequested();
            var enabled = f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            if (!enabled && !f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)) continue;
            var (name, ver, icon, wide) = ReadModInfo(f);
            mods.Add(new MinecraftMod(f, name ?? ModNameFromFile(f), ver, enabled, SizeOf(f), icon, wide));
        }
        var log = Path.Combine(game, "logs", "latest.log");
        return new PrismInstanceDetails(
            [.. worlds.OrderByDescending(w => w.LastPlayedUtc ?? DateTime.MinValue)],
            ReadServers(Path.Combine(game, "servers.dat")),
            [.. mods.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)],
            CountPacks(Path.Combine(game, "resourcepacks")), CountPacks(Path.Combine(game, "shaderpacks")),
            Screenshots(game), File.Exists(log) ? log : null,
            [.. SafeIo.Files(Path.Combine(game, "crash-reports"), "*.txt").OrderByDescending(f => f, StringComparer.Ordinal)]);
    }

    /// <summary>Newest first. Minecraft names screenshots by timestamp, so name order is date order.</summary>
    public static IReadOnlyList<string> Screenshots(string gameDir) =>
        [.. SafeIo.Files(Path.Combine(gameDir, "screenshots"), "*.png").OrderByDescending(f => f, StringComparer.Ordinal)];

    private static int CountPacks(string dir) => SafeIo.Files(dir, "*.zip").Length + SafeIo.Dirs(dir).Length;
    private static long SizeOf(string f) { try { return new FileInfo(f).Length; } catch (Exception e) when (SafeIo.IsExpected(e)) { return 0; } }

    private static MinecraftWorld? ReadWorld(string dir)
    {
        if (Nbt.ReadFile(Path.Combine(dir, "level.dat"))?.GetValueOrDefault("Data") is not Dictionary<string, object?> d) return null;
        var id = Path.GetFileName(dir);
        var icon = Path.Combine(dir, "icon.png");
        return new MinecraftWorld(id,
            d.GetValueOrDefault("LevelName") as string is { Length: > 0 } n ? StripCodes(n) : id,
            File.Exists(icon) ? icon : null,
            d.GetValueOrDefault("LastPlayed") is long ms ? Millis(ms) : null,
            d.GetValueOrDefault("GameType") switch { 0 => "Survival", 1 => "Creative", 2 => "Adventure", 3 => "Spectator", _ => null },
            (d.GetValueOrDefault("Version") as Dictionary<string, object?>)?.GetValueOrDefault("Name") as string,
            d.GetValueOrDefault("hardcore") is sbyte and not 0);
    }

    private static IReadOnlyList<MinecraftServer> ReadServers(string path)
    {
        if (Nbt.ReadFile(path)?.GetValueOrDefault("servers") is not List<object?> l) return [];
        return [.. l.OfType<Dictionary<string, object?>>()
            .Where(s => s.GetValueOrDefault("hidden") is not (sbyte and not 0))
            .Select(s => new MinecraftServer(StripCodes(s.GetValueOrDefault("name") as string ?? "Minecraft Server"), (s.GetValueOrDefault("ip") as string ?? "").Trim(), s.GetValueOrDefault("icon") is string { Length: > 0 and < 200_000 } i ? "data:image/png;base64," + i : null))
            .Where(s => IsValidServer(s.Address))];
    }

    private static string StripCodes(string s) => FormatCodes().Replace(s, "").Trim();
    [GeneratedRegex("§.")] private static partial Regex FormatCodes();
    [GeneratedRegex(@"^[A-Za-z0-9._\-\[\]:]{1,255}$")] private static partial Regex ServerAddress();
    [GeneratedRegex("""^\s*displayName\s*=\s*["'](?<v>[^"'\r\n]+)["']""", RegexOptions.Multiline)] private static partial Regex TomlName();
    [GeneratedRegex("""^\s*version\s*=\s*["'](?<v>[^"'\r\n]+)["']""", RegexOptions.Multiline)] private static partial Regex TomlVersion();
    [GeneratedRegex("""^\s*logoFile\s*=\s*["'](?<v>[^"'\r\n]+)["']""", RegexOptions.Multiline)] private static partial Regex TomlLogo();
    [GeneratedRegex(@"[-_+ ]v?\d.*$")] private static partial Regex VersionSuffix();

    /// <summary>Also rejects a leading dash so an address can never be read as a command-line switch.</summary>
    public static bool IsValidServer(string a) => ServerAddress().IsMatch(a) && a[0] != '-';

    private static string ModNameFromFile(string f)
    {
        var n = Path.GetFileName(f).Replace(".disabled", "", StringComparison.OrdinalIgnoreCase);
        n = VersionSuffix().Replace(Path.GetFileNameWithoutExtension(n), "");
        return n.Length > 0 ? n : Path.GetFileName(f);
    }

    private static (string? Name, string? Version, string? Icon, bool Wide) ReadModInfo(string jar)
    {
        try
        {
            using var fs = new FileStream(jar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            if (Text("fabric.mod.json") is { } fabric)
            {
                using var doc = JsonDocument.Parse(fabric, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                return With(doc.RootElement.Str("name") ?? doc.RootElement.Str("id"), doc.RootElement.Str("version"), IconOf(doc.RootElement));
            }
            if (Text("quilt.mod.json") is { } quilt)
            {
                using var doc = JsonDocument.Parse(quilt);
                if (doc.RootElement.TryGetProperty("quilt_loader", out var q))
                    return q.TryGetProperty("metadata", out var md) ? With(md.Str("name") ?? q.Str("id"), q.Str("version"), IconOf(md)) : With(q.Str("id"), q.Str("version"), null);
            }
            if ((Text("META-INF/neoforge.mods.toml") ?? Text("META-INF/mods.toml")) is { } toml)
            {
                var n = TomlName().Match(toml);
                var v = TomlVersion().Match(toml);
                return With(n.Success ? n.Groups["v"].Value : null, v.Success ? v.Groups["v"].Value : null, TomlLogo().Match(toml) is { Success: true } l ? l.Groups["v"].Value : null);
            }
            return default;

            (string?, string?, string?, bool) With(string? name, string? version, string? icon)
            {
                var path = icon?.Replace('\\', '/').TrimStart('.', '/');
                var e = (path is { Length: > 0 } ? zip.GetEntry(path) : null) ?? zip.GetEntry("pack.png") ?? zip.GetEntry("icon.png") ?? zip.GetEntry("logo.png");
                return e is { Length: > 0 and < 4 * 1024 * 1024 } ? (name, Clean(version), e.FullName, IsWide(e)) : (name, Clean(version), null, false);
            }

            string? Text(string entry)
            {
                var e = zip.GetEntry(entry);
                if (e is null || e.Length > 1024 * 1024) return null;
                using var r = new StreamReader(e.Open());
                return r.ReadToEnd();
            }
        }
        catch (Exception e) when (SafeIo.IsExpected(e) || e is InvalidDataException or JsonException or InvalidOperationException) { return default; }

        static string? Clean(string? v) => v is null || v.Contains("${", StringComparison.Ordinal) ? null : v;
    }

    /// <summary>Fabric and Quilt allow one path, or several by size.</summary>
    private static string? IconOf(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("icon", out var i)) return null;
        if (i.ValueKind == JsonValueKind.String) return i.GetString();
        if (i.ValueKind != JsonValueKind.Object) return null;
        var all = i.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => (Size: int.TryParse(p.Name, out var n) ? n : 0, Path: p.Value.GetString())).OrderBy(p => p.Size).ToList();
        return (all.FirstOrDefault(p => p.Size >= 64).Path ?? all.LastOrDefault().Path);
    }

    /// <summary>Forge mods often carry a banner instead of an icon. A PNG states its size in its first bytes.</summary>
    private static bool IsWide(ZipArchiveEntry e)
    {
        Span<byte> h = stackalloc byte[24];
        using var s = e.Open();
        if (s.ReadAtLeast(h, 24, false) < 24 || h[1] != 'P' || h[2] != 'N' || h[3] != 'G') return false;
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(h[16..]) > 1.5 * System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(h[20..]);
    }

    /// <summary>
    /// Turns a mod on or off exactly as Prism does: by adding or removing the ".disabled" suffix. Nothing is deleted.
    /// </summary>
    public static MinecraftMod SetModEnabled(MinecraftMod mod, bool enabled)
    {
        if (mod.Enabled == enabled) return mod;
        var target = enabled ? mod.FilePath[..^".disabled".Length] : mod.FilePath + ".disabled";
        if (File.Exists(target)) throw new IOException($"Another copy named {Path.GetFileName(target)} is already in the mods folder.");
        File.Move(mod.FilePath, target);
        return mod with { FilePath = target, Enabled = enabled };
    }

    // ---------- launching ----------

    private static LaunchSpec Spec(PrismInstall i, params string[] extra) => new(LaunchKind.Executable, i.ExePath, extra, Path.GetDirectoryName(i.ExePath));

    public static LaunchSpec Open(PrismInstall i) => Spec(i);
    public static LaunchSpec Launch(PrismInstall i, string instanceId) => Spec(i, "--launch", instanceId);
    /// <summary>Opens Prism's own window for the instance (mods, versions, settings, logs).</summary>
    public static LaunchSpec Show(PrismInstall i, string instanceId) =>
        i.Flavor == PrismFlavor.Prism ? Spec(i, "--show", instanceId) : Open(i);

    public static LaunchSpec JoinServer(PrismInstall i, string instanceId, string address) =>
        IsValidServer(address) ? Spec(i, "--launch", instanceId, "--server", address) : throw new ArgumentException("That is not a valid server address.", nameof(address));

    /// <summary>Prism passes this to Minecraft's quick play, which exists from 1.20 on.</summary>
    public static bool SupportsJoinWorld(PrismInstall i, PrismInstance inst) => i.Flavor == PrismFlavor.Prism && AtLeast(inst.MinecraftVersion, 1, 20);
    public static LaunchSpec JoinWorld(PrismInstall i, string instanceId, string worldFolder) => Spec(i, "--launch", instanceId, "--world", worldFolder);

    /// <summary>Hands a modpack file (.mrpack or .zip) to Prism's import dialog.</summary>
    public static LaunchSpec Import(PrismInstall i, string file) => Spec(i, "--import", file);

    public static bool AtLeast(string? version, int major, int minor)
    {
        var p = version?.Split('.', '-');
        if (p is null || p.Length < 2 || !int.TryParse(p[0], out var a) || !int.TryParse(p[1], out var b)) return false;
        return a > major || (a == major && b >= minor);
    }
}
