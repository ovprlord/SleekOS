using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace SleekHub.App.Services;

/// <summary>
/// System-wide shortcuts through RegisterHotKey, the documented way: Windows tells SleekHub about exactly these keys and nothing else is watched.
/// </summary>
public sealed partial class Hotkeys : IDisposable
{
    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint h, int id, uint mods, uint vk);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint h, int id);

    private readonly HwndSource _src = new(new HwndSourceParameters("SleekHub shortcuts") { ParentWindow = -3, Width = 0, Height = 0, WindowStyle = 0 }); // message-only
    private readonly Dictionary<int, (string? Keys, Action Run)> _all = [];

    public Hotkeys() => _src.AddHook((nint _, int msg, nint w, nint _, ref bool handled) =>
    {
        if (msg == 0x0312 && _all.TryGetValue((int)w, out var a)) { handled = true; a.Run(); }
        return 0;
    });

    /// <returns>False when another program already owns the shortcut.</returns>
    public bool Set(int id, string? keys, Action run)
    {
        if (_all.TryGetValue(id, out var old))
        {
            if (old.Keys == keys) return true;
            UnregisterHotKey(_src.Handle, id);
        }
        _all[id] = (keys, run);
        if (Parse(keys) is not var (key, mods)) return true;
        return RegisterHotKey(_src.Handle, id, (uint)mods | 0x4000 /* no repeat */, (uint)KeyInterop.VirtualKeyFromKey(key));
    }

    public static (Key Key, ModifierKeys Mods)? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var p = text.Split('+');
        var mods = ModifierKeys.None;
        foreach (var m in p[..^1]) mods |= m switch { "Ctrl" => ModifierKeys.Control, "Alt" => ModifierKeys.Alt, "Shift" => ModifierKeys.Shift, "Win" => ModifierKeys.Windows, _ => ModifierKeys.None };
        var name = p[^1] is [>= '0' and <= '9'] ? "D" + p[^1] : p[^1];
        return Enum.TryParse<Key>(name, out var k) && Allowed(k, mods) ? (k, mods) : null;
    }

    public static string Text(Key k, ModifierKeys mods)
    {
        var l = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) l.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) l.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) l.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) l.Add("Win");
        l.Add(k is >= Key.D0 and <= Key.D9 ? k.ToString()[1..] : k.ToString());
        return string.Join('+', l);
    }

    /// <summary>Two modifiers, or one with a function key. Anything less would take keys like Ctrl+C away from every other app.</summary>
    public static bool Allowed(Key k, ModifierKeys m)
    {
        var f = k is >= Key.F1 and <= Key.F24;
        if (!f && k is not (>= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or Key.Space or >= Key.NumPad0 and <= Key.NumPad9)) return false;
        if (k == Key.F4 && m == ModifierKeys.Alt) return false;
        return System.Numerics.BitOperations.PopCount((uint)m) >= (f ? 1 : 2);
    }

    public void Dispose() { foreach (var id in _all.Keys) UnregisterHotKey(_src.Handle, id); _src.Dispose(); }
}
