using System.Globalization;
using System.Text.Json;
using SleekHub.Core.Data;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Games;

/// <param name="Final">In cents, or null when the shop names no price, as for free or unreleased games.</param>
public sealed record StorePrice(int? Final, int? Initial, int Discount, string? Text, string? OldText);
public sealed record WishGame(string AppId, string Title, string? Picture, DateTime AddedUtc, int? TargetCents, StorePrice? Price, DateTime? CheckedUtc)
{
    public string Url => $"https://store.steampowered.com/app/{AppId}/";
    public bool OnSale => Price is { Discount: > 0 };
    /// <summary>Cheap enough: under the price the user named, or on sale when they named none.</summary>
    public bool Hit => Price is { Final: { } f } && (TargetCents is { } t ? f <= t : OnSale);
}
public sealed record StoreHit(string AppId, string Title, string? Picture, StorePrice? Price);

/// <summary>Games the user wants, with Steam's current price. The two addresses are the ones Steam's own shop pages use; no account is involved.</summary>
public sealed class Wishlist(Database db)
{
    public IReadOnlyList<WishGame> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT * FROM wishlist ORDER BY title COLLATE NOCASE", null);
        using var r = cmd.ExecuteReader();
        var l = new List<WishGame>();
        int? Num(string n) { var o = r.GetOrdinal(n); return r.IsDBNull(o) ? null : (int)r.GetInt64(o); }
        while (r.Read())
            l.Add(new WishGame(r.GetString(r.GetOrdinal("app_id")), r.GetString(r.GetOrdinal("title")), r.StrOrNull("picture"), Database.Date(r.GetString(r.GetOrdinal("added_utc"))), Num("target"),
                r.StrOrNull("checked_utc") is null ? null : new StorePrice(Num("final"), Num("initial"), Num("discount") ?? 0, r.StrOrNull("price_text"), r.StrOrNull("old_text")), r.DateOrNull("checked_utc")));
        return l;
    }
    public void Add(StoreHit h)
    {
        using (var c = db.Open()) Database.Exec(c, "INSERT OR IGNORE INTO wishlist(app_id, title, picture, added_utc) VALUES($i,$t,$p,$n)", null, ("$i", h.AppId), ("$t", h.Title), ("$p", h.Picture), ("$n", Database.Iso(DateTime.UtcNow)));
        if (h.Price is { } price) SetPrice(h.AppId, price, DateTime.UtcNow);
    }
    public void Remove(string id) { using var c = db.Open(); Database.Exec(c, "DELETE FROM wishlist WHERE app_id=$i", null, ("$i", id)); }
    /// <summary>A new wish starts the reminders afresh.</summary>
    public void SetTarget(string id, int? cents) { using var c = db.Open(); Database.Exec(c, "UPDATE wishlist SET target=$t, told=NULL WHERE app_id=$i", null, ("$i", id), ("$t", cents)); }
    public void SetPrice(string id, StorePrice p, DateTime utc)
    {
        using var c = db.Open();
        Database.Exec(c, "UPDATE wishlist SET final=$f, initial=$o, discount=$d, price_text=$t, old_text=$ot, checked_utc=$n WHERE app_id=$i", null,
            ("$i", id), ("$f", p.Final), ("$o", p.Initial), ("$d", p.Discount), ("$t", p.Text), ("$ot", p.OldText), ("$n", Database.Iso(utc)));
    }

    /// <summary>Games that became cheap enough and were not mentioned at this price yet. Asking marks them as mentioned.</summary>
    public IReadOnlyList<WishGame> TakeNews()
    {
        using var c = db.Open();
        // Once a sale is over the next one is news again.
        foreach (var g in All().Where(g => g.CheckedUtc is not null && !g.Hit)) Database.Exec(c, "UPDATE wishlist SET told=NULL WHERE app_id=$i", null, ("$i", g.AppId));
        return [.. All().Where(g => g.Hit && Database.Exec(c, "UPDATE wishlist SET told=final WHERE app_id=$i AND (told IS NULL OR told > final)", null, ("$i", g.AppId)) > 0)];
    }

    public static async Task<IReadOnlyList<StoreHit>> SearchAsync(HttpClient http, string text, string country, CancellationToken ct)
    {
        using var doc = await Http.JsonAsync(http, "Steam", () => new HttpRequestMessage(HttpMethod.Get, $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(text)}&l=english&cc={Uri.EscapeDataString(country)}"), ct);
        return ParseSearch(doc.RootElement);
    }
    public static IReadOnlyList<StoreHit> ParseSearch(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return [];
        var l = new List<StoreHit>();
        foreach (var i in items.EnumerateArray())
        {
            if (i.Str("type") is { } t && t != "app") continue;
            if (!i.TryGetProperty("id", out var id) || i.Str("name") is not { Length: > 0 } name) continue;
            StorePrice? p = null;
            if (i.TryGetProperty("price", out var x) && x.ValueKind == JsonValueKind.Object)
            {
                int f = (int)x.Long("final"), o = (int)x.Long("initial");
                var cur = x.Str("currency");
                p = new StorePrice(f, o, o > f && o > 0 ? (int)Math.Round(100.0 * (o - f) / o) : 0, Money(f, cur), o > f ? Money(o, cur) : null);
            }
            l.Add(new StoreHit(id.ToString(), name, i.Str("tiny_image") is { } pic && pic.StartsWith("https://", StringComparison.Ordinal) ? pic : null, p));
        }
        return l;
    }
    private static string Money(int cents, string? currency) => (cents / 100m).ToString("0.00", CultureInfo.CurrentCulture) + (currency is null ? "" : " " + currency);

    /// <summary>Asks for all prices, a hundred games at a time. Games Steam says nothing about are left out.</summary>
    public static async Task<IReadOnlyDictionary<string, StorePrice>> PricesAsync(HttpClient http, IReadOnlyList<string> ids, string country, CancellationToken ct)
    {
        var all = new Dictionary<string, StorePrice>();
        foreach (var part in ids.Where(i => i.Length > 0 && i.All(char.IsAsciiDigit)).Chunk(100))
        {
            using var doc = await Http.JsonAsync(http, "Steam", () => new HttpRequestMessage(HttpMethod.Get, $"https://store.steampowered.com/api/appdetails?appids={string.Join(",", part)}&cc={Uri.EscapeDataString(country)}&filters=price_overview"), ct);
            foreach (var (id, p) in ParsePrices(doc.RootElement)) all[id] = p;
        }
        return all;
    }
    public static IReadOnlyDictionary<string, StorePrice> ParsePrices(JsonElement root)
    {
        var d = new Dictionary<string, StorePrice>();
        if (root.ValueKind != JsonValueKind.Object) return d;
        foreach (var g in root.EnumerateObject())
        {
            if (g.Value.ValueKind != JsonValueKind.Object || !g.Value.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True) continue;
            // A game without a price sends an empty list here instead of an object.
            if (g.Value.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("price_overview", out var p) && p.ValueKind == JsonValueKind.Object)
                d[g.Name] = new StorePrice((int)p.Long("final"), (int)p.Long("initial"), (int)p.Long("discount_percent"), p.Str("final_formatted"), p.Str("initial_formatted") is { Length: > 0 } o ? o : null);
            else d[g.Name] = new StorePrice(null, null, 0, null, null);
        }
        return d;
    }

    /// <summary>"15", "14,99" or "€14.99" as cents.</summary>
    public static int? ParseMoney(string? s)
    {
        s = new string([.. (s ?? "").Where(c => char.IsAsciiDigit(c) || c is '.' or ',')]).Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v is >= 0 and < 100000 ? (int)Math.Round(v * 100) : null;
    }
}
