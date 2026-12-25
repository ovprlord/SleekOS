namespace SleekHub.Core.Games;

/// <summary>How long a game has been played, in time the PC was awake: a game left open while the PC sleeps is not being played.</summary>
/// <param name="Before">What had passed when the clock was started.</param>
/// <param name="AwakeAtStart">How long the PC had been awake then.</param>
public sealed record PlayClock(TimeSpan Before, TimeSpan AwakeAtStart)
{
    public TimeSpan At(TimeSpan awakeNow) => Before + (awakeNow > AwakeAtStart ? awakeNow - AwakeAtStart : TimeSpan.Zero);
}
