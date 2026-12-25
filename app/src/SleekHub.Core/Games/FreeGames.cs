using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Games;

/// <param name="Id">Stays the same for one offer, and differs when the same game is given away again.</param>
public sealed record FreeGame(string Id, string Store, string Title, string? Picture, string Url, DateTime? StartUtc, DateTime? EndUtc, string? About)
{
    public bool Now(DateTime utc) => (StartUtc is null || StartUtc <= utc) && (EndUtc is null || EndUtc > utc);
}

/// <summary>
/// Games that can be kept for free right now, read from the shops themselves. Neither shop documents these pages for other apps, so either can
/// stop working when a shop changes; the other one still shows.
/// </summary>
public static partial class FreeGames
{
    public static async Task<(IReadOnlyList<FreeGame> Games, IReadOnlyList<string> Problems)> AllAsync(HttpClient http, string country, CancellationToken ct)
    {
        if (country.Length != 2 || !country.All(char.IsAsciiLetterUpper)) country = "US";
        async Task<(IReadOnlyList<FreeGame>, string?)> Try(string store, Func<Task<IReadOnlyList<FreeGame>>> ask)
        {
            try { return (await ask(), null); }
            catch (ModException e) { return ([], e.Message); }
            catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or RegexMatchTimeoutException) { return ([], $"{store} has changed its page, so SleekHub cannot read it at the moment."); }
        }
        var all = await Task.WhenAll(Try("Epic Games", () => EpicAsync(http, country, ct)), Try("Steam", () => SteamAsync(http, country, ct)));
        return ([.. all.SelectMany(a => a.Item1)], [.. all.Select(a => a.Item2).OfType<string>()]);
    }

    private static async Task<IReadOnlyList<FreeGame>> EpicAsync(HttpClient http, string country, CancellationToken ct)
    {
        using var d = await Http.JsonAsync(http, "Epic Games", () => new HttpRequestMessage(HttpMethod.Get, $"https://store-site-backend-static.ak.epicgames.com/freeGamesPromotions?locale=en-US&country={country}&allowCountries={country}"), ct);
        return Epic(d.RootElement);
    }

    public static IReadOnlyList<FreeGame> Epic(JsonElement root)
    {
        var list = new List<FreeGame>();
        foreach (var g in root.GetProperty("data").GetProperty("Catalog").GetProperty("searchStore").GetProperty("elements").EnumerateArray())
        {
            if (g.Str("title") is not { } title || !g.TryGetProperty("promotions", out var p) || p.ValueKind != JsonValueKind.Object) continue;
            foreach (var when in new[] { "promotionalOffers", "upcomingPromotionalOffers" })
                foreach (var o in Items(p, when).SelectMany(x => Items(x, "promotionalOffers")))
                {
                    // 0 means the price is 0% of the normal one.
                    if (!o.TryGetProperty("discountSetting", out var s) || !s.TryGetProperty("discountPercentage", out var pct) || pct.ValueKind != JsonValueKind.Number || pct.GetDouble() != 0) continue;
                    var slug = new[] { "catalogNs", "" }.SelectMany(k => k == "" ? Items(g, "offerMappings") : g.TryGetProperty(k, out var n) && n.ValueKind == JsonValueKind.Object ? Items(n, "mappings") : []).Select(m => m.Str("pageSlug")).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? g.Str("productSlug");
                    slug = slug?.Split('/')[0];
                    var url = slug is { Length: > 0 } && slug != "[]" && slug.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? "https://store.epicgames.com/p/" + slug : "https://store.epicgames.com/free-games";
                    var art = Items(g, "keyImages").ToList();
                    var pic = new[] { "OfferImageWide", "DieselStoreFrontWide", "Thumbnail", "OfferImageTall" }.Select(t => art.FirstOrDefault(i => i.Str("type") == t) is { ValueKind: JsonValueKind.Object } i ? i.Str("url") : null).FirstOrDefault(u => u?.StartsWith("https://", StringComparison.Ordinal) == true);
                    var start = o.Date("startDate");
                    list.Add(new FreeGame($"epic:{g.Str("id")}:{start:yyyyMMdd}", "Epic Games", title, pic, url, start, o.Date("endDate"), g.Str("description") is { Length: > 0 } a && a != title ? a : null));
                }
        }
        return [.. list.DistinctBy(f => f.Id)];
    }
    private static IEnumerable<JsonElement> Items(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static async Task<IReadOnlyList<FreeGame>> SteamAsync(HttpClient http, string country, CancellationToken ct)
    {
        using var d = await Http.JsonAsync(http, "Steam", () => new HttpRequestMessage(HttpMethod.Get, $"https://store.steampowered.com/search/results/?query&start=0&count=50&maxprice=free&specials=1&category1=998&infinite=1&l=english&cc={country}"), ct);
        return Steam(d.RootElement.Str("results_html") ?? throw new KeyNotFoundException());
    }

    /// <summary>Only games that normally cost something and are 100% off, so free-to-play games do not count.</summary>
    public static IReadOnlyList<FreeGame> Steam(string html)
    {
        var list = new List<FreeGame>();
        foreach (Match m in Row().Matches(html))
        {
            var row = m.Value;
            if (!row.Contains("data-discount=\"100\"", StringComparison.Ordinal) && !row.Contains(">-100%<", StringComparison.Ordinal)) continue;
            if (Name().Match(row) is not { Success: true } t || App().Match(row) is not { Success: true } id) continue;
            var pic = Picture().Match(row) is { Success: true } p ? WebUtility.HtmlDecode(p.Groups[1].Value) : null;
            list.Add(new FreeGame("steam:" + id.Groups[1].Value, "Steam", WebUtility.HtmlDecode(t.Groups[1].Value).Trim(), pic, $"https://store.steampowered.com/app/{id.Groups[1].Value}/", null, null, null));
        }
        return [.. list.DistinctBy(f => f.Id)];
    }
    [GeneratedRegex(@"<a\b[^>]*search_result_row.*?</a>", RegexOptions.Singleline, 2000)] private static partial Regex Row();
    [GeneratedRegex("""<span class="title">(.*?)</span>""", RegexOptions.Singleline, 1000)] private static partial Regex Name();
    [GeneratedRegex("""data-ds-appid="(\d+)""", RegexOptions.None, 1000)] private static partial Regex App();
    [GeneratedRegex("""<img src="(https://[^"]+)""", RegexOptions.None, 1000)] private static partial Regex Picture();

    /// <summary>What deserves a notification: offers not mentioned before, and ones about to end that were not picked up.</summary>
    public static (IReadOnlyList<FreeGame> New, IReadOnlyList<FreeGame> Ending) ToMention(IEnumerable<FreeGame> games, IReadOnlySet<string> told, IReadOnlySet<string> done, DateTime utc)
    {
        var now = games.Where(g => g.Now(utc) && !done.Contains(g.Id)).ToList();
        return ([.. now.Where(g => !told.Contains(g.Id))], [.. now.Where(g => told.Contains(g.Id) && !told.Contains(g.Id + ":end") && g.EndUtc is { } e && e - utc < TimeSpan.FromHours(24))]);
    }
}
