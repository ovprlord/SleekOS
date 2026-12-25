using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SleekHub.Core.Input;
using SleekHub.Platform;

namespace SleekHub.App.Controls;

/// <param name="Rate">Reports a second right now. Null while the mouse rests.</param>
public sealed record MouseNews(bool Inside, IReadOnlySet<int> Held, IReadOnlySet<int> Tried, int WheelUp, int WheelDown, double? Rate, double? Best, int Clicks, int Suspicious, double? ShortestMs);

/// <summary>Reads the mouse report by report, only while the pointer is over this area. Outside it, Windows sends SleekHub no reports at all.</summary>
public sealed class MouseView : FrameworkElement
{
    private readonly RateMeter _rate = new();
    private readonly ClickWatch _clicks = new();
    private readonly HashSet<int> _held = [], _tried = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _up, _down;
    private double _wheel;
    private nint _mouse;
    private HwndSource? _window;

    public MouseView()
    {
        System.Windows.Automation.AutomationProperties.SetName(this, "Mouse test");
        MouseEnter += (_, _) => Start();
        // While a button is held the mouse stays with this area, so letting go outside is still seen.
        MouseLeave += (_, _) => { if (!IsMouseCaptured) Stop(); };
        MouseDown += (_, e) => { CaptureMouse(); e.Handled = true; };
        MouseUp += (_, e) => { if (Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released && Mouse.MiddleButton == MouseButtonState.Released) ReleaseMouseCapture(); e.Handled = true; };
        LostMouseCapture += (_, _) => { if (!IsMouseOver) Stop(); };
        MouseWheel += (_, e) => e.Handled = true;
        Unloaded += (_, _) => Stop();
        _timer.Tick += (_, _) => { _rate.Pause(_clock.Elapsed.TotalSeconds); Tell(); };
    }
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);

    public void Reset() { _rate.Reset(); _clicks.Reset(); _held.Clear(); _tried.Clear(); (_up, _down, _wheel) = (0, 0, 0); Tell(); }

    private void Start()
    {
        if (_window is not null || PresentationSource.FromVisual(this) is not HwndSource w || !RawMouse.Start(w.Handle)) return;
        _window = w;
        w.AddHook(Hook);
        _timer.Start();
        Tell();
    }
    private void Stop()
    {
        if (_window is not { } w) return;
        _window = null;
        RawMouse.Stop();
        w.RemoveHook(Hook);
        _timer.Stop();
        _held.Clear();
        _rate.Pause(double.MaxValue);
        Tell();
    }

    private nint Hook(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg != RawMouse.Message || RawMouse.Read(l) is not { } r) return 0;
        var now = _clock.Elapsed.TotalSeconds;
        if (r.Device != _mouse) { _mouse = r.Device; _rate.Reset(); }
        if (r.Moved) _rate.Add(now);
        for (var b = 0; b < 5; b++)
        {
            if ((r.Buttons & 1 << b * 2) != 0) { _held.Add(b); _tried.Add(b); _clicks.Down(b, now * 1000); }
            if ((r.Buttons & 2 << b * 2) != 0) { _held.Remove(b); _clicks.Up(b, now * 1000); }
        }
        if ((r.Buttons & 0x400) != 0)
        {
            // 120 is one notch. Smooth wheels send parts of it.
            if (_wheel * r.Wheel < 0) _wheel = 0;
            _wheel += r.Wheel / 120.0;
            for (; _wheel >= 1; _wheel--) _up++;
            for (; _wheel <= -1; _wheel++) _down++;
        }
        return 0;
    }
    private void Tell() => (DataContext as IGearNews)?.Mouse(new(_window is not null, new HashSet<int>(_held), new HashSet<int>(_tried), _up, _down, _rate.Now, _rate.Best, _clicks.Clicks, _clicks.Suspicious, _clicks.ShortestMs));

    protected override void OnRender(DrawingContext d) => d.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
}

/// <summary>Lets a button start a test area over.</summary>
public static class GearReset
{
    public static readonly DependencyProperty OfProperty = DependencyProperty.RegisterAttached("Of", typeof(FrameworkElement), typeof(GearReset), new PropertyMetadata(null, (o, _) =>
    {
        if (o is not System.Windows.Controls.Button b) return;
        b.Click -= Click;
        b.Click += Click;
    }));
    public static FrameworkElement? GetOf(DependencyObject o) => (FrameworkElement?)o.GetValue(OfProperty);
    public static void SetOf(DependencyObject o, FrameworkElement? v) => o.SetValue(OfProperty, v);
    private static void Click(object s, RoutedEventArgs e) { switch (GetOf((DependencyObject)s)) { case KeyboardView k: k.Reset(); break; case MouseView m: m.Reset(); break; } }
}
