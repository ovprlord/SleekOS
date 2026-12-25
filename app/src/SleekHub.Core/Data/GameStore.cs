using System.Text.Json;
using Microsoft.Data.Sqlite;
using SleekHub.Core.Games;

namespace SleekHub.Core.Data;

public sealed record MergeResult(int Added, int Updated, int Uninstalled);

public sealed partial class GameStore(Database db)
{
    public List<Game> All()
    {
        using var c = db.Open();
        var byId = new Dictionary<long, Game>();
        using (var cmd = Database.Cmd(c,
            """
            SELECT g.*, s.total, s.last FROM games g
            LEFT JOIN (SELECT game_id, SUM(seconds) total, MAX(start_utc) last FROM sessions GROUP BY game_id) s ON s.game_id = g.id
            """, null))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) { var g = Map(r); byId[g.Id] = g; }
        using (var cmd = Database.Cmd(c, "SELECT game_id, name FROM game_categories ORDER BY name", null))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) byId.GetValueOrDefault(r.GetInt64(0))?.Categories.Add(r.GetString(1));
        return [.. byId.Values];
    }

    private static Game Map(SqliteDataReader r)
    {
        int O(string n) => r.GetOrdinal(n);
        return new Game
        {
            Id = r.GetInt64(O("id")),
            Platform = Enum.TryParse<GamePlatform>(r.GetString(O("platform")), out var p) ? p : GamePlatform.Other,
            PlatformId = r.GetString(O("platform_id")),
            DetectedTitle = r.GetString(O("title")),
            CustomTitle = r.StrOrNull("custom_title"),
            Launch = JsonSerializer.Deserialize(r.GetString(O("launch")), Json.Default.LaunchSpec)!,
            InstallDir = r.StrOrNull("install_dir"),
            ExePath = r.StrOrNull("exe_path"),
            CoverPath = r.StrOrNull("cover_path"),
            CustomCoverPath = r.StrOrNull("custom_cover"),
            CoverUrl = r.StrOrNull("cover_url"),
            IconPath = r.StrOrNull("icon_path"),
            Subtitle = r.StrOrNull("subtitle"),
            Group = r.StrOrNull("grp"),
            Notes = r.StrOrNull("notes"),
            SizeBytes = r.IsDBNull(O("size_bytes")) ? null : r.GetInt64(O("size_bytes")),
            Favorite = r.Bool("favorite"),
            Hidden = r.Bool("hidden"),
            Installed = r.Bool("installed"),
            AddedUtc = Database.Date(r.GetString(O("added_utc"))),
            LauncherLastPlayedUtc = r.DateOrNull("launcher_last_played"),
            LauncherPlaytime = r.IsDBNull(O("launcher_minutes")) ? null : TimeSpan.FromMinutes(r.GetDouble(O("launcher_minutes"))),
            TrackedPlaytime = r.IsDBNull(O("total")) ? TimeSpan.Zero : TimeSpan.FromSeconds(r.GetDouble(O("total"))),
            TrackedLastPlayedUtc = r.DateOrNull("last"),
        };
    }

    /// <summary>
    /// Folds one platform's scan into the library. Everything the user set (title, cover, favourite, hidden, notes, categories) is preserved.
    /// Games the launcher stopped reporting are marked uninstalled, never deleted, so their playtime survives a reinstall.
    /// </summary>
    /// <param name="complete">False when part of the scan failed; missing games are then left as they are.</param>
    public MergeResult Merge(GamePlatform platform, IReadOnlyList<DetectedGame> found, bool complete = true)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var now = Database.Iso(DateTime.UtcNow);
        int added = 0, updated = 0;
        var seen = new HashSet<string>();
        foreach (var g in found)
        {
            if (g.Platform != platform) throw new ArgumentException("Scan result contains another platform's game.");
            if (!seen.Add(g.PlatformId)) continue;
            (string, object?)[] args =
            [
                ("$p", platform.ToString()), ("$pid", g.PlatformId), ("$t", g.Title), ("$l", JsonSerializer.Serialize(g.Launch, Json.Default.LaunchSpec)), ("$dir", g.InstallDir),
                ("$exe", g.ExePath), ("$cov", g.CoverPath), ("$url", g.CoverUrl), ("$icon", g.IconPath), ("$sub", g.Subtitle), ("$grp", g.Group),
                ("$size", g.SizeBytes), ("$last", Database.Iso(g.LastPlayedUtc)), ("$min", g.LauncherPlaytime?.TotalMinutes), ("$now", now),
            ];
            // A cover fetched earlier stays in place when the launcher itself has none on disk.
            var n = Database.Exec(c,
                """
                UPDATE games SET title=$t, launch=$l, install_dir=$dir, exe_path=$exe, cover_path=COALESCE($cov, cover_path), cover_url=COALESCE($url, cover_url),
                  icon_path=COALESCE($icon, icon_path), subtitle=$sub, grp=$grp, size_bytes=$size, installed=1,
                  launcher_last_played=COALESCE($last, launcher_last_played), launcher_minutes=COALESCE($min, launcher_minutes)
                WHERE platform=$p AND platform_id=$pid
                """, tx, args);
            if (n > 0) { updated++; continue; }
            Database.Exec(c,
                """
                INSERT INTO games(platform, platform_id, title, launch, install_dir, exe_path, cover_path, cover_url, icon_path, subtitle, grp, size_bytes, added_utc, launcher_last_played, launcher_minutes)
                VALUES($p,$pid,$t,$l,$dir,$exe,$cov,$url,$icon,$sub,$grp,$size,$now,$last,$min)
                """, tx, args);
            added++;
        }
        var gone = new List<string>();
        if (complete)
        using (var cmd = Database.Cmd(c, "SELECT platform_id FROM games WHERE platform=$p AND installed=1", tx, ("$p", platform.ToString())))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) if (!seen.Contains(r.GetString(0))) gone.Add(r.GetString(0));
        foreach (var id in gone) Database.Exec(c, "UPDATE games SET installed=0 WHERE platform=$p AND platform_id=$id", tx, ("$p", platform.ToString()), ("$id", id));
        tx.Commit();
        return new MergeResult(added, updated, gone.Count);
    }

    public long AddManual(string title, LaunchSpec launch, string? cover, IEnumerable<string> categories)
    {
        using var c = db.Open();
        var id = (long)Database.Scalar(c,
            """
            INSERT INTO games(platform, platform_id, title, launch, install_dir, exe_path, icon_path, custom_cover, added_utc)
            VALUES('Manual', $pid, $t, $l, $dir, $exe, $exe, $cov, $now) RETURNING id
            """, null, ("$pid", Guid.NewGuid().ToString("N")), ("$t", title), ("$l", JsonSerializer.Serialize(launch, Json.Default.LaunchSpec)),
            ("$dir", launch.Kind == LaunchKind.Executable ? launch.WorkingDirectory ?? Path.GetDirectoryName(launch.Target) : null),
            ("$exe", launch.Kind == LaunchKind.Executable ? launch.Target : null), ("$cov", cover), ("$now", Database.Iso(DateTime.UtcNow)))!;
        SetCategories(id, categories);
        return id;
    }

    /// <summary>Saves the user-editable fields. Launch details are only written for games the user added by hand.</summary>
    public void SaveEdits(Game g)
    {
        using var c = db.Open();
        Database.Exec(c, "UPDATE games SET custom_title=$ct, custom_cover=$cc, notes=$n, favorite=$f WHERE id=$id", null,
            ("$ct", string.IsNullOrWhiteSpace(g.CustomTitle) ? null : g.CustomTitle!.Trim()), ("$cc", g.CustomCoverPath), ("$n", g.Notes), ("$f", g.Favorite ? 1 : 0), ("$id", g.Id));
        if (g.Platform == GamePlatform.Manual)
            Database.Exec(c, "UPDATE games SET title=$t, launch=$l, exe_path=$e, icon_path=$e, install_dir=$d WHERE id=$id", null,
                ("$t", g.DetectedTitle), ("$l", JsonSerializer.Serialize(g.Launch, Json.Default.LaunchSpec)), ("$e", g.ExePath), ("$d", g.InstallDir), ("$id", g.Id));
        SetCategories(g.Id, g.Categories);
    }

    /// <summary>Copies of chosen covers, by the name SleekHub gives them, that no game uses any more.</summary>
    public IReadOnlyList<string> UnusedCovers(string folder)
    {
        var used = All().Select(g => g.CustomCoverPath).OfType<string>().Select(p => Path.GetFileName(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. SafeIo.Files(folder).Where(f => OwnCover().IsMatch(Path.GetFileName(f)) && !used.Contains(Path.GetFileName(f)))];
    }
    [System.Text.RegularExpressions.GeneratedRegex(@"^custom-[0-9a-f]{32}\.\w+$")] private static partial System.Text.RegularExpressions.Regex OwnCover();

    public void SetCover(long id, string path) => Run("UPDATE games SET cover_path=$v WHERE id=$id", id, path);
    public void SetIcon(long id, string path) => Run("UPDATE games SET icon_path=$v WHERE id=$id", id, path);
    public void SetFavorite(long id, bool on) => Run("UPDATE games SET favorite=$v WHERE id=$id", id, on ? 1 : 0);

    /// <summary>Takes a game out of SleekHub. Never touches the game's files.</summary>
    public void Remove(Game g)
    {
        if (g.Platform == GamePlatform.Manual) Run("DELETE FROM games WHERE id=$id AND $v=1", g.Id, 1);
        else Run("UPDATE games SET hidden=$v WHERE id=$id", g.Id, 1);
    }

    public int RestoreHidden()
    {
        using var c = db.Open();
        return Database.Exec(c, "UPDATE games SET hidden=0 WHERE hidden=1");
    }

    private void Run(string sql, long id, object v)
    {
        using var c = db.Open();
        Database.Exec(c, sql, null, ("$id", id), ("$v", v));
    }

    private void SetCategories(long id, IEnumerable<string> names)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, "DELETE FROM game_categories WHERE game_id=$id", tx, ("$id", id));
        foreach (var n in names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            Database.Exec(c, "INSERT INTO game_categories(game_id, name) VALUES($id,$n)", tx, ("$id", id), ("$n", n));
        tx.Commit();
    }

    /// <summary>Starts a session row that is extended as the game runs, so a crash or power cut loses at most a few seconds.</summary>
    public long BeginSession(long gameId, DateTime startUtc)
    {
        using var c = db.Open();
        return (long)Database.Scalar(c, "INSERT INTO sessions(game_id, start_utc, seconds) VALUES($g,$s,0) RETURNING id", null, ("$g", gameId), ("$s", Database.Iso(startUtc)))!;
    }

    public void UpdateSession(long sessionId, TimeSpan length) => Run("UPDATE sessions SET seconds=$v WHERE id=$id", sessionId, length.TotalSeconds);

    /// <summary>Sessions that ended after the given moment.</summary>
    public List<PlaySession> SessionsSince(DateTime utc)
    {
        using var c = db.Open();
        // Two days of slack covers a session that began before the range and ran into it.
        using var cmd = Database.Cmd(c, "SELECT game_id, start_utc, seconds FROM sessions WHERE start_utc >= $s ORDER BY start_utc", null, ("$s", Database.Iso(utc.AddDays(-2))));
        using var r = cmd.ExecuteReader();
        var l = new List<PlaySession>();
        while (r.Read()) if (new PlaySession(r.GetInt64(0), Database.Date(r.GetString(1)), TimeSpan.FromSeconds(r.GetDouble(2))) is var s && s.StartUtc + s.Length > utc) l.Add(s);
        return l;
    }

    public GameProfile Profile(long gameId)
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT * FROM profiles WHERE game_id=$id", null, ("$id", gameId));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new GameProfile { GameId = gameId };
        return new GameProfile
        {
            GameId = gameId, PowerScheme = Guid.TryParse(r.StrOrNull("power_scheme"), out var g) ? g : null,
            MinimizeOnLaunch = r.Bool("minimize"), CheckBackgroundApps = r.Bool("check_background"),
        };
    }

    public HashSet<long> GamesWithProfiles()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT game_id FROM profiles", null);
        using var r = cmd.ExecuteReader();
        var s = new HashSet<long>();
        while (r.Read()) s.Add(r.GetInt64(0));
        return s;
    }

    public void SaveProfile(GameProfile p)
    {
        using var c = db.Open();
        if (p.IsDefault) { Database.Exec(c, "DELETE FROM profiles WHERE game_id=$id", null, ("$id", p.GameId)); return; }
        Database.Exec(c, "INSERT OR REPLACE INTO profiles(game_id, power_scheme, overlay, minimize, check_background) VALUES($id,$p,0,$m,$b)", null,
            ("$id", p.GameId), ("$p", p.PowerScheme?.ToString()), ("$m", p.MinimizeOnLaunch ? 1 : 0), ("$b", p.CheckBackgroundApps ? 1 : 0));
    }
}
