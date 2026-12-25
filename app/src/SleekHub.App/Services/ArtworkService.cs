using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;

namespace SleekHub.App.Services;

/// <summary>Fills in missing covers from the stores' own servers. Can be switched off in Settings, in which case nothing is requested.</summary>
public sealed partial class ArtworkService(HttpClient http, GameStore store, SettingsStore settings, string folder, IAppLog log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private const int MaxImage = 12 * 1024 * 1024;

    /// <returns>How many covers were added.</returns>
    public async Task<int> FillMissingAsync(IReadOnlyList<Game> games, CancellationToken ct)
    {
        if (!settings.Current.DownloadArtwork) return 0;
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(folder);
            var todo = games.Where(g => !g.Hidden && g.Installed && (g.EffectiveCover is null || !File.Exists(g.EffectiveCover)) && !TriedLately(g.Id)).ToList();
            var n = 0;
            await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (g, token) =>
            {
                try
                {
                    var file = Path.Combine(folder, g.Id + ".jpg");
                    foreach (var url in await CandidatesAsync(g, token))
                        if (await SaveAsync(url, file, token)) { store.SetCover(g.Id, file); Interlocked.Increment(ref n); return; }
                    await File.WriteAllTextAsync(Marker(g.Id), "", token);
                }
                catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException or UnauthorizedAccessException || (e is OperationCanceledException && !token.IsCancellationRequested)) { log.Error($"Cover for {g.Title}", e); }
            });
            return n;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Prism instances made from a modpack, but without a picture of their own, get the pack's icon.</summary>
    public async Task<int> PackIconsAsync(IReadOnlyList<Game> games, MinecraftTargets minecraft, ModManager mods, CancellationToken ct)
    {
        if (!settings.Current.DownloadArtwork) return 0;
        var todo = games.Where(g => g is { Hidden: false, Installed: true, Platform: GamePlatform.Prism, EffectiveCover: null } && (g.IconPath is null || !File.Exists(g.IconPath)) && !TriedLately(g.Id)).ToList();
        if (todo.Count == 0) return 0;
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(folder);
            var packs = todo.Select(g => (Game: g, Pack: minecraft.FindPrism(g)?.Instance)).Where(x => x.Pack is { ModpackSource: not null, ModpackId: not null }).ToList();
            var icons = await mods.IconsAsync(packs.Select(x => (x.Pack!.ModpackSource!.Value, x.Pack.ModpackId!)), ct);
            var n = 0;
            foreach (var (g, p) in packs)
            {
                try
                {
                    var file = Path.Combine(folder, $"pack-{g.Id}.img");
                    if (icons.TryGetValue((p!.ModpackSource!.Value, p.ModpackId!), out var url) && await SaveAsync(url, file, ct)) { store.SetIcon(g.Id, file); n++; }
                    else await File.WriteAllTextAsync(Marker(g.Id), "", ct);
                }
                catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { log.Error($"Icon for {g.Title}", e); }
            }
            return n;
        }
        finally { _gate.Release(); }
    }

    private string Marker(long id) => Path.Combine(folder, id + ".none");
    private bool TriedLately(long id) => File.Exists(Marker(id)) && DateTime.UtcNow - File.GetLastWriteTimeUtc(Marker(id)) < TimeSpan.FromDays(14);

    private async Task<List<string>> CandidatesAsync(Game g, CancellationToken ct)
    {
        var urls = new List<string>();
        if (g.CoverUrl is { } u) urls.Add(u);
        if (g.Platform == GamePlatform.Gog && g.PlatformId.All(char.IsAsciiDigit) && await JsonAsync($"https://api.gog.com/v2/games/{g.PlatformId}", ct) is { } gog)
            using (gog)
                if (gog.RootElement.TryGetProperty("_links", out var l) && l.TryGetProperty("boxArtImage", out var b) && b.Str("href") is { } href) urls.Add(href);
        // Other launchers keep no cover on disk. Steam's store usually has the same game; only an exact title match is used.
        if (urls.Count == 0 && g.Platform is not (GamePlatform.Steam or GamePlatform.Prism or GamePlatform.Minecraft or GamePlatform.Roblox)
            && await JsonAsync($"https://store.steampowered.com/api/storesearch/?l=english&cc=US&term={Uri.EscapeDataString(g.DetectedTitle)}", ct) is { } s)
            using (s)
                if (s.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var i in items.EnumerateArray())
                        if (Key(i.Str("name") ?? "") == Key(g.DetectedTitle) && i.TryGetProperty("id", out var id) && id.TryGetInt64(out var app)) { urls.Add($"https://cdn.cloudflare.steamstatic.com/steam/apps/{app}/library_600x900.jpg"); break; }
        return urls;
    }

    [GeneratedRegex("[^a-z0-9]")] private static partial Regex NonWord();
    public static string Key(string title) => NonWord().Replace(title.ToLowerInvariant().Replace("™", "").Replace("®", ""), "");

    private async Task<JsonDocument?> JsonAsync(string url, CancellationToken ct)
    {
        using var r = await http.GetAsync(url, ct);
        return r.IsSuccessStatusCode ? await JsonDocument.ParseAsync(await r.Content.ReadAsStreamAsync(ct), cancellationToken: ct) : null;
    }

    /// <summary>Reads no further than <paramref name="max"/>: a site does not have to say how much it is about to send.</summary>
    private static async Task<byte[]> ReadAsync(HttpContent c, int max, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        await using var s = await c.ReadAsStreamAsync(limit.Token);
        using var ms = new MemoryStream();
        var buf = new byte[65536];
        int n;
        while (ms.Length < max && (n = await s.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, max - ms.Length)), limit.Token)) > 0) ms.Write(buf, 0, n);
        return ms.ToArray();
    }

    private async Task<bool> SaveAsync(string url, string file, CancellationToken ct)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode || r.Content.Headers.ContentLength > MaxImage || r.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.Ordinal) != true) return false;
        var b = await ReadAsync(r.Content, MaxImage + 1, ct);
        if (b.Length is < 200 or > MaxImage) return false;
        await File.WriteAllBytesAsync(file, b, ct);
        return true;
    }

    [GeneratedRegex("""<link\b[^>]*\brel\s*=\s*["']?[^"'>]*icon[^>]*>""", RegexOptions.IgnoreCase)] private static partial Regex IconLink();
    [GeneratedRegex("""\bhref\s*=\s*["']?(?<h>[^"'\s>]+)""", RegexOptions.IgnoreCase)] private static partial Regex Href();
    [GeneratedRegex("""\bsizes\s*=\s*["']?(?<s>\d+)""", RegexOptions.IgnoreCase)] private static partial Regex Sizes();

    /// <summary>Gets a pinned site's icon from the site itself, never through a third-party icon service.</summary>
    public async Task<string?> SiteIconAsync(long pinId, string site, CancellationToken ct)
    {
        if (!settings.Current.DownloadArtwork) return null;
        try
        {
            Directory.CreateDirectory(folder);
            var root = new Uri(site);
            var urls = new List<(int Size, string Url)>();
            using (var r = await http.GetAsync(root, HttpCompletionOption.ResponseHeadersRead, ct))
                if (r.IsSuccessStatusCode && r.Content.Headers.ContentLength is null or < 4 * 1024 * 1024)
                {
                    var html = System.Text.Encoding.UTF8.GetString(await ReadAsync(r.Content, 1024 * 1024, ct)); // only addresses are read from it
                    var at = r.RequestMessage?.RequestUri ?? root;
                    foreach (Match m in IconLink().Matches(html.Length > 400_000 ? html[..400_000] : html))
                        if (Href().Match(m.Value) is { Success: true } h && Uri.TryCreate(at, System.Net.WebUtility.HtmlDecode(h.Groups["h"].Value), out var abs) && !abs.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                            urls.Add((Sizes().Match(m.Value) is { Success: true } sz ? int.TryParse(sz.Groups["s"].Value, out var px) ? px : 0 : m.Value.Contains("apple", StringComparison.OrdinalIgnoreCase) ? 180 : 16, abs.ToString()));
                }
            urls.Add((0, new Uri(root, "/favicon.ico").ToString()));
            var file = Path.Combine(folder, $"pin-{pinId}.img");
            foreach (var (_, url) in urls.OrderByDescending(u => u.Size).Take(6))
                try { if (await SaveAsync(url, file, ct)) return file; } catch (HttpRequestException) { }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UriFormatException or InvalidOperationException) { log.Error("Icon for " + site, e); }
        return null;
    }

    // ---------- icons from programs ----------

    [LibraryImport("shell32.dll", EntryPoint = "SHDefExtractIconW", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHDefExtractIcon(string file, int index, uint flags, out nint large, nint small, uint size);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint h);

    public static ImageSource? ExeIcon(string file)
    {
        if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            if (Platform.ShellLink.Read(file) is not { } l) return null;
            file = l.Target;
        }
        if (SHDefExtractIcon(file, 0, 0, out var h, 0, 256) != 0 || h == 0) return null;
        try
        {
            var s = Imaging.CreateBitmapSourceFromHIcon(h, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            s.Freeze();
            return s;
        }
        finally { DestroyIcon(h); }
    }

    /// <summary>The same small picture File Explorer shows for a video.</summary>
    public static ImageSource? VideoPicture(string file, int width)
    {
        var h = Platform.Shell.Thumbnail(file, Math.Clamp(width, 96, 640));
        if (h == 0) return null;
        try
        {
            var s = Imaging.CreateBitmapSourceFromHBitmap(h, 0, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            // The shell's copy has an alpha channel that some video formats leave empty.
            var solid = new FormatConvertedBitmap(s, PixelFormats.Bgr32, null, 0);
            solid.Freeze();
            return solid;
        }
        finally { Platform.Shell.FreeThumbnail(h); }
    }
}
