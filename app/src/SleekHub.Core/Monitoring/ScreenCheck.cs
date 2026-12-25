namespace SleekHub.Core.Monitoring;

public enum HdrState { Unknown, NotSupported, Off, On }

/// <param name="Hz">Null when Windows does not state it.</param>
/// <param name="BestHz">The highest rate offered for the size in use now.</param>
/// <param name="BestWidth">The size the screen itself asks for, if it says so.</param>
public sealed record ScreenInfo(string Name, bool Main, int Width, int Height, int? Hz, int? BestHz, int? BestWidth, int? BestHeight, int? Scale, HdrState Hdr)
{
    // 59 and 60, or 143 and 144, are the same setting rounded differently.
    public bool Slow => Hz is { } h && BestHz is { } b && b - h > 1;
    public bool Small => BestWidth is { } w && BestHeight is { } h && (long)w * h > (long)Width * Height;
    public string Verdict => (Slow, Small) switch
    {
        (true, true) => $"Runs at {Hz} Hz and could do {BestHz} Hz, and shows less than its full {BestWidth} × {BestHeight}",
        (true, false) => $"Runs at {Hz} Hz and could do {BestHz} Hz",
        (false, true) => $"Shows less than its full {BestWidth} × {BestHeight}",
        _ => Hz is null || BestHz is null ? "Windows does not say how fast this screen can go" : "Runs as fast as it can at this size",
    };
}
