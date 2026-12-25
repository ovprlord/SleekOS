namespace SleekHub.Core.Input;

/// <summary>Counts how often a mouse reports while it moves. Pauses do not count, so only steady movement gives a number.</summary>
public sealed class RateMeter
{
    private const double Gap = 0.05, Span = 0.5;
    private const int Few = 20;
    private readonly Queue<double> _at = new();
    private double _last = double.NegativeInfinity;

    /// <summary>Reports a second right now, or null while there is too little to go by.</summary>
    public double? Now { get; private set; }
    public double? Best { get; private set; }

    public void Add(double seconds)
    {
        if (seconds - _last > Gap) { _at.Clear(); Now = null; }
        _last = seconds;
        _at.Enqueue(seconds);
        while (seconds - _at.Peek() > Span) _at.Dequeue();
        var took = seconds - _at.Peek();
        // A fifth of a second at least: messages can wait in line and then arrive all at once.
        if (_at.Count < Few || took < 0.2) return;
        Now = (_at.Count - 1) / took;
        if (Best is null || Now > Best) Best = Now;
    }
    public void Pause(double seconds) { if (seconds - _last > Gap) { _at.Clear(); Now = null; } }
    public void Reset() { _at.Clear(); (Now, Best, _last) = (null, null, double.NegativeInfinity); }
}

/// <summary>Finds presses that follow a release faster than a finger can.</summary>
public sealed class ClickWatch
{
    public const int TooFastMs = 40;
    private readonly Dictionary<int, double> _up = [];
    public int Clicks { get; private set; }
    public int Suspicious { get; private set; }
    public double? ShortestMs { get; private set; }

    public void Down(int button, double ms)
    {
        Clicks++;
        if (!_up.Remove(button, out var up) || ms < up) return;
        var gap = ms - up;
        if (ShortestMs is null || gap < ShortestMs) ShortestMs = gap;
        if (gap < TooFastMs) Suspicious++;
    }
    public void Up(int button, double ms) => _up[button] = ms;
    public void Reset() { _up.Clear(); (Clicks, Suspicious, ShortestMs) = (0, 0, null); }
}

/// <summary>Where a stick stands when nobody touches it.</summary>
public static class StickRest
{
    public const double Fine = 8, GamesIgnore = 24;

    /// <returns>Distance from the middle in percent, or null when the stick was moved while measuring.</returns>
    public static double? Drift(IReadOnlyList<(short X, short Y)> samples)
    {
        if (samples.Count == 0) return null;
        double x = samples.Average(s => s.X), y = samples.Average(s => s.Y);
        if (samples.Max(s => Math.Max(Math.Abs(s.X - x), Math.Abs(s.Y - y))) > 3000) return null;
        return Math.Min(100, Math.Sqrt(x * x + y * y) / 32768 * 100);
    }
    public static string Say(double? drift) => drift switch
    {
        null => "Was moved while measuring. Let go and try again.",
        < Fine => $"{drift:0}% off the middle. That is normal.",
        < GamesIgnore => $"{drift:0}% off the middle. Most games ignore this much, but some with a small dead zone may drift.",
        _ => $"{drift:0}% off the middle. Games will likely move by themselves. A bigger dead zone in the game's settings helps.",
    };
}
