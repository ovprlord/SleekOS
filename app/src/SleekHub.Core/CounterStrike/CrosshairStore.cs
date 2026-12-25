using SleekHub.Core.Data;

namespace SleekHub.Core.CounterStrike;

public sealed record SavedCrosshair(long Id, string Name, string Code, DateTime AddedUtc);

public sealed class CrosshairStore(Database db)
{
    public IReadOnlyList<SavedCrosshair> All()
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, "SELECT id, name, code, added_utc FROM crosshairs ORDER BY name COLLATE NOCASE, id", null);
        using var r = cmd.ExecuteReader();
        var l = new List<SavedCrosshair>();
        while (r.Read()) l.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), Database.Date(r.GetString(3))));
        return l;
    }
    public long Add(string name, string code)
    {
        using var c = db.Open();
        return Convert.ToInt64(Database.Scalar(c, "INSERT INTO crosshairs(name, code, added_utc) VALUES($n,$c,$t) RETURNING id", null, ("$n", Name(name)), ("$c", code), ("$t", Database.Iso(DateTime.UtcNow))));
    }
    /// <summary>Puts a removed one back exactly as it was.</summary>
    public void Restore(SavedCrosshair s) { using var c = db.Open(); Database.Exec(c, "INSERT OR IGNORE INTO crosshairs(id, name, code, added_utc) VALUES($i,$n,$c,$t)", null, ("$i", s.Id), ("$n", s.Name), ("$c", s.Code), ("$t", Database.Iso(s.AddedUtc))); }
    public void Rename(long id, string name) { using var c = db.Open(); Database.Exec(c, "UPDATE crosshairs SET name=$n WHERE id=$i", null, ("$n", Name(name)), ("$i", id)); }
    public void Change(long id, string code) { using var c = db.Open(); Database.Exec(c, "UPDATE crosshairs SET code=$c WHERE id=$i", null, ("$c", code), ("$i", id)); }
    public void Remove(long id) { using var c = db.Open(); Database.Exec(c, "DELETE FROM crosshairs WHERE id=$i", null, ("$i", id)); }
    private static string Name(string n) => n.Trim() is { Length: > 0 } t ? t.Length > 60 ? t[..60] : t : "My crosshair";
}
