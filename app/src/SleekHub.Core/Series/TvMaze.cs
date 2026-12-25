using System.Globalization;
using System.Text.Json;
using SleekHub.Core.Anime;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Series;

/// <param name="AtUtc">When it is first shown, or null when TVmaze has no date.</param>
public sealed record SeriesEpisode(int Season, int Number, string? Name, DateTime? AtUtc)
{
    public string Code => $"S{Season} E{Number}";
    public string Spoken => $"season {Season}, episode {Number}";
}

/// <summary>What TVmaze says about a show.</summary>
/// <param name="FirstOn">Where it was first shown. That says nothing about who has it in the user's country today.</param>
/// <param name="Full">False for a search result, which comes without episodes.</param>
public sealed record SeriesInfo(int Id, string Title, string? Cover, string? Description, double? Score, string? Status, string? Genres, int? Year, string? FirstOn, string? OfficialSite,
    IReadOnlyList<SeriesEpisode> Episodes, bool Full)
{
    public string PageUrl => $"https://www.tvmaze.com/shows/{Id.ToString(CultureInfo.InvariantCulture)}";
    public bool Ended => Status == "Ended";
}

public enum Landing { Show, Search, Home }

/// <summary>The services the page opens, and the only addresses it accepts for each.</summary>
public static class Streaming
{
    /// <param name="Search">Only where the address for a search is known for certain.</param>
    private sealed record Site(string Name, string[] Hosts, string Home, string? Search, string[] Called);
    private static readonly Site[] All =
    [
        new("Netflix", ["netflix.com"], "https://www.netflix.com/", "https://www.netflix.com/search?q=", ["Netflix"]),
        new("Disney+", ["disneyplus.com"], "https://www.disneyplus.com/", null, ["Disney+"]),
        new("Prime Video", ["primevideo.com"], "https://www.primevideo.com/", "https://www.primevideo.com/search/?phrase=", ["Prime Video", "Amazon Prime Video"]),
        new("Crunchyroll", ["crunchyroll.com"], "https://www.crunchyroll.com/", "https://www.crunchyroll.com/search?q=", ["Crunchyroll"]),
        new("HBO Max", ["hbomax.com", "max.com"], "https://www.hbomax.com/", null, ["HBO Max", "Max"]),
        new("Apple TV", ["tv.apple.com"], "https://tv.apple.com/", "https://tv.apple.com/search?term=", ["Apple TV", "Apple TV+"]),
        new("Hulu", ["hulu.com"], "https://www.hulu.com/", null, ["Hulu"]),
        new("YouTube", ["youtube.com", "youtu.be"], "https://www.youtube.com/", "https://www.youtube.com/results?search_query=", ["YouTube", "YouTube Premium"]),
    ];
    private static readonly string[] Amazon = ["amazon.com", "amazon.co.uk", "amazon.de", "amazon.co.jp"];
    public static IReadOnlyList<string> Names { get; } = [.. All.Select(s => s.Name)];

    /// <summary>The service an address belongs to, or null. The address is returned with https.</summary>
    public static ServiceLink? Read(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") || u.UserInfo.Length > 0 || !u.IsDefaultPort) return null;
        bool On(string host) => u.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) || u.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase);
        // In some countries Prime Video is a part of the shop. Only that part counts.
        var name = All.FirstOrDefault(s => s.Hosts.Any(On))?.Name ?? (Amazon.Any(On) && u.AbsolutePath.StartsWith("/gp/video/", StringComparison.OrdinalIgnoreCase) ? "Prime Video" : null);
        return name is null ? null : new ServiceLink(name, new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.AbsoluteUri);
    }
    /// <summary>The service TVmaze means by the name of a channel, or null when it is none of these.</summary>
    public static string? Of(string? channel) => All.FirstOrDefault(s => s.Called.Contains(channel, StringComparer.OrdinalIgnoreCase))?.Name;

    public static (string Url, Landing On) Find(string service, string title)
    {
        var s = All.FirstOrDefault(x => x.Name == service) ?? throw new ArgumentException($"Unknown service {service}");
        return s.Search is { } q ? (q + Uri.EscapeDataString(title), Landing.Search) : (s.Home, Landing.Home);
    }
}

/// <summary>TVmaze's public API: no account and no key. Its data is free to use under CC BY-SA, which the page names.</summary>
public static class TvMaze
{
    /// <summary>TVmaze allows about twenty calls in ten seconds. This stays under it, also when several pages ask at once.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(600);
    private static readonly SemaphoreSlim Turn = new(1, 1);
    private static DateTime _last;

    private static async Task<JsonDocument> AskAsync(HttpClient http, string path, CancellationToken ct)
    {
        await Turn.WaitAsync(ct);
        try
        {
            if (_last + Gap - DateTime.UtcNow is { Ticks: > 0 } wait) await Task.Delay(wait < Gap ? wait : Gap, ct);
            _last = DateTime.UtcNow;
            return await Http.JsonAsync(http, "TVmaze", () => new HttpRequestMessage(HttpMethod.Get, "https://api.tvmaze.com" + path), ct);
        }
        finally { Turn.Release(); }
    }

    public static async Task<IReadOnlyList<SeriesInfo>> SearchAsync(HttpClient http, string text, CancellationToken ct)
    {
        using var doc = await AskAsync(http, "/search/shows?q=" + Uri.EscapeDataString(text), ct);
        return ParseSearch(doc.RootElement);
    }
    public static async Task<SeriesInfo> ByIdAsync(HttpClient http, int id, CancellationToken ct)
    {
        using var doc = await AskAsync(http, $"/shows/{id.ToString(CultureInfo.InvariantCulture)}?embed=episodes", ct);
        return ParseShow(doc.RootElement) ?? throw new ModException("TVmaze sent an unexpected reply.");
    }

    public static IReadOnlyList<SeriesInfo> ParseSearch(JsonElement root) => root.ValueKind != JsonValueKind.Array ? throw new ModException("TVmaze sent an unexpected reply.")
        : [.. root.EnumerateArray().Select(x => Child(x, "show") is { } s ? ParseShow(s) : null).OfType<SeriesInfo>()];

    public static SeriesInfo? ParseShow(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object || m.Long("id") is not (> 0 and <= int.MaxValue) || m.Str("name") is not { } name || string.IsNullOrWhiteSpace(name)) return null;
        var list = Child(m, "_embedded") is { } e && e.TryGetProperty("episodes", out var a) && a.ValueKind == JsonValueKind.Array ? a : (JsonElement?)null;
        var eps = list is { } l ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(Episode).OfType<SeriesEpisode>().DistinctBy(x => (x.Season, x.Number)).OrderBy(x => x.Season).ThenBy(x => x.Number).ToList() : [];
        double? score = Child(m, "rating") is { } r && r.TryGetProperty("average", out var v) && v.ValueKind == JsonValueKind.Number && v.GetDouble() is > 0 and <= 10 and var d ? d : null;
        var pic = Child(m, "image")?.Str("medium");
        if (pic?.StartsWith("http://", StringComparison.Ordinal) == true) pic = "https://" + pic[7..];
        return new((int)m.Long("id"), name.Trim(), pic?.StartsWith("https://", StringComparison.Ordinal) == true ? pic : null, AniList.Plain(m.Str("summary")?.Replace("</p>", "<br><br>", StringComparison.OrdinalIgnoreCase)), score, m.Str("status"),
            string.Join(", ", m.Strings("genres").Take(3)) is { Length: > 0 } g ? g : null, m.Str("premiered") is { Length: >= 4 } p && int.TryParse(p.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null,
            Child(m, "webChannel")?.Str("name") ?? Child(m, "network")?.Str("name"), m.Str("officialSite"), eps, list is not null);
    }
    private static SeriesEpisode? Episode(JsonElement e)
    {
        // Specials come without a number and stand outside the order.
        if (e.Long("season") is not (> 0 and < 100000 and var s) || e.Long("number") is not (> 0 and < 100000 and var n)) return null;
        var at = e.Date("airstamp") ?? (DateTime.TryParseExact(e.Str("airdate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null);
        return new((int)s, (int)n, e.Str("name") is { } t && !string.IsNullOrWhiteSpace(t) ? t.Trim() : null, at);
    }
    private static JsonElement? Child(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
}
