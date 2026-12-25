namespace SleekHub.Core.Input;

/// <summary>What a controller asks for, whichever button or stick it came from.</summary>
public enum PadKey { Up, Down, Left, Right, Accept, Back, Details, Favorite, PreviousTab, NextTab, PageBack, PageForward, Menu }

/// <summary>One reading, in the layout Windows uses for Xbox controllers.</summary>
public readonly record struct PadState(ushort Buttons, byte LeftTrigger, byte RightTrigger, short LeftX, short LeftY, short RightY, short RightX = 0);

/// <summary>Turns readings into presses: a stick counts as an arrow, and holding a direction repeats it.</summary>
public sealed class PadKeys
{
    private const int DeadZone = 16000, FirstRepeatMs = 420, RepeatMs = 110;
    private static readonly (ushort Bit, PadKey Key)[] Map =
    [
        (0x0001, PadKey.Up), (0x0002, PadKey.Down), (0x0004, PadKey.Left), (0x0008, PadKey.Right), (0x0010, PadKey.Menu), (0x0100, PadKey.PreviousTab), (0x0200, PadKey.NextTab),
        (0x1000, PadKey.Accept), (0x2000, PadKey.Back), (0x4000, PadKey.Favorite), (0x8000, PadKey.Details),
    ];
    private HashSet<PadKey> _held = [];
    private bool _wait = true;
    private long _next;

    /// <summary>Ignores everything until all buttons are let go. The press that closed a game must not start another one.</summary>
    public void Reset() { _wait = true; _held = []; }

    public IReadOnlyList<PadKey> Read(PadState s, long ms)
    {
        var now = new HashSet<PadKey>();
        foreach (var (bit, key) in Map) if ((s.Buttons & bit) != 0) now.Add(key);
        if (s.LeftTrigger > 100) now.Add(PadKey.PageBack);
        if (s.RightTrigger > 100) now.Add(PadKey.PageForward);
        // Only the stronger axis counts, so a slightly crooked push does not move two ways.
        if (Math.Max(Math.Abs((int)s.LeftX), Math.Abs((int)s.LeftY)) > DeadZone)
            now.Add(Math.Abs((int)s.LeftX) > Math.Abs((int)s.LeftY) ? s.LeftX > 0 ? PadKey.Right : PadKey.Left : s.LeftY > 0 ? PadKey.Up : PadKey.Down);
        if (_wait) { if (now.Count > 0) return []; _wait = false; }

        var fresh = now.Where(k => !_held.Contains(k)).ToList();
        var moving = now.Where(k => k <= PadKey.Right).ToList();
        if (fresh.Exists(k => k <= PadKey.Right)) _next = ms + FirstRepeatMs;
        else if (moving.Count > 0 && ms >= _next) { fresh.AddRange(moving); _next = ms + RepeatMs; }
        _held = now;
        return fresh;
    }

    /// <summary>How fast the right stick asks to scroll, from -1 (down) to 1 (up).</summary>
    public static double Scroll(PadState s) => Math.Abs((int)s.RightY) < 9000 ? 0 : s.RightY / 32768.0;
}
