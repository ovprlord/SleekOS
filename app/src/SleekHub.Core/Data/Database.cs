using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SleekHub.Core.Data;

/// <summary>Owns the SQLite file. Connections are pooled by the provider, so each call opens its own and stays thread-safe.</summary>
public sealed class Database
{
    private readonly string _cs;
    public string FilePath { get; }

    public Database(string file)
    {
        FilePath = file;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        _cs = new SqliteConnectionStringBuilder { DataSource = file, ForeignKeys = true, DefaultTimeout = 5 }.ToString();
        using var c = Open();
        Exec(c, "PRAGMA journal_mode=WAL;");
        Migrate(c);
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE games(
          id INTEGER PRIMARY KEY, platform TEXT NOT NULL, platform_id TEXT NOT NULL, title TEXT NOT NULL, custom_title TEXT,
          launch TEXT NOT NULL, install_dir TEXT, exe_path TEXT, cover_path TEXT, custom_cover TEXT, cover_url TEXT, icon_path TEXT,
          subtitle TEXT, grp TEXT, notes TEXT, size_bytes INTEGER, favorite INTEGER NOT NULL DEFAULT 0, hidden INTEGER NOT NULL DEFAULT 0,
          installed INTEGER NOT NULL DEFAULT 1, added_utc TEXT NOT NULL, launcher_last_played TEXT, launcher_minutes REAL,
          UNIQUE(platform, platform_id));
        CREATE TABLE sessions(
          id INTEGER PRIMARY KEY, game_id INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE, start_utc TEXT NOT NULL, seconds REAL NOT NULL);
        CREATE INDEX ix_sessions_game ON sessions(game_id);
        CREATE TABLE game_categories(
          game_id INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE, name TEXT NOT NULL COLLATE NOCASE, PRIMARY KEY(game_id, name));
        CREATE TABLE profiles(
          game_id INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE, power_scheme TEXT, overlay INTEGER NOT NULL,
          minimize INTEGER NOT NULL, check_background INTEGER NOT NULL);
        CREATE TABLE pins(
          id INTEGER PRIMARY KEY, title TEXT NOT NULL, launch TEXT NOT NULL, icon_path TEXT, position INTEGER NOT NULL);
        CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE changes(
          id INTEGER PRIMARY KEY, created_utc TEXT NOT NULL, title TEXT NOT NULL, description TEXT NOT NULL, category TEXT NOT NULL,
          risk TEXT NOT NULL, status TEXT NOT NULL, op TEXT, before_state TEXT, error TEXT, note TEXT, updated_utc TEXT NOT NULL);
        """,
        """
        CREATE TABLE mod_sets(id INTEGER PRIMARY KEY, game_dir TEXT NOT NULL, name TEXT NOT NULL COLLATE NOCASE, mods TEXT NOT NULL, UNIQUE(game_dir, name));
        -- The overlay is gone; a profile that did nothing else is an ordinary default again.
        DELETE FROM profiles WHERE power_scheme IS NULL AND minimize=1 AND check_background=0;
        UPDATE profiles SET overlay=0;
        """,
        "CREATE TABLE game_saves(game_id INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE, folder TEXT NOT NULL, auto INTEGER NOT NULL);",
        """
        CREATE TABLE wishlist(app_id TEXT PRIMARY KEY, title TEXT NOT NULL, picture TEXT, added_utc TEXT NOT NULL, target INTEGER, final INTEGER, initial INTEGER, discount INTEGER,
          price_text TEXT, old_text TEXT, checked_utc TEXT, told INTEGER);
        CREATE TABLE game_status(game_id INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE, status TEXT NOT NULL, since_utc TEXT NOT NULL);
        CREATE TABLE measurements(id INTEGER PRIMARY KEY, at_utc TEXT NOT NULL, note TEXT NOT NULL, memory REAL NOT NULL, cpu REAL NOT NULL, processes INTEGER NOT NULL, startup INTEGER NOT NULL, free INTEGER NOT NULL);
        """,
        """
        CREATE TABLE crosshairs(id INTEGER PRIMARY KEY, name TEXT NOT NULL, code TEXT NOT NULL, added_utc TEXT NOT NULL);
        CREATE TABLE anime(id INTEGER PRIMARY KEY, info TEXT NOT NULL, state TEXT NOT NULL, service TEXT, link TEXT, folder TEXT, watched INTEGER NOT NULL DEFAULT 0,
          added_utc TEXT NOT NULL, touched_utc TEXT NOT NULL, checked_utc TEXT, told INTEGER);
        CREATE TABLE anime_spots(path TEXT PRIMARY KEY, seconds REAL NOT NULL, length REAL NOT NULL, at_utc TEXT NOT NULL);
        """,
        """
        CREATE TABLE play_limits(game_id INTEGER PRIMARY KEY, minutes INTEGER NOT NULL, told_week TEXT);
        CREATE TABLE pictures_liked(path TEXT PRIMARY KEY, at_utc TEXT NOT NULL);
        CREATE TABLE pc_state(kind TEXT NOT NULL, key TEXT NOT NULL, name TEXT NOT NULL, value TEXT, PRIMARY KEY(kind, key));
        CREATE TABLE pc_log(id INTEGER PRIMARY KEY, at_utc TEXT NOT NULL, kind TEXT NOT NULL, key TEXT NOT NULL, name TEXT NOT NULL, old TEXT, new TEXT);
        """,
        """
        CREATE TABLE series(id INTEGER PRIMARY KEY, info TEXT NOT NULL, state TEXT NOT NULL, service TEXT, link TEXT, season INTEGER NOT NULL DEFAULT 1, watched INTEGER NOT NULL DEFAULT 0,
          added_utc TEXT NOT NULL, touched_utc TEXT NOT NULL, checked_utc TEXT, told TEXT);
        CREATE TABLE drive_log(day TEXT NOT NULL, root TEXT NOT NULL, free INTEGER NOT NULL, total INTEGER NOT NULL, PRIMARY KEY(day, root));
        """,
    ];

    private static void Migrate(SqliteConnection c)
    {
        var v = Convert.ToInt32(Scalar(c, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (v > Migrations.Length) throw new InvalidDataException("This SleekHub database was created by a newer version of the app.");
        for (; v < Migrations.Length; v++)
        {
            using var tx = c.BeginTransaction();
            Exec(c, Migrations[v] + $"PRAGMA user_version={v + 1};", tx);
            tx.Commit();
        }
    }

    public static int Exec(SqliteConnection c, string sql, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, sql, tx, args);
        return cmd.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection c, string sql, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, sql, tx, args);
        return cmd.ExecuteScalar();
    }

    public static SqliteCommand Cmd(SqliteConnection c, string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static string? Iso(DateTime? d) => d?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    public static DateTime Date(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

public static class ReaderExtensions
{
    public static string? StrOrNull(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : r.GetString(i); }
    public static DateTime? DateOrNull(this SqliteDataReader r, string col) => r.StrOrNull(col) is { } s ? Database.Date(s) : null;
    public static bool Bool(this SqliteDataReader r, string col) => r.GetInt64(r.GetOrdinal(col)) != 0;
}
