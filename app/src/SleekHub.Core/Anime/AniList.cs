using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Anime;

public sealed record ServiceLink(string Service, string Url);
public sealed record EpisodeLink(int Number, string? Title, string Url);

/// <summary>What AniList says about a show. Links only ever point at Crunchyroll or Netflix.</summary>
public sealed record AnimeInfo(int Id, string Title, string? Cover, string? Description, int? Episodes, int? Score, string? Status, string? Season, int? NextEpisode, DateTime? NextUtc,
    IReadOnlyList<ServiceLink> Links, IReadOnlyList<EpisodeLink> EpisodeLinks)
{
    public string? LinkOf(string service) => Links.FirstOrDefault(l => l.Service == service)?.Url;
    public string PageUrl => $"https://anilist.co/anime/{Id.ToString(CultureInfo.InvariantCulture)}";
    /// <summary>How many episodes are out, or null when AniList does not say.</summary>
    public int? Aired(DateTime nowUtc) => NextEpisode is { } n && NextUtc is { } at ? (at <= nowUtc ? n : n - 1) : Status switch { "FINISHED" => Episodes, "NOT_YET_RELEASED" => 0, _ => null };
}

/// <summary>The two services the tab opens, and the only addresses it accepts for them.</summary>
public static class Services
{
    public const string Crunchyroll = "Crunchyroll", Netflix = "Netflix", Files = "My files";
    public static readonly string[] Online = [Crunchyroll, Netflix];

    /// <summary>The service an address belongs to, or null. The address is returned with https.</summary>
    public static ServiceLink? Read(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") || u.UserInfo.Length > 0 || !u.IsDefaultPort) return null;
        bool On(string host) => u.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) || u.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase);
        var s = On("crunchyroll.com") ? Crunchyroll : On("netflix.com") ? Netflix : null;
        return s is null ? null : new ServiceLink(s, new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.AbsoluteUri);
    }
    public static string SearchUrl(string service, string title) =>
        (service == Netflix ? "https://www.netflix.com/search?q=" : "https://www.crunchyroll.com/search?q=") + Uri.EscapeDataString(title);
}

/// <summary>AniList's public API: no account and no key. It is asked about shows and is told nothing about the user.</summary>
public static partial class AniList
{
    private const string Fields = """
        id title{english romaji} episodes status season seasonYear averageScore description(asHtml:false) coverImage{large}
        nextAiringEpisode{episode airingAt} externalLinks{url} streamingEpisodes{title url}
        """;

    public static Task<IReadOnlyList<AnimeInfo>> SearchAsync(HttpClient http, string text, CancellationToken ct) =>
        AskAsync(http, "query($s:String){Page(perPage:30){media(search:$s,type:ANIME,isAdult:false,sort:SEARCH_MATCH){" + Fields + "}}}", new { s = text }, ct);

    public static Task<IReadOnlyList<AnimeInfo>> SeasonAsync(HttpClient http, DateTime now, CancellationToken ct)
    {
        var (season, year) = SeasonOf(now);
        return AskAsync(http, "query($q:MediaSeason,$y:Int){Page(perPage:50){media(season:$q,seasonYear:$y,type:ANIME,isAdult:false,sort:POPULARITY_DESC){" + Fields + "}}}", new { q = season, y = year }, ct);
    }

    /// <summary>Fresh details for followed shows, fifty at a time.</summary>
    public static async Task<IReadOnlyList<AnimeInfo>> ByIdAsync(HttpClient http, IReadOnlyList<int> ids, CancellationToken ct)
    {
        var all = new List<AnimeInfo>();
        foreach (var part in ids.Distinct().Chunk(50))
            all.AddRange(await AskAsync(http, "query($i:[Int]){Page(perPage:50){media(id_in:$i,type:ANIME,isAdult:false){" + Fields + "}}}", new { i = part }, ct));
        return all;
    }

    public static (string Season, int Year) SeasonOf(DateTime d) => (d.Month switch { <= 3 => "WINTER", <= 6 => "SPRING", <= 9 => "SUMMER", _ => "FALL" }, d.Year);
    public static string SeasonName(DateTime d) { var (s, y) = SeasonOf(d); return Season(s, y)!; }
    private static string? Season(string? s, long year) => s is null || year == 0 ? year == 0 ? null : year.ToString(CultureInfo.InvariantCulture) : $"{s[0]}{s[1..].ToLowerInvariant()} {year}";

    private static async Task<IReadOnlyList<AnimeInfo>> AskAsync(HttpClient http, string query, object variables, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { query, variables });
        using var doc = await Http.JsonAsync(http, "AniList", () =>
        {
            var r = new HttpRequestMessage(HttpMethod.Post, "https://graphql.anilist.co") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return r;
        }, ct);
        return Parse(doc.RootElement);
    }

    public static IReadOnlyList<AnimeInfo> Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("Page", out var page) || page.ValueKind != JsonValueKind.Object || !page.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array)
            throw new ModException("AniList sent an unexpected reply.");
        return [.. media.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object).Select(Show).OfType<AnimeInfo>()];
    }

    private static AnimeInfo? Show(JsonElement m)
    {
        var id = (int)m.Long("id");
        var name = Child(m, "title") is { } t ? t.Str("english") ?? t.Str("romaji") : null;
        if (id <= 0 || string.IsNullOrWhiteSpace(name)) return null;
        int? Num(string n) => m.Long(n) is > 0 and < 100000 and var v ? (int)v : null;
        var next = Child(m, "nextAiringEpisode");
        var links = Items(m, "externalLinks").Select(l => Services.Read(l.Str("url"))).OfType<ServiceLink>().DistinctBy(l => l.Service).ToList();
        var eps = new List<EpisodeLink>();
        foreach (var e in Items(m, "streamingEpisodes"))
            if (Services.Read(e.Str("url")) is { Service: Services.Crunchyroll } u && EpisodeTitle().Match(e.Str("title") ?? "") is { Success: true } x && int.TryParse(x.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                eps.Add(new EpisodeLink(n, x.Groups[2].Value.Trim() is { Length: > 0 } s ? s : null, u.Url));
        // Two episodes under one number means the numbers cannot be trusted for either.
        eps = [.. eps.GroupBy(e => e.Number).Where(g => g.Count() == 1).Select(g => g.First()).OrderBy(e => e.Number)];
        var pic = Child(m, "coverImage")?.Str("large");
        return new AnimeInfo(id, name.Trim(), pic is not null && pic.StartsWith("https://", StringComparison.Ordinal) ? pic : null, Plain(m.Str("description")), Num("episodes"), Num("averageScore"), m.Str("status"),
            Season(m.Str("season"), m.Long("seasonYear")), next is { } a && a.Long("episode") > 0 ? (int)a.Long("episode") : null,
            next is { } b && b.Long("airingAt") is > 0 and < 32503680000 and var at ? DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime : null, links, eps);
    }
    private static JsonElement? Child(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
    private static IEnumerable<JsonElement> Items(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];

    /// <summary>Descriptions carry a few HTML tags. They are shown as plain text.</summary>
    public static string? Plain(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = WebUtility.HtmlDecode(Tag().Replace(Break().Replace(s.Replace("\r", "").Replace('\n', ' '), "\n"), ""));
        s = Gaps().Replace(string.Join('\n', s.Split('\n').Select(l => l.Trim())), "\n\n").Trim();
        return s.Length == 0 ? null : s;
    }
    [GeneratedRegex(@"^\s*Episode\s+(\d{1,4})\s*(?:$|[-–:]\s*(.*)$)", RegexOptions.IgnoreCase)] private static partial Regex EpisodeTitle();
    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)] private static partial Regex Break();
    [GeneratedRegex(@"</?[a-zA-Z][^<>]*>")] private static partial Regex Tag();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Gaps();
}
