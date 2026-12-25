using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SleekHub.Core.Games;
using SleekHub.Core.Mods;

namespace SleekHub.Core.Minecraft;

public sealed record Skin(string Path, string Name, DateTime AddedUtc);

/// <summary>A folder of skin pictures. Nothing is sent anywhere and no account is touched: the user uploads a skin on Minecraft's own page.</summary>
public sealed partial class Skins(string folder)
{
    public string Folder => folder;
    public IReadOnlyList<Skin> All() => [.. SafeIo.Files(folder, "*.png").Select(f => new Skin(f, Path.GetFileNameWithoutExtension(f), File.GetCreationTimeUtc(f))).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Skins are 64 by 64 pixels, or 64 by 32 for the oldest kind. A PNG states its size in its first bytes.</summary>
    public static bool IsSkin(ReadOnlySpan<byte> png) => png.Length is > 33 and < 1 << 20 && png[..8].SequenceEqual<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
        && BinaryPrimitives.ReadInt32BigEndian(png[16..]) == 64 && BinaryPrimitives.ReadInt32BigEndian(png[20..]) is 64 or 32;

    public Skin Add(string name, byte[] png)
    {
        if (!IsSkin(png)) throw new InvalidDataException("That picture is not a Minecraft skin. Skins are PNG files of 64 by 64 pixels.");
        var f = Free(name);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(f, png);
        return new Skin(f, Path.GetFileNameWithoutExtension(f), DateTime.UtcNow);
    }
    public Skin Rename(Skin s, string name)
    {
        if (name.Trim().Equals(s.Name, StringComparison.Ordinal)) return s;
        var f = Free(name);
        File.Move(s.Path, f);
        return s with { Path = f, Name = Path.GetFileNameWithoutExtension(f) };
    }
    private string Free(string name)
    {
        var n = new string([.. name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '(' or ')').Take(60)]).Trim();
        if (n.Length == 0 || Reserved().IsMatch(n)) n = "Skin " + n;
        n = n.Trim();
        var f = Path.Combine(folder, n + ".png");
        for (var i = 2; File.Exists(f); i++) f = Path.Combine(folder, $"{n} {i}.png");
        return f;
    }
    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)$", RegexOptions.IgnoreCase)] private static partial Regex Reserved();
    [GeneratedRegex(@"^[A-Za-z0-9_]{1,16}$")] private static partial Regex Player();

    /// <summary>The skin a player wears right now, from Mojang's public addresses.</summary>
    public static async Task<(string Name, byte[] Png)> OfPlayerAsync(HttpClient http, string player, CancellationToken ct)
    {
        player = player.Trim();
        if (!Player().IsMatch(player)) throw new ModException("That is not a player name. They use letters, numbers and underscores.");
        string id, name;
        try
        {
            using var who = await Http.JsonAsync(http, "Mojang", () => new HttpRequestMessage(HttpMethod.Get, $"https://api.mojang.com/users/profiles/minecraft/{player}"), ct);
            id = who.RootElement.Str("id") ?? throw new ModException($"There is no player called {player}.");
            name = who.RootElement.Str("name") ?? player;
        }
        catch (ModException e) when (e.Message.Contains("no longer lists", StringComparison.Ordinal)) { throw new ModException($"There is no player called {player}.", e); }
        if (!id.All(char.IsAsciiHexDigit)) throw new ModException("Mojang sent an unexpected reply.");
        using var p = await Http.JsonAsync(http, "Mojang", () => new HttpRequestMessage(HttpMethod.Get, $"https://sessionserver.mojang.com/session/minecraft/profile/{id}"), ct);
        var url = TextureUrl(p.RootElement) ?? throw new ModException($"{name} uses one of the standard skins.");
        try
        {
            var png = await http.GetByteArrayAsync(url, ct);
            return IsSkin(png) ? (name, png) : throw new ModException("Mojang sent something that is not a skin.");
        }
        catch (HttpRequestException e) { throw new ModException("The skin could not be downloaded. Check your internet connection.", e); }
    }

    public static string? TextureUrl(JsonElement profile)
    {
        if (!profile.TryGetProperty("properties", out var ps) || ps.ValueKind != JsonValueKind.Array) return null;
        foreach (var x in ps.EnumerateArray())
        {
            if (x.Str("name") != "textures" || x.Str("value") is not { } v) continue;
            try
            {
                using var t = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(v)));
                if (!t.RootElement.TryGetProperty("textures", out var tx) || !tx.TryGetProperty("SKIN", out var s) || s.Str("url") is not { } u || !Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Host != "textures.minecraft.net") return null;
                return "https://textures.minecraft.net" + uri.AbsolutePath; // the reply still says http
            }
            catch (Exception e) when (e is FormatException or JsonException) { return null; }
        }
        return null;
    }
}
