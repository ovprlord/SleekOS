using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Mods;
using SleekHub.Core.Text;

namespace SleekHub.Core.Games;

public sealed record GameNews(string Title, DateTime DateUtc, string Url, IReadOnlyList<DocBlock> Text, bool Update = false);

/// <summary>Patch notes and announcements by the developer, from Steam's public news service. It is asked for one game when its News tab is opened.</summary>
public static partial class SteamNews
{
    [GeneratedRegex(@"\[(img|previewyoutube|video|table)\b[^\]]*\].*?\[/\1\]", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)] private static partial Regex Media();
    [GeneratedRegex(@"\[(img|video)\b[^\]]*/?\]|\{STEAM_CLAN[A-Z_]*\}\S*", RegexOptions.IgnoreCase, 1000)] private static partial Regex LooseMedia();
    [GeneratedRegex(@"\[h[1-6]\]", RegexOptions.IgnoreCase, 1000)] private static partial Regex Head();
    [GeneratedRegex(@"\[\*\]", RegexOptions.IgnoreCase, 1000)] private static partial Regex Item();
    [GeneratedRegex(@"\[/?(h[1-6]|list|olist|p|quote|hr|expand|carousel)\b[^\]]*\]", RegexOptions.IgnoreCase, 1000)] private static partial Regex Block();
    [GeneratedRegex(@"\[/?(b|i|u|url|strike|spoiler|noparse|code|\*|c|color|dynamiclink)\b[^\]]*\]|\[/\*\]", RegexOptions.IgnoreCase, 1000)] private static partial Regex Inline();

    public static async Task<IReadOnlyList<GameNews>> LatestAsync(HttpClient http, string appId, CancellationToken ct)
    {
        if (appId.Length is 0 or > 10 || !appId.All(char.IsAsciiDigit)) return [];
        using var doc = await Http.JsonAsync(http, "Steam", () => new HttpRequestMessage(HttpMethod.Get, $"https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid={appId}&count=15&feeds=steam_community_announcements&format=json"), ct);
        return Parse(doc.RootElement);
    }

    public static IReadOnlyList<GameNews> Parse(JsonElement root)
    {
        if (!root.TryGetProperty("appnews", out var a) || !a.TryGetProperty("newsitems", out var items) || items.ValueKind != JsonValueKind.Array) return [];
        return [.. items.EnumerateArray().Where(i => i.Str("title") is { Length: > 0 }).Select(i => new GameNews(System.Net.WebUtility.HtmlDecode(i.Str("title")!), DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(i.Long("date"), 0, 4102444800)).UtcDateTime,
            Uri.TryCreate(i.Str("url"), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.ToString() : "", Text(i.Str("contents") ?? ""), IsUpdate(i)))];
    }

    [GeneratedRegex(@"\b(update[ds]?|patch(ed| notes)?|hotfix(es)?|changelog|change log|release notes|bug ?fix(es)?|v?\d+\.\d+(\.\d+)*[a-z]?)\b", RegexOptions.IgnoreCase, 500)] private static partial Regex Patch();
    /// <summary>Developers can mark a post as patch notes. Many do not, so the title counts as well.</summary>
    private static bool IsUpdate(JsonElement i)
    {
        if (i.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array && t.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "patchnotes")) return true;
        try { return Patch().IsMatch(i.Str("title") ?? ""); } catch (RegexMatchTimeoutException) { return false; }
    }

    /// <param name="Failed">Games Steam gave no answer for.</param>
    public sealed record Feed(IReadOnlyList<(string AppId, GameNews News)> Items, IReadOnlyList<string> Failed, string? Why);

    /// <summary>One list from several games, newest first. A few games at a time, and one that fails does not stop the others.</summary>
    public static async Task<Feed> FeedAsync(HttpClient http, IReadOnlyList<string> appIds, DateTime sinceUtc, IProgress<int>? done, CancellationToken ct)
    {
        const int each = 6;
        using var gate = new SemaphoreSlim(4);
        var n = 0;
        var parts = await Task.WhenAll(appIds.Distinct().Select(async id =>
        {
            await gate.WaitAsync(ct);
            try { return (id, Items: (await LatestAsync(http, id, ct)).Where(x => x.DateUtc >= sinceUtc).OrderByDescending(x => x.DateUtc).Take(each).ToList(), Why: (string?)null); }
            catch (ModException e) { return (id, Items: new List<GameNews>(), Why: e.Message); }
            finally { gate.Release(); done?.Report(Interlocked.Increment(ref n)); }
        }));
        return new([.. parts.SelectMany(p => p.Items.Select(x => (p.id, x))).OrderByDescending(x => x.x.DateUtc)], [.. parts.Where(p => p.Why is not null).Select(p => p.id)], parts.FirstOrDefault(p => p.Why is not null).Why);
    }

    public static IReadOnlyList<DocBlock> Text(string bb)
    {
        try
        {
            var s = LooseMedia().Replace(Media().Replace(bb, ""), "");
            // Steam writes a line break as a line break, unlike Markdown.
            s = Head().Replace(s, "\n\n# ");
            s = Item().Replace(s, "\n- ");
            s = Inline().Replace(Block().Replace(s, "\n\n"), "").Replace("\\[", "[");
            return RichDoc.Parse(string.Join("\n", s.Split('\n').Select(l => l.TrimStart().StartsWith('-') || l.TrimStart().StartsWith('#') ? l : l + "\n")));
        }
        catch (RegexMatchTimeoutException) { return []; }
    }
}
