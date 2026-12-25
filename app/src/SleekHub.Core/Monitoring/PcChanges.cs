using System.Text.RegularExpressions;
using SleekHub.Core.Data;

namespace SleekHub.Core.Monitoring;

public enum PcKind { Program, StoreApp, Startup, Windows, Driver }

/// <param name="Value">A version, or on and off for startup entries. Null when the program does not state one.</param>
/// <param name="DateUtc">When Windows says it was installed or last updated, if it says so.</param>
public sealed record PcItem(PcKind Kind, string Key, string Name, string? Value, DateTime? DateUtc = null);

/// <param name="Old">Null when it was not there before; empty when it was there without a version.</param>
/// <param name="New">Null when it is gone; empty when it is there without a version.</param>
public sealed record PcChange(DateTime AtUtc, PcKind Kind, string Key, string Name, string? Old, string? New)
{
    public bool Added => Old is null;
    public bool Removed => New is null;
    public string Text => Kind switch
    {
        PcKind.Startup when Added => "Starts with Windows now",
        PcKind.Startup when Removed => "No longer starts with Windows",
        PcKind.Startup => New == "on" ? "Turned on: starts with Windows again" : "Turned off: does not start with Windows any more",
        _ when Added => New is { Length: > 0 } ? $"Installed, version {New}" : "Installed",
        _ when Removed => Old is { Length: > 0 } ? $"Removed, was version {Old}" : "Removed",
        _ => Old is { Length: > 0 } && New is { Length: > 0 } ? $"Changed from version {Old} to {New}" : New is { Length: > 0 } ? $"Changed, now version {New}" : "Changed",
    };
}

/// <summary>Keeps the last known list of what is on this PC and writes down what is different at each comparison. Everything stays in SleekHub's own database.</summary>
public sealed partial class PcChanges(Database db)
{
    private const string Meta = "meta";

    /// <summary>When the lists were compared last, or null when nothing was stored yet.</summary>
    public DateTime? LastCheck => Read("checked");
    /// <summary>When the first list was stored. Nothing before this was seen by SleekHub itself.</summary>
    public DateTime? Since => Read("since");
    private DateTime? Read(string key)
    {
        using var c = db.Open();
        return Database.Scalar(c, "SELECT value FROM pc_state WHERE kind=$k AND key=$i", null, ("$k", Meta), ("$i", key)) is string s ? Database.Date(s) : null;
    }

    /// <summary>Compares with the stored lists and stores the new ones.</summary>
    /// <param name="lists">Only the kinds that could be read. A list that failed is left out, so it does not look as if everything was removed.</param>
    /// <returns>What is different. The first list of a kind has nothing to be compared with.</returns>
    public IReadOnlyList<PcChange> Compare(IReadOnlyDictionary<PcKind, IReadOnlyList<PcItem>> lists, DateTime utc)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        void Note(string key) => Database.Exec(c, "INSERT INTO pc_state(kind, key, name, value) VALUES($k,$i,'',$v) ON CONFLICT(kind, key) DO UPDATE SET value=$v", tx, ("$k", Meta), ("$i", key), ("$v", Database.Iso(utc)));
        var all = new List<PcChange>();
        foreach (var (kind, items) in lists)
        {
            var now = items.GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (Database.Scalar(c, "SELECT 1 FROM pc_state WHERE kind=$k AND key=$i", tx, ("$k", Meta), ("$i", "first:" + kind)) is null) Note("first:" + kind);
            else all.AddRange(Diff(kind, Stored(c, tx, kind), now, utc));
            Database.Exec(c, "DELETE FROM pc_state WHERE kind=$k", tx, ("$k", kind.ToString()));
            foreach (var i in now) Database.Exec(c, "INSERT INTO pc_state(kind, key, name, value) VALUES($k,$i,$n,$v)", tx, ("$k", kind.ToString()), ("$i", i.Key), ("$n", i.Name), ("$v", i.Value));
        }
        foreach (var x in all)
            Database.Exec(c, "INSERT INTO pc_log(at_utc, kind, key, name, old, new) VALUES($a,$k,$i,$n,$o,$w)", tx, ("$a", Database.Iso(x.AtUtc)), ("$k", x.Kind.ToString()), ("$i", x.Key), ("$n", x.Name), ("$o", x.Old), ("$w", x.New));
        if (Database.Scalar(c, "SELECT 1 FROM pc_state WHERE kind=$k AND key='since'", tx, ("$k", Meta)) is null) Note("since");
        Note("checked");
        tx.Commit();
        return all;
    }

    private static List<PcItem> Stored(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, PcKind kind)
    {
        using var cmd = Database.Cmd(c, "SELECT key, name, value FROM pc_state WHERE kind=$k", tx, ("$k", kind.ToString()));
        using var r = cmd.ExecuteReader();
        var l = new List<PcItem>();
        while (r.Read()) l.Add(new(kind, r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        return l;
    }

    public static IReadOnlyList<PcChange> Diff(PcKind kind, IReadOnlyList<PcItem> before, IReadOnlyList<PcItem> now, DateTime utc)
    {
        var old = before.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);
        var l = new List<PcChange>();
        var added = new List<PcItem>();
        foreach (var i in now)
        {
            if (!old.Remove(i.Key, out var was)) added.Add(i);
            else if ((was.Value ?? "") != (i.Value ?? "")) l.Add(new(utc, kind, i.Key, i.Name, was.Value ?? "", i.Value ?? ""));
        }
        // Many installers register each version as a new program. The same name without its number, gone and back in one go, is one update.
        foreach (var i in added)
        {
            var was = old.Values.FirstOrDefault(o => Plain(o.Name) == Plain(i.Name));
            if (was is not null) old.Remove(was.Key);
            if (was is not null && (was.Value ?? "") == (i.Value ?? "")) continue;
            l.Add(new(utc, kind, i.Key, i.Name, was is null ? null : was.Value ?? "", i.Value ?? ""));
        }
        l.AddRange(old.Values.Select(o => new PcChange(utc, kind, o.Key, o.Name, o.Value ?? "", null)));
        return l;
    }
    /// <summary>"7-Zip 24.08 (x64)" and "7-Zip 25.01 (x64)" are the same program.</summary>
    private static string Plain(string name) => Spaces().Replace(Number().Replace(name, " "), " ").Trim().ToLowerInvariant();
    [GeneratedRegex(@"(?<![\w.])v?\d+(\.\d+)+(?![\w])")] private static partial Regex Number();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    public IReadOnlyList<PcChange> Log()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT at_utc, kind, key, name, old, new FROM pc_log ORDER BY at_utc DESC, id", null);
        using var r = cmd.ExecuteReader();
        var l = new List<PcChange>();
        while (r.Read())
            if (Enum.TryParse<PcKind>(r.GetString(1), out var k)) l.Add(new(Database.Date(r.GetString(0)), k, r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
        return l;
    }

    public void Forget()
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, "DELETE FROM pc_state", tx);
        Database.Exec(c, "DELETE FROM pc_log", tx);
        tx.Commit();
    }

    /// <summary>Installers write the day as 20260131. Some write it in other ways, which would only be a guess.</summary>
    public static DateTime? InstallDate(string? s) =>
        DateTime.TryParseExact(s, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var d) && d.Year >= 2000 && d < DateTime.Now.AddDays(1) ? d.ToUniversalTime() : null;
}
