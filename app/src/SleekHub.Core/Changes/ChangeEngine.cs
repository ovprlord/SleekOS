using System.Text.Json;
using SleekHub.Core.Data;

namespace SleekHub.Core.Changes;

public enum ChangeStatus { Pending, Applied, AppliedNeedsRestart, Failed, Undone, UndoneNeedsRestart, UndoFailed }

public sealed record ChangeRequest(string Title, string Description, string Category, RiskLevel Risk, ChangeOp Op);

public sealed record ChangeRecord
{
    public long Id { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string Category { get; init; }
    public RiskLevel Risk { get; init; }
    public ChangeStatus Status { get; init; }
    public ChangeOp? Op { get; init; }
    public string? Before { get; init; }
    public string? Error { get; init; }
    public string? Note { get; init; }
    public bool IsActive => Status is ChangeStatus.Applied or ChangeStatus.AppliedNeedsRestart or ChangeStatus.UndoFailed;
    /// <summary>Only offered when the change is in effect, is of a reversible kind, and its previous state was actually saved.</summary>
    public bool CanUndo => IsActive && Op is { Reversible: true } && Before is not null;
}

public enum WorkKind { Apply, Undo }
public sealed record WorkItem(long Id, WorkKind Kind, ChangeOp Op, string? Before);
public sealed record WorkResult(long Id, bool Ok, string? Error = null, bool NeedsRestart = false);
public sealed record WorkBatch(IReadOnlyList<WorkItem> Items, bool CreateRestorePoint, string UserSid, string RestorePointName);
public sealed record WorkReport(IReadOnlyList<WorkResult> Results, string? RestorePointNote);

/// <summary>The part that touches Windows. Implemented in SleekHub.Platform; faked in tests.</summary>
public interface ISystemOps
{
    /// <summary>Reads the state <paramref name="op"/> would change, as JSON. Must not need elevation.</summary>
    string Capture(ChangeOp op);
    /// <summary>True when the system currently matches what <paramref name="op"/> sets.</summary>
    bool IsApplied(ChangeOp op);
    /// <summary>Runs a batch, elevating once if any item needs it. Never throws for a single failed item.</summary>
    Task<WorkReport> RunAsync(WorkBatch batch, CancellationToken ct);
    string CurrentUserSid { get; }
}

public sealed class ChangeEngine(Database db, ISystemOps ops, SettingsStore settings, IAppLog log, SafetyContext safety)
{
    private readonly SemaphoreSlim _one = new(1, 1);
    public event Action? HistoryChanged;
    public SafetyContext Safety => safety;

    /// <summary>
    /// Validates everything first, saves the original state to disk, applies, then reads the system back to confirm.
    /// Records are written before anything is touched, so an interruption still leaves a way back.
    /// </summary>
    public async Task<IReadOnlyList<ChangeRecord>> ApplyAsync(IReadOnlyList<ChangeRequest> requests, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            var ids = new List<long>();
            var work = new List<WorkItem>();
            foreach (var r in requests)
            {
                string? before = null, error = null;
                try
                {
                    SafetyPolicy.Validate(r.Op, safety);
                    before = await Task.Run(() => ops.Capture(r.Op), ct);
                }
                catch (Exception e) when (e is not OperationCanceledException) { error = e.Message; }
                var id = Insert(r, before, error);
                ids.Add(id);
                if (error is null) work.Add(new WorkItem(id, WorkKind.Apply, r.Op, before));
                log.Info($"Change #{id} {(error is null ? "starting" : "refused: " + error)}: {r.Title} [{r.Op.Technical}]");
            }
            await RunAsync(work, WorkKind.Apply, ct);
            var all = History().ToDictionary(h => h.Id);
            return [.. ids.Select(i => all[i])];
        }
        finally { _one.Release(); HistoryChanged?.Invoke(); }
    }

    /// <summary>True when something other than SleekHub has altered the setting since, so undoing would discard that newer value.</summary>
    public bool HasDrifted(ChangeRecord r) => r.Op is not null && !ops.IsApplied(r.Op);

    public async Task<IReadOnlyList<ChangeRecord>> UndoAsync(IReadOnlyList<ChangeRecord> records, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            // Newest first, so stacked changes to one setting unwind in the right order.
            // Read again, because an earlier click may have undone some of these while this one waited.
            var asked = records.Select(r => r.Id).ToHashSet();
            var work = History().Where(r => asked.Contains(r.Id) && r.CanUndo).OrderByDescending(r => r.Id).Select(r => new WorkItem(r.Id, WorkKind.Undo, r.Op!, r.Before)).ToList();
            foreach (var w in work) log.Info($"Change #{w.Id} undo starting [{w.Op.Technical}]");
            await RunAsync(work, WorkKind.Undo, ct);
            var ids = work.Select(w => w.Id).ToHashSet();
            return [.. History().Where(h => ids.Contains(h.Id))];
        }
        finally { _one.Release(); HistoryChanged?.Invoke(); }
    }

    private async Task RunAsync(List<WorkItem> work, WorkKind kind, CancellationToken ct)
    {
        if (work.Count == 0) return;
        WorkReport report;
        try
        {
            var wantPoint = kind == WorkKind.Apply && settings.Current.CreateRestorePoints && work.Any(w => w.Op.RequiresAdmin);
            report = await ops.RunAsync(new WorkBatch(work, wantPoint, ops.CurrentUserSid, "SleekHub changes"), ct);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Error("Change batch failed", e);
            report = new WorkReport([.. work.Select(w => new WorkResult(w.Id, false, e.Message))], null);
        }
        var results = report.Results.ToDictionary(r => r.Id);
        foreach (var w in work)
        {
            var r = results.GetValueOrDefault(w.Id) ?? new WorkResult(w.Id, false, "No result was returned for this change.");
            // The helper can be lost after it made the change but before it said so. Calling that failed would hide the way back.
            if (kind == WorkKind.Apply && !r.Ok && await Task.Run(() => TookEffect(w), CancellationToken.None))
            {
                log.Info($"Change #{w.Id} was reported as failed but is in effect: {r.Error}");
                r = new WorkResult(w.Id, true);
            }
            var status = (kind, r.Ok, r.NeedsRestart) switch
            {
                (WorkKind.Apply, true, false) => ChangeStatus.Applied,
                (WorkKind.Apply, true, true) => ChangeStatus.AppliedNeedsRestart,
                (WorkKind.Apply, false, _) => ChangeStatus.Failed,
                (_, true, false) => ChangeStatus.Undone,
                (_, true, true) => ChangeStatus.UndoneNeedsRestart,
                _ => ChangeStatus.UndoFailed,
            };
            using var c = db.Open();
            Database.Exec(c, "UPDATE changes SET status=$s, error=$e, note=COALESCE($n, note), updated_utc=$u WHERE id=$id", null,
                ("$s", status.ToString()), ("$e", r.Error), ("$n", w.Op.RequiresAdmin ? report.RestorePointNote : null), ("$u", Database.Iso(DateTime.UtcNow)), ("$id", w.Id));
            log.Info($"Change #{w.Id} -> {status}{(r.Error is null ? "" : ": " + r.Error)}");
        }
    }

    private bool TookEffect(WorkItem w)
    {
        try { return ops.IsApplied(w.Op) && ops.Capture(w.Op) != w.Before; }
        // Some originals, such as a moved shortcut, cannot be read any more once the change is made.
        catch (FileNotFoundException) { return w.Op is StartupShortcutOp; }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    /// <summary>
    /// Anything still marked Pending was interrupted (crash, power cut). Check the real system rather than guess what happened.
    /// </summary>
    public int ResolveInterrupted()
    {
        var stuck = Read("WHERE status='Pending'"); // runs at every start, so it does not read the whole history
        foreach (var r in stuck)
        {
            bool applied;
            try { applied = r.Op is not null && ops.IsApplied(r.Op); } catch (Exception e) { log.Error("Checking interrupted change", e); applied = false; }
            using var c = db.Open();
            Database.Exec(c, "UPDATE changes SET status=$s, error=$e WHERE id=$id", null, ("$id", r.Id),
                ("$s", (applied ? ChangeStatus.Applied : ChangeStatus.Failed).ToString()), ("$e", applied ? null : "SleekHub was interrupted before this finished."));
        }
        return stuck.Count;
    }

    /// <summary>Logs something that happened but cannot be undone, such as a cleanup.</summary>
    public void RecordAction(string title, string description, string category, bool ok, string? error = null)
    {
        using (var c = db.Open())
            Database.Exec(c, "INSERT INTO changes(created_utc,title,description,category,risk,status,error,updated_utc) VALUES($n,$t,$d,$c,'Low',$s,$e,$n)", null,
                ("$n", Database.Iso(DateTime.UtcNow)), ("$t", title), ("$d", description), ("$c", category), ("$s", (ok ? ChangeStatus.Applied : ChangeStatus.Failed).ToString()), ("$e", error));
        log.Info($"{title}: {description}{(error is null ? "" : " | " + error)}");
        HistoryChanged?.Invoke();
    }

    private long Insert(ChangeRequest r, string? before, string? error)
    {
        using var c = db.Open();
        return (long)Database.Scalar(c,
            """
            INSERT INTO changes(created_utc,title,description,category,risk,status,op,before_state,error,updated_utc)
            VALUES($n,$t,$d,$c,$r,$s,$o,$b,$e,$n) RETURNING id
            """, null, ("$n", Database.Iso(DateTime.UtcNow)), ("$t", r.Title), ("$d", r.Description), ("$c", r.Category), ("$r", r.Risk.ToString()),
            ("$s", (error is null ? ChangeStatus.Pending : ChangeStatus.Failed).ToString()), ("$o", JsonSerializer.Serialize(r.Op)), ("$b", before), ("$e", error))!;
    }

    public List<ChangeRecord> History() => Read("");

    private List<ChangeRecord> Read(string where)
    {
        using var c = db.Open();
        using var cmd = Database.Cmd(c, $"SELECT * FROM changes {where} ORDER BY id DESC", null);
        using var r = cmd.ExecuteReader();
        var list = new List<ChangeRecord>();
        while (r.Read())
        {
            ChangeOp? op = null;
            try { if (r.StrOrNull("op") is { } j) op = JsonSerializer.Deserialize<ChangeOp>(j); } catch (JsonException) { }
            list.Add(new ChangeRecord
            {
                Id = r.GetInt64(r.GetOrdinal("id")), CreatedUtc = Database.Date(r.StrOrNull("created_utc")!), UpdatedUtc = Database.Date(r.StrOrNull("updated_utc")!),
                Title = r.StrOrNull("title")!, Description = r.StrOrNull("description")!, Category = r.StrOrNull("category")!,
                Risk = Enum.TryParse<RiskLevel>(r.StrOrNull("risk"), out var k) ? k : RiskLevel.Low,
                Status = Enum.TryParse<ChangeStatus>(r.StrOrNull("status"), out var s) ? s : ChangeStatus.Failed,
                Op = op, Before = r.StrOrNull("before_state"), Error = r.StrOrNull("error"), Note = r.StrOrNull("note"),
            });
        }
        return list;
    }

    public ChangeRecord? ActiveFor(ChangeOp op) => History().FirstOrDefault(h => h.CanUndo && Equals(h.Op, op));
}
