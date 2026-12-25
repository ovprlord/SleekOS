using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using SleekHub.Core;
using SleekHub.Core.Data;
using SleekHub.Core.Games;
using SleekHub.Core.Monitoring;

namespace SleekHub.Platform;

/// <summary>
/// Samples hardware on one background loop. Expensive readings (per-process, GPU engines) are only taken while something needs them,
/// and nothing runs while the window is hidden.
/// </summary>
public sealed partial class HardwareMonitor : IAsyncDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalMemoryStatusEx(ref MemoryStatus m);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    private readonly SettingsStore _settings;
    private readonly IAppLog _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly ManualResetEventSlim _wake = new(true);
    private readonly Thread _thread;
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMilliseconds(800) };
    private int _processUsers, _live, _glance;
    private volatile bool _hidden, _heat;

    public History<MetricsSnapshot> History { get; } = new(3600);
    public MetricsSnapshot? Latest { get; private set; }
    public IReadOnlyList<ProcessSample> Processes { get; private set; } = [];
    public HardwareInfo? Info { get; private set; }
    /// <summary>Raised on the monitor thread after each sample.</summary>
    public event Action<MetricsSnapshot>? Sampled;
    /// <summary>Why there is no CPU temperature, in words the user can act on.</summary>
    public string CpuTempHint => _settings.Current.ReadLibreHardwareMonitor
        ? "Windows does not share this. Run LibreHardwareMonitor with its web server on and SleekHub will read it."
        : "Windows does not share this. Reading it from LibreHardwareMonitor is turned off in Settings.";

    public HardwareMonitor(SettingsStore settings, IAppLog log)
    {
        (_settings, _log) = (settings, log);
        _thread = new Thread(Loop) { IsBackground = true, Name = "Hardware monitor", Priority = ThreadPriority.BelowNormal };
    }

    public void Start() => _thread.Start();
    public void SetHidden(bool hidden) { _hidden = hidden; Wake(); }
    /// <summary>Keeps one reading every ten seconds going while hidden, for the heat warning during a game.</summary>
    public void WatchHeat(bool on) { if (_heat == on) return; _heat = on; Wake(); }
    private bool Paused => _hidden && !_heat && _settings.Current.PauseMonitoringWhenHidden;
    private void Wake() { if (Paused) _wake.Reset(); else _wake.Set(); }

    /// <summary>Full speed while the result is held: the Performance Monitor.</summary>
    public IDisposable WatchClosely() { Interlocked.Increment(ref _live); _wake2.Set(); return new Lease(() => Interlocked.Decrement(ref _live)); }
    /// <summary>Half speed, for the small readings on Home.</summary>
    public IDisposable Glance() { Interlocked.Increment(ref _glance); _wake2.Set(); return new Lease(() => Interlocked.Decrement(ref _glance)); }
    private readonly AutoResetEvent _wake2 = new(false);
    /// <summary>With nothing on screen that shows a reading, one now and then is enough to keep the history going.</summary>
    public int CurrentIntervalMs
    {
        get
        {
            var ms = Math.Clamp(_settings.Current.MonitorIntervalMs, 500, 10000) * (_settings.Current.SaveResources ? 2 : 1);
            return Volatile.Read(ref _live) > 0 ? ms : Volatile.Read(ref _glance) > 0 ? Math.Min(ms * 2, 10000) : Math.Max(ms, 10000);
        }
    }

    /// <summary>Per-process sampling runs only between this call and disposing the result.</summary>
    public IDisposable NeedProcesses()
    {
        Interlocked.Increment(ref _processUsers);
        return new Lease(() => Interlocked.Decrement(ref _processUsers));
    }
    private sealed class Lease(Action end) : IDisposable { private int _done; public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) end(); } }

    private void Loop()
    {
        GpuAdapter? gpu = null;
        try { gpu = GpuInfo.Primary(); Info = ReadInfo(gpu); }
        catch (Exception e) { _log.Error("Reading hardware info", e); }
        var luid = gpu is null ? null : $"luid_0x{gpu.LuidHigh:X8}_0x{gpu.LuidLow:X8}";

        using var pdh = new PdhQuery();
        var cGpu = pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
        var cGpuMem = pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        var cDisk = pdh.Add(@"\PhysicalDisk(_Total)\% Idle Time");
        var cRead = pdh.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        var cWrite = pdh.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        pdh.Collect();

        (long Idle, long Kernel, long User) cpu = default;
        GetSystemTimes(out cpu.Idle, out cpu.Kernel, out cpu.User);
        Dictionary<int, (long Cpu, long Created)> prev = [];
        long prevAt = 0;
        var net = new NetworkRates();
        net.Read();
        double? cpuTemp = null, gpuTemp = null;
        long nextTemp = 0, nextCpuTemp = 0;
        var engines = new Dictionary<int, double>();
        var perPid = new Dictionary<int, double>();
        var engineByName = engines.GetAlternateLookupSafe();

        WaitHandle[] waits = [_stop.Token.WaitHandle, _wake2];

        while (!_stop.IsCancellationRequested)
        {
            // Opening a page that shows readings cuts a long wait short.
            var waited = WaitHandle.WaitAny(waits, CurrentIntervalMs);
            if (waited == 0) return;
            if (waited == 1 && _stop.Token.WaitHandle.WaitOne(250)) return; // counters need a moment between two readings
            if (!_wake.IsSet)
            {
                try { _wake.Wait(_stop.Token); } catch (OperationCanceledException) { return; }
                // Start counting afresh. Otherwise the first reading would average the whole pause and be shown as "now".
                pdh.Collect();
                GetSystemTimes(out cpu.Idle, out cpu.Kernel, out cpu.User);
                net.Read();
                (prev, prevAt) = ([], 0);
                if (_stop.Token.WaitHandle.WaitOne(500)) return;
            }
            try
            {
                var now = Environment.TickCount64;
                var counters = pdh.Collect();

                double? cpuPct = null;
                if (GetSystemTimes(out var idle, out var kernel, out var user))
                {
                    var total = kernel - cpu.Kernel + (user - cpu.User); // kernel time includes idle
                    if (total > 0) cpuPct = Math.Clamp(100.0 * (total - (idle - cpu.Idle)) / total, 0, 100);
                    cpu = (idle, kernel, user);
                }

                var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                GlobalMemoryStatusEx(ref mem);

                var wantProcs = Volatile.Read(ref _processUsers) > 0;
                double? gpuPct = null;
                if (counters)
                {
                    engines.Clear();
                    perPid.Clear();
                    var any = false;
                    // Instance names look like pid_1234_luid_0x00000000_0x0000D3F2_phys_0_eng_0_engtype_3D.
                    // Like Task Manager: add up all processes per engine, then take the busiest engine.
                    pdh.ReadAll(cGpu, (name, v) =>
                    {
                        if (luid is not null && name.IndexOf(luid, StringComparison.OrdinalIgnoreCase) < 0) return;
                        any = true;
                        if (v <= 0) return;
                        var at = name.IndexOf("_luid_");
                        if (at < 0) return;
                        engineByName.Add(name[at..], v);
                        if (wantProcs && int.TryParse(name[4..at], out var pid)) perPid[pid] = Math.Max(perPid.GetValueOrDefault(pid), v);
                    });
                    if (any) gpuPct = Math.Clamp(engines.Count == 0 ? 0 : engines.Values.Max(), 0, 100);
                }

                ulong? gpuMem = null;
                if (counters && gpuPct is not null)
                    pdh.ReadAll(cGpuMem, (name, v) => { if (luid is null || name.IndexOf(luid, StringComparison.OrdinalIgnoreCase) >= 0) gpuMem = (gpuMem ?? 0) + (ulong)Math.Max(0, v); });

                if (now >= nextTemp) { gpuTemp = gpu is null ? null : GpuInfo.Temperature(gpu); nextTemp = now + 2000; }
                if (now >= nextCpuTemp)
                {
                    cpuTemp = _settings.Current.ReadLibreHardwareMonitor ? ReadCpuTemp() : null;
                    nextCpuTemp = now + (cpuTemp is null ? 30_000 : 2000); // not running: ask rarely
                }

                if (wantProcs)
                {
                    var list = ProcessList.Read();
                    var elapsed = prevAt == 0 ? 0 : (now - prevAt) * 10_000.0 * Environment.ProcessorCount;
                    var samples = new List<ProcessSample>(list.Count);
                    var next = new Dictionary<int, (long, long)>(list.Count);
                    foreach (var p in list)
                    {
                        var pct = elapsed > 0 && prev.TryGetValue(p.Pid, out var o) && o.Created == p.CreateTime ? Math.Clamp(100.0 * (p.CpuTicks - o.Cpu) / elapsed, 0, 100) : 0;
                        next[p.Pid] = (p.CpuTicks, p.CreateTime);
                        samples.Add(new ProcessSample(p.Pid, p.Name, pct, p.Memory, gpuPct is null ? null : perPid.GetValueOrDefault(p.Pid), p.SessionId));
                    }
                    (prev, prevAt, Processes) = (next, now, samples);
                }
                else if (prevAt != 0) { prev = []; prevAt = 0; }

                var rates = net.Read();
                var s = new MetricsSnapshot
                {
                    TimeUtc = DateTime.UtcNow, CpuPercent = cpuPct, GpuPercent = gpuPct, RamTotal = mem.Total, RamUsed = mem.Total - mem.Avail, CpuTemp = cpuTemp, GpuTemp = gpuTemp,
                    GpuMemoryUsed = gpuMem, DiskPercent = counters && pdh.Read(cDisk) is { } di ? Math.Clamp(100 - di, 0, 100) : null,
                    DiskReadBytes = counters ? pdh.Read(cRead) : null, DiskWriteBytes = counters ? pdh.Read(cWrite) : null, NetDownBytes = rates?.Down, NetUpBytes = rates?.Up,
                };
                Latest = s;
                History.Add(s);
                Sampled?.Invoke(s);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { _log.Error("Hardware sample failed", e); }
        }
    }

    private static HardwareInfo ReadInfo(GpuAdapter? gpu)
    {
        var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref mem);
        using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return new HardwareInfo((k?.GetValue("ProcessorNameString") as string)?.Trim() is { Length: > 0 } n ? n : "Processor", string.IsNullOrWhiteSpace(gpu?.Name) ? null : gpu.Name, mem.Total, gpu?.DedicatedMemory is > 0 and var v ? v : null, Environment.ProcessorCount);
    }

    private double? ReadCpuTemp()
    {
        try
        {
            using var r = _http.Send(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_settings.Current.LibreHardwareMonitorPort}/data.json"));
            if (!r.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(r.Content.ReadAsStream());
            return CpuTempFrom(doc.RootElement);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException) { return null; }
    }

    /// <summary>Prefers the package sensor; otherwise the hottest CPU sensor.</summary>
    public static double? CpuTempFrom(JsonElement root)
    {
        double? package = null, max = null;
        void Visit(JsonElement e, int depth)
        {
            if (depth > 32 || e.ValueKind != JsonValueKind.Object) return;
            if (e.Str("SensorId") is { } id && id.Contains("cpu/", StringComparison.OrdinalIgnoreCase) && id.Contains("/temperature/", StringComparison.OrdinalIgnoreCase) && e.Str("Value") is { } v)
            {
                var num = v.Split(' ')[0].Replace(',', '.');
                if (double.TryParse(num, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) && t is > 0 and < 150)
                {
                    if (v.Contains('F')) t = (t - 32) / 1.8;
                    if (e.Str("Text") is { } name && (name.Contains("Package", StringComparison.OrdinalIgnoreCase) || name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))) package ??= t;
                    if (e.Str("Text")?.Contains("Distance", StringComparison.OrdinalIgnoreCase) != true) max = Math.Max(max ?? 0, t);
                }
            }
            if (e.TryGetProperty("Children", out var c) && c.ValueKind == JsonValueKind.Array) foreach (var x in c.EnumerateArray()) Visit(x, depth + 1);
        }
        Visit(root, 0);
        return package ?? max;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_thread.IsAlive) await Task.Run(() => _thread.Join(3000));
        _http.Dispose();
        _wake2.Dispose();
    }

    /// <summary>Adds up real adapters that have a gateway. Virtual switches repeat the same traffic and would double it.</summary>
    private sealed class NetworkRates
    {
        private List<NetworkInterface> _nics = [];
        private long _refreshAt, _lastAt, _down, _up;

        public (double Down, double Up)? Read()
        {
            var now = Environment.TickCount64;
            try
            {
                var changed = false;
                var before = string.Join('|', _nics.Select(n => n.Id));
                if (now >= _refreshAt)
                {
                    _nics = [.. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                        && n.GetIPProperties().GatewayAddresses.Count > 0)];
                    _refreshAt = now + 20_000;
                    changed = before != string.Join('|', _nics.Select(n => n.Id));
                }
                if (_nics.Count == 0) return null;
                long d = 0, u = 0;
                foreach (var n in _nics) { var s = n.GetIPStatistics(); d += s.BytesReceived; u += s.BytesSent; }
                var dt = (now - _lastAt) / 1000.0;
                // A changed adapter set makes the totals jump; skip that one interval instead of drawing a fake spike.
                (double, double)? r = _lastAt == 0 || dt <= 0 || changed || d < _down || u < _up ? null : (Math.Max(0, (d - _down) / dt), Math.Max(0, (u - _up) / dt));
                (_down, _up, _lastAt) = (d, u, now);
                return r;
            }
            catch (NetworkInformationException) { _refreshAt = 0; return null; }
        }
    }
}

internal static class EngineTotals
{
    internal readonly struct Lookup(Dictionary<int, double> d)
    {
        // Hash of the engine part of the name; collisions among a few dozen engines are not a practical concern.
        public void Add(ReadOnlySpan<char> key, double v) { var h = string.GetHashCode(key); d[h] = d.GetValueOrDefault(h) + v; }
    }
    public static Lookup GetAlternateLookupSafe(this Dictionary<int, double> d) => new(d);
}
