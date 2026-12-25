using System.Text.Json;
using SleekHub.Core.Games;

namespace SleekHub.Core.Data;

/// <summary>A website or ordinary app kept next to the games. Websites open in the user's default browser.</summary>
public sealed record Pin(long Id, string Title, LaunchSpec Launch, string? IconPath)
{
    public bool IsWebsite => Launch.Kind == LaunchKind.Uri;
}

public sealed class PinStore(Database db)
{
    public static readonly IReadOnlyList<(string Title, string Url)> Suggestions =
    [
        ("Netflix", "https://www.netflix.com"), ("YouTube", "https://www.youtube.com"), ("Twitch", "https://www.twitch.tv"), ("Disney+", "https://www.disneyplus.com"),
        ("Prime Video", "https://www.primevideo.com"), ("Spotify", "https://open.spotify.com"), ("Discord", "https://discord.com/app"), ("Crunchyroll", "https://www.crunchyroll.com"),
    ];

    /// <summary>Accepts what people type ("netflix.com") and returns a full web address, or null when it is not one.</summary>
    public static string? NormalizeUrl(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.Length == 0 || t.Any(char.IsWhiteSpace)) return null;
        if (!t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.UserInfo.Length == 0
            && (u.Host.Contains('.') || u.Host == "localhost" || u.HostNameType == UriHostNameType.IPv6) ? u.AbsoluteUri : null;
    }

    public List<Pin> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT id, title, launch, icon_path FROM pins ORDER BY position, id", null);
        using var r = cmd.ExecuteReader();
        var l = new List<Pin>();
        while (r.Read()) l.Add(new Pin(r.GetInt64(0), r.GetString(1), JsonSerializer.Deserialize(r.GetString(2), Json.Default.LaunchSpec)!, r.StrOrNull("icon_path")));
        return l;
    }

    public Pin Add(string title, LaunchSpec launch, string? icon)
    {
        using var c = db.Open();
        var id = (long)Database.Scalar(c, "INSERT INTO pins(title, launch, icon_path, position) VALUES($t,$l,$i,(SELECT COALESCE(MAX(position),0)+1 FROM pins)) RETURNING id", null,
            ("$t", title), ("$l", JsonSerializer.Serialize(launch, Json.Default.LaunchSpec)), ("$i", icon))!;
        return new Pin(id, title, launch, icon);
    }

    public void SetIcon(long id, string path) { using var c = db.Open(); Database.Exec(c, "UPDATE pins SET icon_path=$p WHERE id=$id", null, ("$p", path), ("$id", id)); }
    public void Rename(long id, string title) { using var c = db.Open(); Database.Exec(c, "UPDATE pins SET title=$t WHERE id=$id", null, ("$t", title), ("$id", id)); }
    public void Remove(long id) { using var c = db.Open(); Database.Exec(c, "DELETE FROM pins WHERE id=$id", null, ("$id", id)); }

    public void Reorder(IReadOnlyList<long> ids)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        for (var i = 0; i < ids.Count; i++) Database.Exec(c, "UPDATE pins SET position=$p WHERE id=$id", tx, ("$p", i), ("$id", ids[i]));
        tx.Commit();
    }
}
