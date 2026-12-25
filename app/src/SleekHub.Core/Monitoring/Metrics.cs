namespace SleekHub.Core.Monitoring;

/// <summary>One sample. Null always means "Windows gave no reading", which the UI shows as unavailable, never as zero.</summary>
public sealed record MetricsSnapshot
{
    public DateTime TimeUtc { get; init; }
    public double? CpuPercent { get; init; }
    public double? GpuPercent { get; init; }
    public ulong RamUsed { get; init; }
    public ulong RamTotal { get; init; }
    public double? RamPercent => RamTotal == 0 ? null : 100.0 * RamUsed / RamTotal;
    public double? CpuTemp { get; init; }
    public double? GpuTemp { get; init; }
    public ulong? GpuMemoryUsed { get; init; }
    public double? DiskPercent { get; init; }
    public double? DiskReadBytes { get; init; }
    public double? DiskWriteBytes { get; init; }
    public double? NetDownBytes { get; init; }
    public double? NetUpBytes { get; init; }
}

public sealed record HardwareInfo(string CpuName, string? GpuName, ulong RamTotal, ulong? GpuMemoryTotal, int LogicalCores);

public sealed record ProcessSample(int Pid, string Name, double CpuPercent, ulong MemoryBytes, double? GpuPercent, int SessionId);

/// <summary>Fixed-size history. Oldest samples fall off the end, so a long session cannot grow memory.</summary>
public sealed class History<T>(int capacity)
{
    private readonly T[] _items = new T[capacity];
    private int _start;
    private readonly Lock _gate = new();
    public int Count { get; private set; }
    public int Capacity => capacity;

    public void Add(T item)
    {
        lock (_gate)
        {
            if (Count < capacity) _items[(_start + Count++) % capacity] = item;
            else { _items[_start] = item; _start = (_start + 1) % capacity; }
        }
    }

    /// <summary>The most recent <paramref name="n"/> items, oldest first.</summary>
    public T[] Last(int n)
    {
        lock (_gate)
        {
            n = Math.Min(n, Count);
            var r = new T[n];
            for (var i = 0; i < n; i++) r[i] = _items[(_start + Count - n + i) % capacity];
            return r;
        }
    }
}
