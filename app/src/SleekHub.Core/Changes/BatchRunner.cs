namespace SleekHub.Core.Changes;

/// <summary>The user said no to the administrator prompt.</summary>
public sealed class PromptDeclinedException(Exception? inner = null) : Exception(Text, inner)
{
    public const string Text = "The administrator prompt was declined, so nothing was changed.";
}

/// <summary>Decides the order of a batch: what needs an administrator goes first, and a declined prompt stops everything after it.</summary>
public static class BatchRunner
{
    public static async Task<WorkReport> RunAsync(WorkBatch batch, bool elevated, Func<WorkBatch, Task<WorkReport>> admin, Func<WorkItem, WorkResult> here, IAppLog log, CancellationToken ct)
    {
        var local = batch.Items.Where(i => elevated || !i.Op.RequiresAdmin).ToList();
        var other = batch.Items.Except(local).ToList();
        var results = new List<WorkResult>();
        string? note = null;
        if (other.Count > 0)
        {
            try
            {
                var r = await admin(batch with { Items = other });
                results.AddRange(r.Results);
                note = r.RestorePointNote;
            }
            catch (PromptDeclinedException e)
            {
                log.Info("The administrator prompt was declined");
                return new WorkReport([.. batch.Items.Select(i => new WorkResult(i.Id, false, e.Message))], null);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                log.Error("Elevated batch failed", e);
                results.AddRange(other.Select(a => new WorkResult(a.Id, false, e.Message)));
            }
        }
        results.AddRange(await Task.Run(() => local.Select(here).ToList(), ct));
        return new WorkReport(results, note);
    }
}
