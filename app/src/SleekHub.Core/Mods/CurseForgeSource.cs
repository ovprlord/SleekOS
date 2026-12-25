using System.Net.Http.Json;
using System.Text.Json;
using SleekHub.Core.Games;
using SleekHub.Core.Text;

namespace SleekHub.Core.Mods;

/// <summary>
/// CurseForge's official API (docs.curseforge.com). It requires a key, free from console.curseforge.com, which the user supplies.
/// Authors can forbid downloads from other apps; those files come back without a link and are opened on the website instead.
/// </summary>
public sealed class CurseForgeSource(HttpClient http, Func<string?> apiKey) : IModSource
{
    private const string Api = "https://api.curseforge.com/v1/";
    private const int Minecraft = 432;
    public ModSource Source => ModSource.CurseForge;
    public bool Available => !string.IsNullOrWhiteSpace(apiKey());

    private static int Class(ContentKind k) => k switch { ContentKind.ResourcePack => 12, ContentKind.Shader => 6552, ContentKind.Modpack => 4471, _ => 6 };
    private static int[] LoaderTypes(string? l) => l switch { "forge" => [1], "fabric" => [4], "quilt" => [5, 4], "neoforge" => [6], _ => [] };

    public async Task<IReadOnlyList<ModProject>> SearchAsync(string text, ContentKind kind, MinecraftTarget? t, int offset, CancellationToken ct, ModSort sort = ModSort.Best, ModCategory? category = null)
    {
        var cat = category is null ? "" : await CategoryAsync(kind, category, ct) is { } c ? "&categoryId=" + c : null;
        if (cat is null) return []; // nothing there matches the chosen subject
        var by = sort switch { ModSort.Downloads => 6, ModSort.Updated => 3, ModSort.Newest => 11, _ => string.IsNullOrWhiteSpace(text) ? 6 : 2 };
        var url = $"{Api}mods/search?gameId={Minecraft}&classId={Class(kind)}&pageSize=20&index={offset}&sortField={by}&sortOrder=desc{cat}&searchFilter={Uri.EscapeDataString(text.Trim())}";
        if (kind != ContentKind.Modpack && t?.MinecraftVersion is { } v)
        {
            url += "&gameVersion=" + Uri.EscapeDataString(v);
            // The API needs a game version for its loader filter and takes one type at a time.
            if (kind == ContentKind.Mod && LoaderTypes(t.LoaderId) is [.., var last]) url += "&modLoaderType=" + last;
        }
        using var doc = await GetAsync(url, ct);
        return [.. Items(doc).Select(MapProject)];
    }

    private readonly Dictionary<ContentKind, Dictionary<string, long>> _categories = [];
    private async Task<long?> CategoryAsync(ContentKind kind, ModCategory category, CancellationToken ct)
    {
        if (category.CurseForge is null) return null;
        Dictionary<string, long>? ids;
        lock (_categories) _categories.TryGetValue(kind, out ids);
        if (ids is null)
        {
            using var doc = await GetAsync($"{Api}categories?gameId={Minecraft}&classId={Class(kind)}", ct);
            ids = new(StringComparer.OrdinalIgnoreCase);
            foreach (var c in Items(doc)) if (c.Str("name") is { } n) ids.TryAdd(n, c.Long("id"));
            lock (_categories) _categories[kind] = ids;
        }
        return ids.TryGetValue(category.CurseForge, out var id) ? id : null;
    }

    public async Task<ModDetails> DetailsAsync(string id, CancellationToken ct)
    {
        if (!long.TryParse(id, out var n)) throw new ModException("Not a CurseForge project.");
        using var doc = await GetAsync($"{Api}mods/{n}", ct);
        using var text = await GetAsync($"{Api}mods/{n}/description", ct);
        var m = Data(doc);
        if (m.Long("id") == 0) throw new ModException("CurseForge sent an unexpected reply.");
        var pics = m.TryGetProperty("screenshots", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Where(x => ModManager.IsAllowedUrl(x.Str("url"))).Select(x => new ModPicture(x.Str("thumbnailUrl") is { } t && ModManager.IsAllowedUrl(t) ? t : x.Str("url")!, x.Str("url")!, x.Str("title"))).ToList() : [];
        var links = m.TryGetProperty("links", out var l) ? l : default;
        return new ModDetails(MapProject(m), RichDoc.Parse(Data(text) is { ValueKind: JsonValueKind.String } d ? d.GetString() : null, html: true), pics,
            m.TryGetProperty("categories", out var c) && c.ValueKind == JsonValueKind.Array ? [.. c.EnumerateArray().Select(x => x.Str("name")).OfType<string>()] : [],
            links.ValueKind == JsonValueKind.Object ? Http.Links(("Wiki", links.Str("wikiUrl")), ("Report a problem", links.Str("issuesUrl")), ("Source code", links.Str("sourceUrl"))) : [], null);
    }

    public async Task<IReadOnlyList<DocBlock>> ChangesAsync(ModFile f, CancellationToken ct)
    {
        if (!long.TryParse(f.ProjectId, out var m) || !long.TryParse(f.VersionId, out var n)) return [];
        using var doc = await GetAsync($"{Api}mods/{m}/files/{n}/changelog", ct);
        return RichDoc.Parse(Data(doc) is { ValueKind: JsonValueKind.String } d ? d.GetString() : null, html: true);
    }

    private static JsonElement Data(JsonDocument d) => d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("data", out var x) ? x : throw new ModException("CurseForge sent an unexpected reply.");

    private static IEnumerable<JsonElement> Items(JsonDocument d) => Http.Items(Data(d), "CurseForge");

    private ModProject MapProject(JsonElement m)
    {
        var page = m.TryGetProperty("links", out var l) ? l.Str("websiteUrl") : null;
        return new ModProject(Source, m.Long("id").ToString(), m.Str("slug") ?? "", m.Str("name") ?? "", m.Str("summary") ?? "",
            m.TryGetProperty("authors", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0 ? a[0].Str("name") : null,
            m.TryGetProperty("logo", out var g) && g.ValueKind == JsonValueKind.Object ? g.Str("thumbnailUrl") : null, m.Long("downloadCount"), m.Date("dateModified"),
            page is not null && page.StartsWith("https://", StringComparison.Ordinal) ? page : "https://www.curseforge.com/minecraft");
    }

    public async Task<IReadOnlyList<ModFile>> FilesAsync(string id, ContentKind kind, MinecraftTarget? t, CancellationToken ct)
    {
        if (!long.TryParse(id, out var n)) throw new ModException("Not a CurseForge project.");
        var url = $"{Api}mods/{n}/files?pageSize=50";
        if (kind != ContentKind.Modpack && t?.MinecraftVersion is { } v) url += "&gameVersion=" + Uri.EscapeDataString(v);
        using var doc = await GetAsync(url, ct);
        var files = Items(doc).Select(MapFile).OfType<ModFile>().ToList();
        if (kind == ContentKind.Mod && ModrinthSource.Loaders(t?.LoaderId) is { Length: > 0 } want) files = [.. files.Where(f => Fits(f, want))];
        return [.. files.OrderByDescending(f => f.PublishedUtc)];
    }

    /// <summary>Old files often list no loader at all; they predate anything but Forge.</summary>
    private static bool Fits(ModFile f, string[] want) => f.Loaders.Count == 0 ? want.Contains("forge") : f.Loaders.Any(l => want.Contains(l, StringComparer.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<ModProject>> ProjectsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        using var doc = await PostAsync(Api + "mods", new { modIds = ids.Select(long.Parse).Distinct().ToArray() }, ct);
        return [.. Items(doc).Select(MapProject)];
    }

    public async Task<IReadOnlyList<KnownFile>> IdentifyAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        var prints = new Dictionary<uint, string>();
        await Task.Run(() =>
        {
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (s.Length > 512 * 1024 * 1024) continue;
                    var b = new byte[s.Length];
                    s.ReadExactly(b);
                    prints[Fingerprint(b)] = f;
                }
                catch (Exception e) when (SafeIo.IsExpected(e)) { }
            }
        }, ct);
        if (prints.Count == 0) return [];
        using var doc = await PostAsync($"{Api}fingerprints/{Minecraft}", new { fingerprints = prints.Keys.ToArray() }, ct);
        var list = new List<KnownFile>();
        foreach (var m in Http.Items(Data(doc).ValueKind == JsonValueKind.Object && Data(doc).TryGetProperty("exactMatches", out var hits) ? hits : default, "CurseForge"))
            if (m.TryGetProperty("file", out var f) && MapFile(f) is { } file && prints.TryGetValue((uint)f.Long("fileFingerprint"), out var path)) list.Add(new KnownFile(path, file));
        return list;
    }

    public async Task<IReadOnlyList<(KnownFile, ModFile)>> UpdatesAsync(IReadOnlyList<KnownFile> files, MinecraftTarget t, bool beta, CancellationToken ct) =>
        [.. (await LatestAsync(files, t, beta, ct)).Where(x => x.Fits.VersionId != x.Old.Current.VersionId && x.Fits.PublishedUtc > x.Old.Current.PublishedUtc)];

    public async Task<IReadOnlyList<(KnownFile Old, ModFile Fits)>> LatestAsync(IReadOnlyList<KnownFile> files, MinecraftTarget t, bool beta, CancellationToken ct)
    {
        var res = new List<(KnownFile, ModFile)>();
        if (t.MinecraftVersion is null) return res;
        using var gate = new SemaphoreSlim(4);
        var tasks = files.Select(async f =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var kind = f.Path.Contains("resourcepacks", StringComparison.Ordinal) || f.Path.Contains("shaderpacks", StringComparison.Ordinal) ? ContentKind.ResourcePack : ContentKind.Mod;
                var all = await FilesAsync(f.Current.ProjectId, kind, t, ct);
                var best = all.FirstOrDefault(x => beta || x.Channel == ReleaseChannel.Release);
                return best is not null ? (f, best) : ((KnownFile, ModFile)?)null;
            }
            catch (ModException) when (!ct.IsCancellationRequested) { return null; } // delisted project: nothing to update to
            finally { gate.Release(); }
        }).ToList();
        foreach (var r in await Task.WhenAll(tasks)) if (r is { } x) res.Add(x);
        return res;
    }

    private ModFile? MapFile(JsonElement f)
    {
        if (f.Str("fileName") is not { } name) return null;
        var tags = f.Strings("gameVersions");
        string? Hash(int algo) => f.TryGetProperty("hashes", out var hs) && hs.ValueKind == JsonValueKind.Array ? hs.EnumerateArray().Where(h => h.Long("algo") == algo).Select(h => h.Str("value")).FirstOrDefault() : null;
        string[] loaders = ["Forge", "Fabric", "Quilt", "NeoForge"];
        return new ModFile
        {
            Source = Source, ProjectId = f.Long("modId").ToString(), VersionId = f.Long("id").ToString(), VersionName = f.Str("displayName") ?? name, FileName = name, Url = f.Str("downloadUrl"),
            Sha1 = Hash(1), Size = f.Long("fileLength"), PublishedUtc = f.Date("fileDate"),
            Channel = f.Long("releaseType") switch { 2 => ReleaseChannel.Beta, 3 => ReleaseChannel.Alpha, _ => ReleaseChannel.Release },
            GameVersions = [.. tags.Where(t => t.Length > 0 && char.IsAsciiDigit(t[0]))], Loaders = [.. tags.Where(t => loaders.Contains(t, StringComparer.OrdinalIgnoreCase)).Select(t => t.ToLowerInvariant())],
            Requires = f.TryGetProperty("dependencies", out var d) && d.ValueKind == JsonValueKind.Array ? [.. d.EnumerateArray().Where(x => x.Long("relationType") == 3).Select(x => new ModDependency(x.Long("modId").ToString(), null))] : [],
        };
    }

    /// <summary>CurseForge identifies files by MurmurHash2 (seed 1) over their bytes with whitespace removed.</summary>
    public static uint Fingerprint(ReadOnlySpan<byte> data)
    {
        const uint m = 0x5bd1e995;
        uint len = 0;
        foreach (var b in data) if (b is not (9 or 10 or 13 or 32)) len++;
        uint h = 1 ^ len, k = 0;
        var shift = 0;
        foreach (var b in data)
        {
            if (b is 9 or 10 or 13 or 32) continue;
            k |= (uint)b << shift;
            shift += 8;
            if (shift != 32) continue;
            k *= m; k ^= k >> 24; k *= m;
            h *= m; h ^= k;
            k = 0; shift = 0;
        }
        if (shift > 0) { h ^= k; h *= m; }
        h ^= h >> 13; h *= m; h ^= h >> 15;
        return h;
    }

    private Task<JsonDocument> GetAsync(string url, CancellationToken ct) => SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
    private Task<JsonDocument> PostAsync(string url, object body, CancellationToken ct) => SendAsync(() => new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) }, ct);

    private Task<JsonDocument> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        var key = apiKey()?.Trim();
        if (string.IsNullOrEmpty(key)) throw new ModException("CurseForge needs an API key. Add yours in Settings.");
        return Http.JsonAsync(http, "CurseForge", () => { var r = make(); r.Headers.TryAddWithoutValidation("x-api-key", key); return r; }, ct);
    }
}
