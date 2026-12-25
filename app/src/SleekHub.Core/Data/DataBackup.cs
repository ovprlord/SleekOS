using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace SleekHub.Core.Data;

/// <summary>
/// One file with everything the user made: library, playtime, lists, limits, crosshairs, pins, mod sets and settings. What describes this PC stays out,
/// such as the history of changes to Windows and what is installed, and so does the CurseForge key.
/// </summary>
public sealed class DataBackup(Database db)
{
    private static readonly string[] Tables = ["games", "sessions", "game_categories", "profiles", "pins", "mod_sets", "game_saves", "play_limits", "pictures_liked",
        "wishlist", "game_status", "crosshairs", "anime", "anime_spots", "series"]; // parents before children
    /// <summary>Describes this one PC, so it is neither written to the file nor replaced by one.</summary>
    private static readonly string[] OfThisPc = ["changes", "measurements", "pc_state", "pc_log", "drive_log"];
    /// <summary>Every table must be in one of the two lists; a test holds new ones to it.</summary>
    public static IEnumerable<string> Known => [.. Tables, .. OfThisPc, "settings"];
    private static readonly string[] StaysHere = [nameof(AppSettings.CurseForgeKeyProtected), nameof(AppSettings.PowerSchemeToRestore)];

    public void Save(string file)
    {
        var tmp = file + ".part";
        File.Delete(tmp);
        try
        {
            using (var c = db.Open()) Database.Exec(c, "VACUUM INTO $f", null, ("$f", tmp));
            using (var c = OpenPlain(tmp))
            {
                foreach (var t in OfThisPc) Database.Exec(c, $"DELETE FROM {t}");
                if (Database.Scalar(c, "SELECT value FROM settings WHERE key='app'") is string s) Database.Exec(c, "UPDATE settings SET value=$v WHERE key='app'", null, ("$v", Merge(s, null)));
                Database.Exec(c, "VACUUM;"); // so what was removed is not left behind in unused pages
            }
            File.Move(tmp, file, true);
        }
        finally { File.Delete(tmp); }
    }

    public sealed record Contents(int Games, int Sessions, int Pins);

    /// <summary>Works on a copy, so the backup file itself is never changed.</summary>
    /// <exception cref="InvalidDataException">Not a SleekHub backup, damaged, or from a newer version.</exception>
    public static Contents Check(string file) => WithCopy(file, copy =>
    {
        using var c = OpenPlain(copy);
        int N(string t) => Convert.ToInt32(Database.Scalar(c, $"SELECT COUNT(*) FROM {t}"));
        return new Contents(N("games"), N("sessions"), N("pins"));
    });

    /// <summary>All or nothing: either everything is replaced or nothing is.</summary>
    public void Restore(string file) => WithCopy(file, copy =>
    {
        using var c = db.Open();
        Database.Exec(c, "ATTACH DATABASE $f AS b", null, ("$f", copy));
        try
        {
            using var tx = c.BeginTransaction();
            foreach (var t in Tables.Reverse()) Database.Exec(c, $"DELETE FROM main.{t}", tx);
            foreach (var t in Tables) Database.Exec(c, $"INSERT INTO main.{t} SELECT * FROM b.{t}", tx);
            var mine = Database.Scalar(c, "SELECT value FROM main.settings WHERE key='app'", tx) as string;
            if (Database.Scalar(c, "SELECT value FROM b.settings WHERE key='app'", tx) is string theirs)
                Database.Exec(c, "INSERT OR REPLACE INTO main.settings(key, value) VALUES('app', $v)", tx, ("$v", Merge(theirs, mine)));
            tx.Commit();
        }
        finally { Database.Exec(c, "DETACH DATABASE b"); }
        return 0;
    });

    /// <summary>The first settings, with what belongs to this PC taken from the second or left out.</summary>
    private static string Merge(string settings, string? here)
    {
        try
        {
            if (JsonNode.Parse(settings) is not JsonObject o) return "{}";
            var h = here is null ? null : JsonNode.Parse(here) as JsonObject;
            foreach (var k in StaysHere) { o.Remove(k); if (h?[k] is { } v) o[k] = v.DeepClone(); }
            return o.ToJsonString();
        }
        catch (JsonException) { return here ?? "{}"; }
    }

    private static T WithCopy<T>(string file, Func<string, T> use)
    {
        var copy = Path.Combine(Path.GetTempPath(), $"sleekhub-restore-{Guid.NewGuid():N}.db");
        try
        {
            using (var head = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Span<byte> b = stackalloc byte[16];
                if (head.ReadAtLeast(b, 16, false) < 16 || !b.StartsWith("SQLite format 3"u8)) throw new InvalidDataException("This is not a SleekHub backup.");
            }
            File.Copy(file, copy);
            using (var c = OpenPlain(copy))
            {
                if (Database.Scalar(c, "PRAGMA integrity_check") as string != "ok") throw new InvalidDataException("This backup is damaged.");
                if (Convert.ToInt32(Database.Scalar(c, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('games','sessions','pins','settings')")) != 4) throw new InvalidDataException("This is not a SleekHub backup.");
                // Only tables and their indexes are expected. Anything else could run on its own.
                if (Convert.ToInt32(Database.Scalar(c, "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('trigger','view')")) != 0) throw new InvalidDataException("This backup holds things SleekHub never writes, so it was not used.");
            }
            _ = new Database(copy); // brings a backup from an older version up to date, refuses a newer one
            SqliteConnection.ClearAllPools();
            return use(copy);
        }
        catch (SqliteException e) { throw new InvalidDataException("This backup could not be read. " + e.Message, e); }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var x in new[] { copy, copy + "-wal", copy + "-shm" }) try { File.Delete(x); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
        }
    }

    private static SqliteConnection OpenPlain(string file)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        c.Open();
        return c;
    }
}
