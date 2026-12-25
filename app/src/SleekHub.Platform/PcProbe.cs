using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SleekHub.Core;
using SleekHub.Core.Monitoring;

namespace SleekHub.Platform;

/// <summary>Measures over a few seconds what each program really does.</summary>
public static class PcProbe
{
    public static async Task<SlowInput> SlowAsync(HardwareMonitor mon, IReadOnlySet<int> gamePids, string systemDrive, IProgress<double>? progress, CancellationToken ct)
    {
        using var close = mon.WatchClosely();
        using var need = mon.NeedProcesses();
        var a = ProcessList.Read().ToDictionary(p => p.Pid);
        var at = Stopwatch.GetTimestamp();
        var snaps = new List<MetricsSnapshot>();
        var gpu = new List<IReadOnlyList<ProcessSample>>();
        DateTime? last = null;
        const int rounds = 12;
        for (var i = 0; i < rounds; i++)
        {
            await Task.Delay(500, ct);
            progress?.Report(100.0 * (i + 1) / rounds);
            if (mon.Latest is { } m && m.TimeUtc != last) { last = m.TimeUtc; snaps.Add(m); gpu.Add(mon.Processes); }
        }
        // The first readings still contain what opening this page did.
        if (snaps.Count > 3) { snaps.RemoveAt(0); gpu.RemoveAt(0); }
        var b = ProcessList.Read();
        var secs = Stopwatch.GetElapsedTime(at).TotalSeconds;
        double? Avg(Func<MetricsSnapshot, double?> f) => snaps.Select(f).OfType<double>().ToList() is { Count: > 0 } l ? l.Average() : null;
        var gpuOf = gpu.SelectMany(g => g).Where(p => p.GpuPercent is > 0).GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.Sum(p => p.GpuPercent!.Value) / Math.Max(1, gpu.Count));
        var programs = b.Where(p => p.Pid != Environment.ProcessId).Select(p => (P: p, Old: a.TryGetValue(p.Pid, out var o) && o.CreateTime == p.CreateTime ? o : (RawProcess?)null))
            .GroupBy(x => x.P.Name, StringComparer.OrdinalIgnoreCase).Select(g => new ProgramLoad(g.Key,
                g.Sum(x => x.Old is { } o ? 100.0 * (x.P.CpuTicks - o.CpuTicks) / 1e7 / secs / Environment.ProcessorCount : 0), g.Sum(x => (double)x.P.Memory),
                g.Sum(x => x.Old is { } o ? Math.Max(0, x.P.IoBytes - o.IoBytes) / secs : 0), g.Sum(x => gpuOf.GetValueOrDefault(x.P.Pid)), g.Any(x => gamePids.Contains(x.P.Pid)))).ToList();
        // Real names are only looked up for the few that can end up in an answer.
        var top = programs.OrderByDescending(p => p.CpuPercent).Take(6).Concat(programs.OrderByDescending(p => p.MemoryBytes).Take(6)).Concat(programs.OrderByDescending(p => p.IoBytesPerSec).Take(4)).Concat(programs.OrderByDescending(p => p.GpuPercent).Take(3)).Distinct().ToList();
        var pids = b.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Pid, StringComparer.OrdinalIgnoreCase);
        var named = top.Select(p => p with { Name = Friendly(p.Name, pids[p.Name]) }).ToList();
        long free = 0, total = 0;
        try { var d = new DriveInfo(systemDrive); (free, total) = (d.AvailableFreeSpace, d.TotalSize); } catch (Exception e) when (SafeIo.IsExpected(e)) { }
        var saver = false;
        try { saver = Power.Plans().Any(p => p.Active && p.Id == new Guid("a1841308-3541-4fab-bc81-f71556f20b4a")); } catch (System.ComponentModel.Win32Exception) { }
        return new SlowInput
        {
            Cpu = Avg(s => s.CpuPercent), Ram = Avg(s => s.RamPercent), Disk = Avg(s => s.DiskPercent), Gpu = Avg(s => s.GpuPercent), CpuTemp = Avg(s => s.CpuTemp), GpuTemp = Avg(s => s.GpuTemp),
            Programs = named, SystemDriveFree = free, SystemDriveTotal = total, Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64), PowerSaver = saver,
        };
    }

    private static readonly Dictionary<string, string> Windows = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng.exe"] = "Windows Security's virus scan", ["TiWorker.exe"] = "Windows Update", ["TrustedInstaller.exe"] = "Windows Update", ["MoUsoCoreWorker.exe"] = "Windows Update", ["SearchIndexer.exe"] = "Windows Search", ["SearchProtocolHost.exe"] = "Windows Search",
        ["System"] = "Windows itself", ["svchost.exe"] = "Windows services", ["dwm.exe"] = "The Windows desktop", ["explorer.exe"] = "File Explorer", ["Memory Compression"] = "Windows' memory compression", ["CompatTelRunner.exe"] = "Windows' compatibility check", ["Registry"] = "Windows itself",
    };
    public static string Friendly(string exe, int pid)
    {
        if (Windows.TryGetValue(exe, out var known)) return known;
        try
        {
            if (ProcessList.ImagePath(pid) is { } path && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 1 and < 60 } d && !string.IsNullOrWhiteSpace(d)) return d.Trim();
        }
        catch (Exception e) when (SafeIo.IsExpected(e)) { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    /// <summary>What an idle PC is busy with: ten quiet seconds, SleekHub itself left out.</summary>
    public static async Task<(double Memory, double Cpu, int Processes)> IdleAsync(HardwareMonitor mon, IProgress<double>? progress, CancellationToken ct)
    {
        var a = ProcessList.Read().ToDictionary(p => p.Pid);
        var at = Stopwatch.GetTimestamp();
        for (var i = 0; i < 20; i++) { await Task.Delay(500, ct); progress?.Report(5 * (i + 1)); }
        var b = ProcessList.Read();
        var secs = Stopwatch.GetElapsedTime(at).TotalSeconds;
        var cpu = b.Where(p => p.Pid != Environment.ProcessId).Sum(p => a.TryGetValue(p.Pid, out var o) && o.CreateTime == p.CreateTime ? p.CpuTicks - o.CpuTicks : 0) / 1e7 / secs / Environment.ProcessorCount * 100;
        using var me = Process.GetCurrentProcess();
        return (Math.Max(0, (double)(mon.Latest?.RamUsed ?? 0) - me.PrivateMemorySize64), cpu, b.Count - 1);
    }

    // ---------- network ----------

    /// <summary>The router this PC goes out through, and whether that is over Wi-Fi.</summary>
    public static (IPAddress? Router, bool Wifi) Router()
    {
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)))
                if (n.GetIPProperties().GatewayAddresses.Select(g => g.Address).FirstOrDefault(g => g.AddressFamily == AddressFamily.InterNetwork && !g.Equals(IPAddress.Any)) is { } g) return (g, n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
        }
        catch (NetworkInformationException) { }
        return (null, false);
    }

    /// <returns>Milliseconds, or null when nothing came back within a second.</returns>
    public static async Task<double?> PingAsync(IPAddress to, CancellationToken ct)
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(to, TimeSpan.FromSeconds(1), cancellationToken: ct);
            return r.Status == IPStatus.Success ? r.RoundtripTime : null;
        }
        catch (Exception e) when (e is PingException or SocketException) { return null; }
    }
}
