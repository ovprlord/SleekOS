using System.Diagnostics;
using System.IO.Pipes;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using SleekHub.Core;
using SleekHub.Core.Changes;

namespace SleekHub.Platform;

/// <summary>
/// Carries out validated changes. The app itself runs without administrator rights; when an item needs them, a second copy of the
/// app is started through the normal Windows prompt, handles that one batch over a private pipe, and exits.
/// </summary>
public sealed partial class SystemOps(SafetyContext safety, IAppLog log) : ISystemOps
{
    public const string WorkerSwitch = "--elevated-worker";
    public string CurrentUserSid { get; } = WindowsIdentity.GetCurrent().User?.Value ?? "";

    public static bool IsElevated
    {
        get { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    public string Capture(ChangeOp op) => Executor.Capture(op, null);
    public bool IsApplied(ChangeOp op) => Executor.IsApplied(op, null);

    public async Task<WorkReport> RunAsync(WorkBatch batch, CancellationToken ct)
    {
        var elevated = IsElevated;
        var note = elevated && batch.CreateRestorePoint && batch.Items.Any(i => i.Op.RequiresAdmin) ? await Task.Run(() => RestorePoint.Create(batch.RestorePointName), ct) : null;
        var r = await BatchRunner.RunAsync(batch, elevated, b => RunElevatedAsync(b, Environment.ProcessPath!, ct), i => Executor.Run(i, safety, null), log, ct);
        return note is null ? r : r with { RestorePointNote = note };
    }

    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNamedPipeClientProcessId(nint pipe, out uint pid);

    internal static async Task<WorkReport> RunElevatedAsync(WorkBatch batch, string exe, CancellationToken ct)
    {
        var name = "SleekHub-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var acl = new PipeSecurity();
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        // The prompt may be approved with another administrator's account.
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        await using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, acl);

        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        psi.ArgumentList.Add(WorkerSwitch);
        psi.ArgumentList.Add(name);
        Process worker;
        try { worker = await Task.Run(() => Process.Start(psi), ct) ?? throw new InvalidOperationException("The administrator helper did not start."); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { throw new PromptDeclinedException(e); }

        using (worker)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            try { await pipe.WaitForConnectionAsync(limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("The administrator helper did not respond."); }
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid) || pid != worker.Id) throw new SafetyException("An unexpected program connected to the helper channel.");
            await WriteAsync(pipe, batch, ct);
            // Not cancellable from here on: abandoning a half-finished batch would lose track of what was changed.
            return await ReadAsync<WorkReport>(pipe, CancellationToken.None);
        }
    }

    /// <summary>Entry point of the elevated copy. Validates everything again before touching the system.</summary>
    public static int RunWorker(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(15000);
            var batch = ReadAsync<WorkBatch>(pipe, default).GetAwaiter().GetResult();
            var sid = new SecurityIdentifier(batch.UserSid).Value;
            var safety = SafetyContext.FromSystem();
            var note = batch.CreateRestorePoint ? RestorePoint.Create(batch.RestorePointName) : null;
            var results = batch.Items.Select(i => Executor.Run(i, safety, sid)).ToList();
            WriteAsync(pipe, new WorkReport(results, note), default).GetAwaiter().GetResult();
            pipe.WaitForPipeDrain();
            return 0;
        }
        catch (Exception e)
        {
            new FileLog(Path.Combine(Path.GetTempPath(), "SleekHub-worker.log")).Error("Elevated worker failed", e);
            return 1;
        }
    }

    private static async Task WriteAsync<T>(PipeStream p, T value, CancellationToken ct)
    {
        var b = JsonSerializer.SerializeToUtf8Bytes(value);
        await p.WriteAsync(BitConverter.GetBytes(b.Length), ct);
        await p.WriteAsync(b, ct);
        await p.FlushAsync(ct);
    }

    private static async Task<T> ReadAsync<T>(PipeStream p, CancellationToken ct)
    {
        var len = new byte[4];
        try
        {
            await p.ReadExactlyAsync(len, ct);
            var n = BitConverter.ToInt32(len);
            if (n is <= 0 or > 4 * 1024 * 1024) throw new InvalidDataException("Unexpected message size.");
            var b = new byte[n];
            await p.ReadExactlyAsync(b, ct);
            return JsonSerializer.Deserialize<T>(b) ?? throw new InvalidDataException("Empty message.");
        }
        catch (EndOfStreamException e) { throw new IOException("The administrator helper stopped before reporting a result. Check the Restore Center for the current state.", e); }
    }
}

internal static class Executor
{
    private sealed record FeatureBefore(OptionalFeatures.State State);
    private sealed record ShortcutBefore(bool Existed);

    public static string Capture(ChangeOp op, string? sid) => op switch
    {
        RegistryValueOp r => JsonSerializer.Serialize(RegistryValues.Read(r.Root, r.Key, r.Name, sid)),
        RegistryListOp l => JsonSerializer.Serialize(RegistryValues.Read(l.Root, l.Key, l.Name, sid)),
        ServiceStartOp s => JsonSerializer.Serialize(Services.Read(s.Service) ?? throw new InvalidOperationException("That service is not installed.")),
        PowerSchemeOp => JsonSerializer.Serialize(Power.Active()),
        OptionalFeatureOp f => JsonSerializer.Serialize(new FeatureBefore(OptionalFeatures.Read().GetValueOrDefault(f.Feature))),
        StartupShortcutOp s => File.Exists(s.Source) ? JsonSerializer.Serialize(new ShortcutBefore(true)) : throw new FileNotFoundException("The shortcut is no longer there."),
        RemoveAppOp a => JsonSerializer.Serialize(a.PackageFullName),
        _ => throw new NotSupportedException(),
    };

    public static bool IsApplied(ChangeOp op, string? sid) => op switch
    {
        RegistryValueOp r => RegistryValues.Read(r.Root, r.Key, r.Name, sid).Same(r.New),
        RegistryListOp l => (RegistryValues.Read(l.Root, l.Key, l.Name, sid).Items ?? []).Contains(l.Item, StringComparer.OrdinalIgnoreCase),
        ServiceStartOp s => Services.Read(s.Service)?.Start == (int)s.Start,
        PowerSchemeOp p => Power.Active() == p.Scheme,
        OptionalFeatureOp f => OptionalFeatures.Read().GetValueOrDefault(f.Feature) is OptionalFeatures.State.Disabled or OptionalFeatures.State.Absent,
        StartupShortcutOp s => !File.Exists(s.Source) && File.Exists(s.Backup),
        RemoveAppOp a => !StoreApps.IsInstalled(a.PackageFullName),
        _ => false,
    };

    public static WorkResult Run(WorkItem i, SafetyContext safety, string? sid)
    {
        try
        {
            SafetyPolicy.Validate(i.Op, safety);
            if (i is { Kind: WorkKind.Undo, Before: { } b }) SafetyPolicy.ValidateUndo(i.Op, b);
            var restart = i.Kind == WorkKind.Apply ? Apply(i.Op, sid) : Undo(i.Op, i.Before ?? throw new InvalidOperationException("The original value was not saved."), sid);
            // Trust the system, not the call: read it back.
            if (!restart && !(i.Kind == WorkKind.Apply ? IsApplied(i.Op, sid) : IsRestored(i.Op, i.Before!, sid)))
                return new WorkResult(i.Id, false, "Windows accepted the change but the setting did not take effect. Another program or a policy may control it.");
            return new WorkResult(i.Id, true, null, restart);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new WorkResult(i.Id, false, e.Message); }
    }

    private static bool Apply(ChangeOp op, string? sid)
    {
        switch (op)
        {
            case RegistryValueOp r: RegistryValues.Write(r.Root, r.Key, r.Name, r.New, sid); break;
            case RegistryListOp l:
            {
                var items = (RegistryValues.Read(l.Root, l.Key, l.Name, sid).Items ?? []).ToList();
                if (!items.Contains(l.Item, StringComparer.OrdinalIgnoreCase)) items.Add(l.Item);
                RegistryValues.Write(l.Root, l.Key, l.Name, new RegData(true, RegKind.MultiString, Items: [.. items]), sid);
                break;
            }
            case ServiceStartOp s: Services.SetStart(s.Service, (int)s.Start, false); break;
            case PowerSchemeOp p: Power.SetActive(p.Scheme); break;
            case OptionalFeatureOp f: return OptionalFeatures.Set(f.Feature, false);
            case StartupShortcutOp s:
                if (s.AllUsers) AdminFolder.Prepare(Path.GetDirectoryName(s.Backup)!);
                else Directory.CreateDirectory(Path.GetDirectoryName(s.Backup)!);
                // Never over an earlier copy: that one belongs to another change that can still be undone.
                if (File.Exists(s.Backup)) throw new IOException("A shortcut with the same name was saved earlier. Scan again and repeat this.");
                File.Move(s.Source, s.Backup);
                if (s.AllUsers) AdminFolder.TakeOver(s.Backup);
                break;
            case RemoveAppOp a: StoreApps.RemoveAsync(a).GetAwaiter().GetResult(); break;
            default: throw new NotSupportedException();
        }
        return false;
    }

    private static bool Undo(ChangeOp op, string before, string? sid)
    {
        T B<T>() => JsonSerializer.Deserialize<T>(before) ?? throw new InvalidDataException("The saved original value is damaged.");
        switch (op)
        {
            case RegistryValueOp r: RegistryValues.Write(r.Root, r.Key, r.Name, B<RegData>(), sid); break;
            case RegistryListOp l:
            {
                var had = B<RegData>();
                var items = (RegistryValues.Read(l.Root, l.Key, l.Name, sid).Items ?? []).Where(x => (had.Items ?? []).Contains(x, StringComparer.OrdinalIgnoreCase) || !x.Equals(l.Item, StringComparison.OrdinalIgnoreCase)).ToArray();
                RegistryValues.Write(l.Root, l.Key, l.Name, items.Length == 0 && !had.Exists ? RegData.Missing : new RegData(true, RegKind.MultiString, Items: items), sid);
                break;
            }
            case ServiceStartOp s: var st = B<ServiceState>(); Services.SetStart(s.Service, st.Start, st.Delayed); break;
            case PowerSchemeOp: Power.SetActive(B<Guid>()); break;
            case OptionalFeatureOp f: return B<FeatureBefore>().State == OptionalFeatures.State.Enabled && OptionalFeatures.Set(f.Feature, true);
            case StartupShortcutOp s:
                if (!File.Exists(s.Backup)) throw new FileNotFoundException("The saved shortcut is missing, so it cannot be put back.");
                if (s.AllUsers)
                {
                    AdminFolder.Prepare(Path.GetDirectoryName(s.Backup)!);
                    if (!AdminFolder.Trusted(s.Backup)) throw new SafetyException($"Another program may have changed the saved shortcut, so it was not put back. It is still at {s.Backup}.");
                }
                if (File.Exists(s.Source)) throw new IOException("A shortcut with the same name is already in the Startup folder.");
                File.Move(s.Backup, s.Source);
                break;
            default: throw new NotSupportedException("This change cannot be undone.");
        }
        return false;
    }

    private static bool IsRestored(ChangeOp op, string before, string? sid) => op switch
    {
        RegistryListOp l when JsonSerializer.Deserialize<RegData>(before) is { } had => (had.Items ?? []).Contains(l.Item, StringComparer.OrdinalIgnoreCase) || !IsApplied(op, sid),
        RegistryValueOp r => JsonSerializer.Deserialize<RegData>(before) is { } d && d.Same(RegistryValues.Read(r.Root, r.Key, r.Name, sid)),
        ServiceStartOp s => JsonSerializer.Deserialize<ServiceState>(before)?.Start == Services.Read(s.Service)?.Start,
        StartupShortcutOp s => File.Exists(s.Source),
        PowerSchemeOp => JsonSerializer.Deserialize<Guid>(before) == Power.Active(),
        _ => true,
    };
}

internal static class RestorePoint
{
    /// <summary>Asks Windows for a restore point and reports what really happened, since the call can succeed without creating one.</summary>
    public static string Create(string name)
    {
        try
        {
            var before = Latest();
            using var c = new ManagementClass(@"\\.\root\default", "SystemRestore", null);
            using var p = c.GetMethodParameters("CreateRestorePoint");
            p["Description"] = name;
            p["RestorePointType"] = 12; // MODIFY_SETTINGS
            p["EventType"] = 100; // BEGIN_SYSTEM_CHANGE
            using var r = c.InvokeMethod("CreateRestorePoint", p, null);
            var code = Convert.ToUInt32(r["ReturnValue"]);
            if (code == 1058) return "No Windows restore point: System Protection is turned off on this PC.";
            if (code != 0) return $"No Windows restore point: Windows returned error {code}.";
            return Latest() > before ? "Windows restore point created." : "No new Windows restore point: Windows makes at most one every 24 hours. The earlier one is still available.";
        }
        catch (ManagementException e) when (e.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.NotFound) { return "No Windows restore point: System Restore is not available on this PC."; }
        // Whatever goes wrong here, the confirmed changes keep their own saved originals, so the batch goes on and the reason is shown.
        catch (Exception e) when (e is not OutOfMemoryException) { return "No Windows restore point: " + (e.GetBaseException().Message).Trim(); }
    }

    private static long Latest()
    {
        using var s = new ManagementObjectSearcher(@"\\.\root\default", "SELECT SequenceNumber FROM SystemRestore");
        long max = 0;
        foreach (var o in s.Get()) using (o) max = Math.Max(max, Convert.ToInt64(o["SequenceNumber"]));
        return max;
    }
}
