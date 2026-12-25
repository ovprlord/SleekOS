using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace SleekHub.App.Controls;

/// <summary>What a test area found out, for the page around it. Nothing is written down anywhere.</summary>
public interface IGearNews
{
    void Keys(int held, int most, int tried, string? others);
    void KeyboardInUse(bool on);
    void Mouse(MouseNews n);
}

/// <summary>
/// A keyboard that lights up with the real one. It looks at keys only while it has the focus itself, by their place on the keyboard rather than their letter,
/// and keeps nothing but which places were pressed.
/// </summary>
public sealed partial class KeyboardView : FrameworkElement
{
    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")] private static partial uint MapVirtualKey(uint code, uint type);

    // Scan code, width, label. 0 is a gap. 0x100 on top marks the second key of a pair, such as right Ctrl.
    private static readonly (int Code, double W, string? Label)[][] Rows =
    [
        [(1, 1, "Esc"), (0, 1, null), (0x3B, 1, "F1"), (0x3C, 1, "F2"), (0x3D, 1, "F3"), (0x3E, 1, "F4"), (0, .5, null), (0x3F, 1, "F5"), (0x40, 1, "F6"), (0x41, 1, "F7"), (0x42, 1, "F8"), (0, .5, null), (0x43, 1, "F9"), (0x44, 1, "F10"), (0x57, 1, "F11"), (0x58, 1, "F12"),
            (0, .25, null), (0x137, 1, "Prt"), (0x46, 1, "Scr"), (0x45, 1, "Pause")],
        [(0x29, 1, null), (2, 1, null), (3, 1, null), (4, 1, null), (5, 1, null), (6, 1, null), (7, 1, null), (8, 1, null), (9, 1, null), (10, 1, null), (11, 1, null), (12, 1, null), (13, 1, null), (14, 2, "Backspace"),
            (0, .25, null), (0x152, 1, "Ins"), (0x147, 1, "Home"), (0x149, 1, "PgUp"), (0, .25, null), (0x145, 1, "Num"), (0x135, 1, "/"), (0x37, 1, "*"), (0x4A, 1, "-")],
        [(15, 1.5, "Tab"), (16, 1, null), (17, 1, null), (18, 1, null), (19, 1, null), (20, 1, null), (21, 1, null), (22, 1, null), (23, 1, null), (24, 1, null), (25, 1, null), (26, 1, null), (27, 1, null), (43, 1.5, null),
            (0, .25, null), (0x153, 1, "Del"), (0x14F, 1, "End"), (0x151, 1, "PgDn"), (0, .25, null), (0x47, 1, "7"), (0x48, 1, "8"), (0x49, 1, "9"), (0x4E, 1, "+")],
        [(58, 1.75, "Caps"), (30, 1, null), (31, 1, null), (32, 1, null), (33, 1, null), (34, 1, null), (35, 1, null), (36, 1, null), (37, 1, null), (38, 1, null), (39, 1, null), (40, 1, null), (28, 2.25, "Enter"),
            (0, 3.5, null), (0x4B, 1, "4"), (0x4C, 1, "5"), (0x4D, 1, "6")],
        [(42, 2.25, "Shift"), (44, 1, null), (45, 1, null), (46, 1, null), (47, 1, null), (48, 1, null), (49, 1, null), (50, 1, null), (51, 1, null), (52, 1, null), (53, 1, null), (54, 2.75, "Shift"),
            (0, 1.25, null), (0x148, 1, "↑"), (0, 1.25, null), (0x4F, 1, "1"), (0x50, 1, "2"), (0x51, 1, "3"), (0x11C, 1, "Enter")],
        [(29, 1.25, "Ctrl"), (0x15B, 1.25, "Win"), (56, 1.25, "Alt"), (57, 6.25, "Space"), (0x138, 1.25, "Alt"), (0x15C, 1.25, "Win"), (0x15D, 1.25, "Menu"), (0x11D, 1.25, "Ctrl"),
            (0, .25, null), (0x14B, 1, "←"), (0x150, 1, "↓"), (0x14D, 1, "→"), (0, .25, null), (0x52, 2, "0"), (0x53, 1, ".")],
    ];
    private const double Units = 22.5, TopGap = .25;
    private static readonly HashSet<int> Known = [.. Rows.SelectMany(r => r).Select(k => k.Code), 0x56];

    private readonly Dictionary<int, int> _held = []; // place, and when it went down
    private readonly HashSet<int> _tried = [];
    private readonly SortedSet<string> _others = [];
    private int _most, _escape;
    private bool _iso, _on;

    public KeyboardView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        GotKeyboardFocus += (_, _) => Listen(true);
        LostKeyboardFocus += (_, _) => Listen(false);
        Unloaded += (_, _) => Listen(false);
        MouseLeftButtonDown += (_, e) => { Focus(); e.Handled = true; };
        System.Windows.Automation.AutomationProperties.SetName(this, "Keyboard test");
    }
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);

    public void Reset() { _tried.Clear(); _others.Clear(); _held.Clear(); _most = 0; Tell(); InvalidateVisual(); }

    private void Listen(bool on)
    {
        if (on == _on) return;
        _on = on;
        // The earliest place a window's messages can be seen, so shortcuts and buttons do not react to the test.
        if (on) ComponentDispatcher.ThreadFilterMessage += OnMessage; else ComponentDispatcher.ThreadFilterMessage -= OnMessage;
        _held.Clear();
        Tell();
        (DataContext as IGearNews)?.KeyboardInUse(on);
        InvalidateVisual();
    }

    private void OnMessage(ref MSG m, ref bool handled)
    {
        if (handled || m.message is not (0x100 or 0x101 or 0x104 or 0x105)) return;
        var down = m.message is 0x100 or 0x104;
        var l = (long)m.lParam;
        var code = (int)(l >> 16 & 0xFF);
        // On-screen keyboards and key remappers may leave the place out, so it is looked up from the key they name. 0xE1 is Pause.
        if (code == 0 && MapVirtualKey((uint)m.wParam, 4) is > 0 and var place) { code = place >> 8 is 0xE1 ? 0x45 : (int)(place & 0xFF); if (place >> 8 is 0xE0) l |= 1 << 24; }
        // Windows marks the right shift key in both ways.
        if ((l >> 24 & 1) != 0 && code != 0x36) code |= 0x100;
        // Closing the window and its menu keep working.
        if ((int)m.wParam is 0x73 or 0x20 && m.message is 0x104 or 0x105 && (_held.ContainsKey(56) || _held.ContainsKey(0x138))) return;
        handled = true;
        if (down && (l >> 30 & 1) != 0) return; // held, not pressed again
        if (code == 0) return;
        if (!Known.Contains(code)) { _others.Add(NameOf((int)m.wParam)); Tell(); return; }
        if (code == 0x56) _iso = true;
        if (down)
        {
            // AltGr arrives as Ctrl and Alt in the same instant, though only one key went down.
            if (code == 0x138 && _held.TryGetValue(29, out var at) && at == m.time) _held.Remove(29);
            _held[code] = m.time;
            _most = Math.Max(_most, _held.Count);
        }
        else _held.Remove(code);
        _tried.Add(code); // Print Screen only tells when it is let go
        Tell();
        InvalidateVisual();
        if (code != 1 || !down) return;
        if (_escape != 0 && unchecked(m.time - _escape) < 600) { _escape = 0; MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); }
        else _escape = m.time;
    }
    private static string NameOf(int vk) => vk switch
    {
        0xAD => "Mute", 0xAE => "Volume down", 0xAF => "Volume up", 0xB0 => "Next track", 0xB1 => "Previous track", 0xB2 => "Stop", 0xB3 => "Play", _ => KeyInterop.KeyFromVirtualKey(vk) is var k and not Key.None ? k.ToString() : $"Key {vk}",
    };
    private void Tell() => (DataContext as IGearNews)?.Keys(_held.Count, _most, _tried.Count, _others.Count == 0 ? null : string.Join(", ", _others));

    protected override Size MeasureOverride(Size room)
    {
        var w = double.IsInfinity(room.Width) ? 900 : room.Width;
        return new(w, w / Units * (Rows.Length + TopGap));
    }
    protected override void OnRender(DrawingContext d)
    {
        Brush B(string k) => (Brush)FindResource(k);
        var u = ActualWidth / Units;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface((FontFamily)FindResource("Font"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        d.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        for (var r = 0; r < Rows.Length; r++)
        {
            double x = 0, y = (r + (r > 0 ? TopGap : 0)) * u;
            foreach (var (code, width, label) in Rows[r])
            {
                // Keyboards outside America have one more key next to the left shift. It shows up once it is pressed.
                if (code == 42 && _iso) { Key(42, 1.25, "Shift"); Key(0x56, 1, null); } else Key(code, width, label);
                void Key(int c, double w, string? text)
                {
                    var box = new Rect(x * u + 1.5, y + 1.5, Math.Max(1, w * u - 3), u - 3);
                    x += w;
                    if (c == 0) return;
                    var (back, edge, ink) = _held.ContainsKey(c) ? ("AccentStrong", "AccentStrong", "OnAccent") : _tried.Contains(c) ? ("AccentSoft", "Accent", "Text") : ("Raised", "BorderStrong", "Text2");
                    d.DrawRoundedRectangle(B(back), new Pen(B(edge), 1), box, 5, 5);
                    text ??= (MapVirtualKey(MapVirtualKey((uint)c, 1), 2) & 0xFFFF) is > 32 and var ch ? ((char)ch).ToString() : "";
                    var t = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, Math.Clamp(u * (text.Length > 1 ? .27 : .36), 7, 17), B(ink), dpi) { MaxTextWidth = Math.Max(1, box.Width), MaxLineCount = 1, TextAlignment = TextAlignment.Center };
                    d.DrawText(t, new(box.X, box.Y + (box.Height - t.Height) / 2));
                }
            }
        }
    }
}
