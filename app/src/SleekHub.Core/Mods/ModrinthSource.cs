using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using SleekHub.Core.Games;
using SleekHub.Core.Text;

namespace SleekHub.Core.Mods;

/// <summary>Modrinth's public API (docs.modrinth.com). No key or account needed.</summary>
public sealed class ModrinthSource(HttpClient http) : IModSource
{
    private const string Api = "https://api.modrinth.com/v2/";
    public ModSource Source => ModSource.Modrinth;
    public bool Available => true;

    private static string Type(ContentKind k) => k switch { ContentKind.ResourcePack => "resourcepack", ContentKind.Shader => "shader", ContentKind.Modpack => "modpack", _ => "mod" };

    /// <summary>Quilt runs nearly all Fabric mods, so Fabric builds count as compatible there.</summary>
    public static string[] Loaders(string? loader) => loader switch { null => [], "quilt" => ["quilt", "fabric"], var l => [l] };

    public async Task<IReadOnlyList<ModProject>> SearchAsync(string text, ContentKind kind, MinecraftTarget? t, int offset, CancellationToken ct, ModSort sort = ModSort.Best, ModCategory? category = null)
    {
        var facets = new List<string[]> { new[] { "project_type:" + Type(kind) } };
        if (kind != ContentKind.Modpack && t is not null)
        {
            if (t.MinecraftVersion is { } v) facets.Add(["versions:" + v]);
            if (kind == ContentKind.Mod && Loaders(t.LoaderId) is { Length: > 0 } l) facets.Add([.. l.Select(x => "categories:" + x)]);
        }
        if (category is not null) facets.Add(["categories:" + category.Modrinth]);
        var index = sort switch { ModSort.Downloads => "downloads", ModSort.Updated => "updated", ModSort.Newest => "newest", _ => string.IsNullOrWhiteSpace(text) ? "downloads" : "relevance" };
        var url = $"{Api}search?limit=20&offset={offset}&index={index}&query={Uri.EscapeDataString(text.Trim())}&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}";
        using var doc = await GetAsync(url, ct);
        return [.. Http.Items(doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("hits", out var hits) ? hits : default, "Modrinth").Where(h => h.Str("project_id") is not null).Select(h => new ModProject(Source, h.Str("project_id")!, h.Str("slug") ?? h.Str("project_id")!, h.Str("title") ?? "", h.Str("description") ?? "",
            h.Str("author"), h.Str("icon_url"), h.Long("downloads"), h.Date("date_modified"), $"https://modrinth.com/{Type(kind)}/{h.Str("slug")}"))];
    }

    public async Task<IReadOnlyList<ModFile>> FilesAsync(string id, ContentKind kind, MinecraftTarget? t, CancellationToken ct)
    {
        var q = new List<string>();
        if (kind != ContentKind.Modpack && t is not null)
        {
            if (t.MinecraftVersion is { } v) q.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { v })));
            if (kind == ContentKind.Mod && Loaders(t.LoaderId) is { Length: > 0 } l) q.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(l)));
        }
        using var doc = await GetAsync($"{Api}project/{Uri.EscapeDataString(id)}/version?{string.Join('&', q)}", ct);
        return [.. Http.Items(doc.RootElement, "Modrinth").Select(Map).OfType<ModFile>().OrderByDescending(f => f.PublishedUtc)];
    }

    public async Task<IReadOnlyList<ModProject>> ProjectsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var list = new List<ModProject>();
        foreach (var chunk in ids.Distinct().Chunk(100))
        {
            using var doc = await GetAsync($"{Api}projects?ids={Uri.EscapeDataString(JsonSerializer.Serialize(chunk))}", ct);
            list.AddRange(Http.Items(doc.RootElement, "Modrinth").Where(p => p.Str("id") is not null).Select(Project));
        }
        return list;
    }

    private static JsonElement Object(JsonDocument d) => d.RootElement.ValueKind == JsonValueKind.Object ? d.RootElement : throw new ModException("Modrinth sent an unexpected reply.");
    private ModProject Project(JsonElement p) => new(Source, p.Str("id")!, p.Str("slug") ?? p.Str("id")!, p.Str("title") ?? "", p.Str("description") ?? "", null,
        p.Str("icon_url"), p.Long("downloads"), p.Date("updated"), $"https://modrinth.com/{p.Str("project_type") ?? "mod"}/{p.Str("slug")}");

    public async Task<ModDetails> DetailsAsync(string id, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api}project/{Uri.EscapeDataString(id)}", ct);
        var p = Object(doc);
        if (p.Str("id") is null) throw new ModException("Modrinth sent an unexpected reply.");
        var pics = p.TryGetProperty("gallery", out var g) && g.ValueKind == JsonValueKind.Array
            ? g.EnumerateArray().Where(x => ModManager.IsAllowedUrl(x.Str("url"))).OrderByDescending(x => x.TryGetProperty("featured", out var f) && f.ValueKind == JsonValueKind.True).ThenBy(x => x.Long("ordering"))
                .Select(x => new ModPicture(x.Str("url")!, x.Str("raw_url") is { } raw && ModManager.IsAllowedUrl(raw) ? raw : x.Str("url")!, x.Str("title") ?? x.Str("description"))).ToList() : [];
        return new ModDetails(Project(p), RichDoc.Parse(p.Str("body")), pics, p.Strings("categories"),
            Http.Links(("Wiki", p.Str("wiki_url")), ("Report a problem", p.Str("issues_url")), ("Source code", p.Str("source_url")), ("Discord", p.Str("discord_url"))),
            p.TryGetProperty("license", out var l) && l.ValueKind == JsonValueKind.Object ? l.Str("id") : null);
    }

    public async Task<IReadOnlyList<DocBlock>> ChangesAsync(ModFile f, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api}version/{Uri.EscapeDataString(f.VersionId)}", ct);
        return RichDoc.Parse(doc.RootElement.Str("changelog"));
    }

    /// <summary>All fitting versions with their notes, in one request.</summary>
    public async Task<IReadOnlyList<ModNote>> NotesAsync(string id, MinecraftTarget t, CancellationToken ct)
    {
        var q = new List<string> { "include_changelog=true" };
        if (t.MinecraftVersion is { } v) q.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { v })));
        if (Loaders(t.LoaderId) is { Length: > 0 } l) q.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(l)));
        using var doc = await GetAsync($"{Api}project/{Uri.EscapeDataString(id)}/version?{string.Join('&', q)}", ct);
        return [.. doc.RootElement.EnumerateArray().Select(x => (File: Map(x), Text: x.Str("changelog"))).Where(x => x.File is not null).Select(x => new ModNote(x.File!, RichDoc.Parse(x.Text)))];
    }

    public async Task<IReadOnlyList<KnownFile>> IdentifyAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        var byHash = await HashAsync(files, ct);
        var list = new List<KnownFile>();
        foreach (var chunk in byHash.Keys.Chunk(200))
        {
            using var doc = await PostAsync(Api + "version_files", new { hashes = chunk, algorithm = "sha512" }, ct);
            foreach (var p in Object(doc).EnumerateObject())
                if (byHash.TryGetValue(p.Name, out var path) && Map(p.Value, p.Name) is { } f) list.Add(new KnownFile(path, f));
        }
        return list;
    }

    public async Task<IReadOnlyList<(KnownFile, ModFile)>> UpdatesAsync(IReadOnlyList<KnownFile> files, MinecraftTarget t, bool beta, CancellationToken ct) =>
        [.. (await LatestAsync(files, t, beta, ct)).Where(x => x.Fits.VersionId != x.Old.Current.VersionId && x.Fits.Sha512 != x.Old.Current.Sha512 && x.Fits.PublishedUtc > x.Old.Current.PublishedUtc)];

    public async Task<IReadOnlyList<(KnownFile Old, ModFile Fits)>> LatestAsync(IReadOnlyList<KnownFile> files, MinecraftTarget t, bool beta, CancellationToken ct)
    {
        var res = new List<(KnownFile, ModFile)>();
        if (t.MinecraftVersion is null) return res;
        var known = files.Where(f => f.Current.Sha512 is not null).GroupBy(f => f.Current.Sha512!).ToDictionary(g => g.Key, g => g.First());
        foreach (var chunk in known.Keys.Chunk(200))
        {
            // Resource packs and shaders report their own "loaders", so only filter by loader when there is one.
            object body = beta
                ? new { hashes = chunk, algorithm = "sha512", loaders = AllLoaders(t), game_versions = new[] { t.MinecraftVersion } }
                : new { hashes = chunk, algorithm = "sha512", loaders = AllLoaders(t), game_versions = new[] { t.MinecraftVersion }, version_types = new[] { "release" } };
            using var doc = await PostAsync(Api + "version_files/update", body, ct);
            foreach (var p in Object(doc).EnumerateObject())
                if (known.TryGetValue(p.Name, out var old) && Map(p.Value) is { } f) res.Add((old, f));
        }
        return res;
    }

    private static string[] AllLoaders(MinecraftTarget t) => [.. Loaders(t.LoaderId), "minecraft", "iris", "optifine", "canvas", "vanilla"];

    private static async Task<Dictionary<string, string>> HashAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        var d = new Dictionary<string, string>();
        foreach (var f in files)
        {
            try
            {
                await using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, true);
                d[Convert.ToHexStringLower(await SHA512.HashDataAsync(s, ct))] = f;
            }
            catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
        return d;
    }

    private ModFile? Map(JsonElement v) => Map(v, null);
    private ModFile? Map(JsonElement v, string? hash)
    {
        if (v.Str("project_id") is null || v.Str("id") is null || !v.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() == 0) return null;
        JsonElement? pick = null;
        foreach (var x in files.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
        {
            var h = x.TryGetProperty("hashes", out var hs) ? hs.Str("sha512") : null;
            if (hash is not null ? h == hash : x.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True) { pick = x; break; }
        }
        var f = pick ?? files[0];
        if (f.ValueKind != JsonValueKind.Object) return null;
        var hashes = f.TryGetProperty("hashes", out var hh) ? hh : default;
        return new ModFile
        {
            Source = Source, ProjectId = v.Str("project_id")!, VersionId = v.Str("id")!, VersionName = v.Str("version_number") ?? "", FileName = f.Str("filename") ?? "",
            Url = f.Str("url"), Sha1 = hashes.Str("sha1"), Sha512 = hashes.Str("sha512"), Size = f.Long("size"), PublishedUtc = v.Date("date_published"),
            Channel = v.Str("version_type") switch { "beta" => ReleaseChannel.Beta, "alpha" => ReleaseChannel.Alpha, _ => ReleaseChannel.Release },
            GameVersions = v.Strings("game_versions"), Loaders = v.Strings("loaders"),
            Requires = v.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array
                ? [.. deps.EnumerateArray().Where(d => d.Str("dependency_type") == "required" && d.Str("project_id") is not null).Select(d => new ModDependency(d.Str("project_id")!, d.Str("version_id")))] : [],
        };
    }

    private Task<JsonDocument> GetAsync(string url, CancellationToken ct) => Http.JsonAsync(http, "Modrinth", () => new HttpRequestMessage(HttpMethod.Get, url), ct);
    private Task<JsonDocument> PostAsync(string url, object body, CancellationToken ct) =>
        Http.JsonAsync(http, "Modrinth", () => new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) }, ct);
}

internal static class Http
{
    private const long MaxJson = 64 * 1024 * 1024;
    private static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);

    /// <summary>The client's own time limit ends once the headers are in. This one ends a transfer that stops moving, but not one that is only slow.</summary>
    /// <returns>False when there was more than <paramref name="max"/>.</returns>
    public static async Task<bool> CopyAsync(HttpContent from, Stream to, long max, Action<byte[], int>? each, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Stall);
        await using var body = await from.ReadAsStreamAsync(limit.Token);
        var buf = new byte[81920];
        long total = 0;
        int n;
        while (true)
        {
            // A lost connection can surface as an ordinary IOException, which would read like a problem with the disk.
            try { n = await body.ReadAsync(buf, limit.Token); }
            catch (IOException e) when (e is not HttpIOException) { throw new HttpIOException(HttpRequestError.ConnectionError, e.Message, e); }
            if (n == 0) return true;
            if ((total += n) > max) return false;
            each?.Invoke(buf, n);
            await to.WriteAsync(buf.AsMemory(0, n), ct);
            limit.CancelAfter(Stall);
        }
    }

    public static async Task<JsonDocument> JsonAsync(HttpClient http, string site, Func<HttpRequestMessage> make, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var req = make();
                using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (r.StatusCode == HttpStatusCode.TooManyRequests && attempt < 2)
                {
                    var wait = r.Headers.RetryAfter?.Delta ?? (r.Headers.TryGetValues("X-Ratelimit-Reset", out var v) && int.TryParse(v.First(), out var s) ? TimeSpan.FromSeconds(s) : TimeSpan.FromSeconds(3));
                    await Task.Delay(wait > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : wait, ct);
                    continue;
                }
                if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new ModException($"{site} refused the request. {(site == "CurseForge" ? "Check the API key in Settings." : "")}".Trim());
                if (r.StatusCode == HttpStatusCode.NotFound) throw new ModException($"{site} no longer lists this item.");
                if (!r.IsSuccessStatusCode) throw new ModException($"{site} is having problems right now (error {(int)r.StatusCode}). Try again later.");
                using var ms = new MemoryStream();
                if (!await CopyAsync(r.Content, ms, MaxJson, null, ct)) throw new ModException($"{site} sent an unexpected reply.");
                ms.Position = 0;
                return await JsonDocument.ParseAsync(ms, cancellationToken: ct);
            }
            catch (Exception e) when (e is HttpRequestException or HttpIOException) { throw new ModException($"{site} could not be reached. Check your internet connection.", e); }
            catch (JsonException e) { throw new ModException($"{site} sent an unexpected reply.", e); }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new ModException($"{site} took too long to answer.", e); }
        }
    }

    /// <summary>Addresses an author typed in. Only ordinary secure web pages are offered.</summary>
    public static IReadOnlyList<ModLink> Links(params (string Name, string? Url)[] all) =>
        [.. all.Where(l => Uri.TryCreate(l.Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps).Select(l => new ModLink(l.Name, l.Url!))];

    /// <summary>The entries of a list in a reply. A reply of another shape is said to the user instead of leaving the page empty.</summary>
    public static IEnumerable<JsonElement> Items(JsonElement list, string site) =>
        list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : throw new ModException($"{site} sent an unexpected reply.");

    public static long Long(this JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? (long)v.GetDouble() : 0;
    public static DateTime? Date(this JsonElement e, string n) => DateTimeOffset.TryParse(e.Str(n), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d.UtcDateTime : null;
    public static IReadOnlyList<string> Strings(this JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];
}
