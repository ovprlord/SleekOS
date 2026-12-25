namespace SleekHub.Core.Monitoring;

/// <summary>One program over the whole measurement, with all its processes added up.</summary>
public sealed record ProgramLoad(string Name, double CpuPercent, double MemoryBytes, double IoBytesPerSec, double GpuPercent, bool IsGame = false);
public sealed record SlowInput
{
    public double? Cpu { get; init; }
    public double? Ram { get; init; }
    public double? Disk { get; init; }
    public double? Gpu { get; init; }
    public double? CpuTemp { get; init; }
    public double? GpuTemp { get; init; }
    public IReadOnlyList<ProgramLoad> Programs { get; init; } = [];
    public long SystemDriveFree { get; init; }
    public long SystemDriveTotal { get; init; }
    public TimeSpan Uptime { get; init; }
    public bool PowerSaver { get; init; }
}
public enum SlowFix { None, BackgroundApps, Cleanup, PowerPlan, Monitor }
/// <param name="Weight">0 is worth knowing, 1 probably matters, 2 is very likely the reason.</param>
public sealed record SlowReason(string Title, string Text, int Weight, SlowFix Fix);

/// <summary>Turns a few seconds of readings into plain reasons. It only says what the numbers show; when nothing stands out it says that too.</summary>
public static class SlowCheck
{
    public static IReadOnlyList<SlowReason> Explain(SlowInput i)
    {
        var l = new List<SlowReason>();
        ProgramLoad? Top(Func<ProgramLoad, double> by) => i.Programs.OrderByDescending(by).FirstOrDefault(p => by(p) > 0);
        static string Named(ProgramLoad p) => p.IsGame ? $"{p.Name}, the game you are playing," : p.Name;

        if (i.Cpu is >= 80 and var cpu)
        {
            var t = Top(p => p.CpuPercent);
            l.Add(t is { CpuPercent: >= 20 }
                ? new($"{t.Name} is keeping the processor busy", $"The processor is at {cpu:0}%, and {Named(t)} uses {t.CpuPercent:0}% of it.", t.IsGame ? 1 : 2, t.IsGame ? SlowFix.Monitor : SlowFix.BackgroundApps)
                : new("The processor is busy", $"It is at {cpu:0}%, spread over many programs. No single one stands out.", 2, SlowFix.Monitor));
        }
        else if (Top(p => p.IsGame ? 0 : p.CpuPercent) is { CpuPercent: >= 25 } bg)
            l.Add(new($"{bg.Name} is working hard in the background", $"It uses {bg.CpuPercent:0}% of the processor. The rest is still free, so this matters most while a game runs.", 1, SlowFix.BackgroundApps));

        if (i.Ram is >= 85 and var ram)
        {
            var big = i.Programs.OrderByDescending(p => p.MemoryBytes).Take(3).Where(p => p.MemoryBytes > 0).ToList();
            l.Add(new("Memory is almost full", $"{ram:0}% is in use, so Windows has to move things to the disk, which is much slower. Most of it: {string.Join(", ", big.Select(p => $"{p.Name} ({Format.Bytes(p.MemoryBytes)})"))}.", ram >= 92 ? 2 : 1, SlowFix.BackgroundApps));
        }
        if (i.Disk is >= 80 and var disk)
        {
            var t = Top(p => p.IoBytesPerSec);
            l.Add(new(t is { IoBytesPerSec: > 5e6 } ? $"{t.Name} is keeping the disk busy" : "The disk is busy",
                $"It was busy {disk:0}% of the time. {(t is { IoBytesPerSec: > 5e6 } ? $"{t.Name} reads and writes the most, {Format.Rate(t.IoBytesPerSec)}. " : "")}Updates, downloads and virus scans do this, and it usually passes.", 2, SlowFix.Monitor));
        }
        if (i.Gpu is >= 90 and var gpu)
        {
            var t = Top(p => p.GpuPercent);
            l.Add(t is { IsGame: true } ? new("The graphics card is at its limit", $"{t.Name} uses all of it. That is normal in a game. Lower graphics settings are what would make it smoother.", 0, SlowFix.None)
                : new($"{t?.Name ?? "Something"} is keeping the graphics card busy", $"The graphics card is at {gpu:0}% without a game that SleekHub knows of.", 2, SlowFix.Monitor));
        }
        if (Math.Max(i.CpuTemp ?? 0, i.GpuTemp ?? 0) is >= 90 and var hot)
            l.Add(new($"The {((i.CpuTemp ?? 0) >= (i.GpuTemp ?? 0) ? "processor" : "graphics card")} is very hot", $"At {hot:0}° parts slow themselves down to cool off. Check for dust, blocked air and fans that have stopped.", 2, SlowFix.Monitor));
        if (SpaceWatch.IsLow(i.SystemDriveFree, i.SystemDriveTotal))
            l.Add(new("The Windows drive is almost full", $"{Format.Bytes(i.SystemDriveFree)} is left. Windows needs room for updates and for when memory runs out.", 1, SlowFix.Cleanup));
        if (i.PowerSaver) l.Add(new("Windows is saving power", "The power saver plan holds the processor back on purpose.", 2, SlowFix.PowerPlan));
        if (i.Uptime.TotalDays >= 7) l.Add(new($"Windows has been running for {(int)i.Uptime.TotalDays} days", "A restart clears out programs that have grown over time. Choose Restart, since Shut down keeps part of Windows asleep.", l.Count == 0 ? 1 : 0, SlowFix.None));
        return [.. l.OrderByDescending(r => r.Weight)];
    }
}

public sealed record PingStats(int Sent, int Lost, double Average, double Worst, double Jitter)
{
    public double LostPercent => Sent == 0 ? 0 : 100.0 * Lost / Sent;
    /// <param name="ms">One entry per ping, null when no answer came.</param>
    public static PingStats From(IReadOnlyList<double?> ms)
    {
        var ok = ms.OfType<double>().ToList();
        var jitter = ok.Count < 2 ? 0 : ok.Zip(ok.Skip(1), (a, b) => Math.Abs(a - b)).Average();
        return new PingStats(ms.Count, ms.Count - ok.Count, ok.Count == 0 ? 0 : ok.Average(), ok.Count == 0 ? 0 : ok.Max(), jitter);
    }
}

public static class ConnectionCheck
{
    public enum Rating { Good, Fair, Bad }
    /// <param name="router">Null when there is no router to ask, or it does not answer pings, which some never do.</param>
    public static (Rating Rating, string Title, string Text) Judge(PingStats? router, PingStats internet, bool wifi)
    {
        if (router is { Lost: var rl, Sent: var rs } && rl == rs) router = null;
        if (internet.Lost == internet.Sent)
            return router is null ? (Rating.Bad, "No connection", "Neither your router nor the internet answered. Some networks block this kind of test, so if websites open, it does not mean much.")
                : (Rating.Bad, "Your router answers, the internet does not", "The trouble is past your router. Restart it, and if that changes nothing, ask your provider.");
        // Home networks answer in a few milliseconds. When they do not, the internet beyond can only look worse.
        if (router is { } r && (r.LostPercent >= 5 || r.Average >= 20 || r.Jitter >= 15))
            return (Rating.Bad, "The trouble is inside your home", $"Your own router takes {r.Average:0} ms and lost {r.LostPercent:0}% of the pings. " + (wifi ? "Move closer to it, use the 5 GHz network, or plug in a cable." : "Try another cable or port, and restart the router."));
        if (internet.LostPercent >= 5) return (Rating.Bad, "Some of what you send gets lost", $"{internet.LostPercent:0}% never arrived, which feels like rubber-banding and freezes. {(router is null ? "" : "Your home network is fine, so this is your provider or the route beyond. ")}Try again later, and ask your provider if it stays.");
        if (internet.Average >= 100) return (Rating.Bad, "Slow to respond", $"An answer takes {internet.Average:0} ms. Shooters and fighting games will feel late.");
        if (internet.LostPercent > 0 || internet.Jitter >= 15 || internet.Average >= 60) return (Rating.Fair, "Playable, not perfect", $"An answer takes {internet.Average:0} ms and that varies by {internet.Jitter:0} ms. A download on this or another device can cause it." + (wifi ? " A cable would help more than anything else." : ""));
        return (Rating.Good, "Ready for online games", $"An answer takes {internet.Average:0} ms and nothing worth mentioning got lost. If a game still lags, its own server is the likely reason.");
    }
}

/// <summary>A few numbers that background programs change, taken while the PC sits idle.</summary>
public sealed record SpeedMeasure(long Id, DateTime AtUtc, string Note, double MemoryBytes, double CpuPercent, int Processes, int StartupApps, long FreeBytes);
