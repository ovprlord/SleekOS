using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SleekHub.App.ViewModels;
using SleekHub.Core.Input;
using SleekHub.Platform;

namespace SleekHub.App.Services;

/// <summary>For a page that reads the controller itself. Moving around with it pauses while the page is open.</summary>
public interface IUsesController;

/// <summary>
/// Moves around SleekHub with a controller. It only looks at the controller while SleekHub is the window in front, so a game never shares its
/// input with SleekHub and nothing runs in the background.
/// </summary>
public sealed class ControllerInput
{
    private readonly MainWindow _w;
    private readonly ShellViewModel _shell;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Input);
    private readonly PadKeys _keys = new();
    private int? _pad;
    private bool _looking;

    public ControllerInput(MainWindow w, ShellViewModel shell)
    {
        (_w, _shell) = (w, shell);
        _timer.Tick += (_, _) => Tick();
        w.Activated += (_, _) => Start();
        w.Deactivated += (_, _) => _timer.Stop();
        shell.S.Settings.Changed += () => w.Dispatcher.InvokeAsync(() => { if (w.IsActive) Start(); });
        if (w.IsActive) Start();
    }

    private void Start()
    {
        _timer.Stop();
        if (!_shell.S.Settings.Current.UseController) { _pad = null; _shell.HasPad = false; return; }
        _keys.Reset();
        _timer.Interval = TimeSpan.FromMilliseconds(200);
        _timer.Start();
    }

    private async void Tick()
    {
        if (_pad is not { } pad)
        {
            // Asking Windows about controllers that are not there takes a moment, so that happens rarely and off the UI thread.
            _timer.Interval = TimeSpan.FromSeconds(3);
            if (_looking) return;
            _looking = true;
            _pad = await Task.Run(Controller.Find);
            _looking = false;
            _shell.HasPad = _pad is not null;
            if (_pad is null) return;
            _keys.Reset();
            _timer.Interval = TimeSpan.FromMilliseconds(33);
            // Said once, not at every start.
            if (_shell.S.Settings.Current.ControllerTold || _shell.Big is not null) return;
            _shell.Toasts.Show("Controller ready", "Press the menu button for the full-screen view.");
            _shell.S.Settings.Update(x => x.ControllerTold = true);
            return;
        }
        if (Controller.Read(pad) is not { } state) { _pad = null; _shell.HasPad = false; return; }
        if (_timer.Interval.TotalMilliseconds != 33) _timer.Interval = TimeSpan.FromMilliseconds(33);
        // A page that tests the controller needs every button for itself.
        if (_shell is { Page: IUsesController, Dialogs.Current: null, Big: null }) { _keys.Reset(); return; }
        foreach (var k in _keys.Read(state, Environment.TickCount64)) Press(k);
        if (PadKeys.Scroll(state) is not 0 and var by && (Scroller(Focused) ?? Biggest(_w.InputArea)) is { } s) s.ScrollToVerticalOffset(s.VerticalOffset - by * 34);
    }

    private static DependencyObject? Focused => Keyboard.FocusedElement as DependencyObject;

    private void Press(PadKey k)
    {
        // An open list or menu belongs to the keyboard, wherever it is.
        var open = Focused is ComboBoxItem or MenuItem || Focused is ComboBox { IsDropDownOpen: true };
        if (_shell.Dialogs.Current is null && _shell.Big is { } big && !open) { big.Pad = true; big.Press(k); return; }
        switch (k)
        {
            case PadKey.Up or PadKey.Down or PadKey.Left or PadKey.Right:
                if (open) Send(k switch { PadKey.Up => Key.Up, PadKey.Down => Key.Down, PadKey.Left => Key.Left, _ => Key.Right }); else Move(k);
                break;
            case PadKey.Accept: if (open) Send(Key.Enter); else Activate(Focused); break;
            case PadKey.Back when open: Send(Key.Escape); break;
            case PadKey.Back when _shell.Dialogs.Current is { } d: d.CancelCommand.Execute(null); break;
            case PadKey.Back: _shell.GoBack(); break;
            case PadKey.PreviousTab or PadKey.NextTab when _shell.Dialogs.Current is null: _shell.StepSection(k == PadKey.NextTab ? 1 : -1); break;
            case PadKey.Menu when _shell.Dialogs.Current is null: _shell.OpenBig(); break;
        }
    }

    /// <summary>As if the key was pressed. For lists and menus, which know best what their keys do.</summary>
    private void Send(Key key)
    {
        if (PresentationSource.FromVisual(Keyboard.FocusedElement as Visual ?? _w) is not { } src) return;
        foreach (var e in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
        {
            var a = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, key) { RoutedEvent = e };
            InputManager.Current.ProcessInput(a);
            if (a.Handled) break;
        }
    }

    // ---------- moving to the nearest thing in a direction ----------

    private void Move(PadKey dir, bool again = true)
    {
        var area = _w.InputArea;
        var from = Focused as FrameworkElement;
        if (from is null || !from.IsVisible || !from.IsDescendantOf(area) || from == area) { if (First(area) is { } f) Focus(f); return; }
        if (from is Slider && dir is PadKey.Left or PadKey.Right) { Send(dir == PadKey.Left ? Key.Left : Key.Right); return; }
        var all = Targets(area);
        var at = Box(from, area);
        var seen = Scroller(from) is { } s0 ? Box(s0, area) : new Rect(area.RenderSize);
        FrameworkElement? best = null;
        var least = double.MaxValue;
        foreach (var t in all)
        {
            var b = Box(t, area);
            if (t == from || b.IsEmpty || at.Contains(b) || b.Contains(at)) continue;
            var (ahead, aside) = dir switch
            {
                PadKey.Right => (b.Left - at.Right, Gap(at.Top, at.Bottom, b.Top, b.Bottom)),
                PadKey.Left => (at.Left - b.Right, Gap(at.Top, at.Bottom, b.Top, b.Bottom)),
                PadKey.Down => (b.Top - at.Bottom, Gap(at.Left, at.Right, b.Left, b.Right)),
                _ => (at.Top - b.Bottom, Gap(at.Left, at.Right, b.Left, b.Right)),
            };
            if (ahead < -4) continue;
            // Sideways never goes to something scrolled out of sight.
            if (dir is PadKey.Left or PadKey.Right && (b.Bottom < seen.Top || b.Top > seen.Bottom)) continue;
            var middle = dir is PadKey.Left or PadKey.Right ? Math.Abs(b.Top + b.Height / 2 - at.Top - at.Height / 2) : Math.Abs(b.Left - at.Left);
            var cost = Math.Max(0, ahead) + aside * 3 + middle * 0.2;
            if (cost < least) (least, best) = (cost, t);
        }
        // A long list only makes the rows on screen, so scroll and look once more before leaving it.
        if (dir is PadKey.Up or PadKey.Down && again && Scroller(from) is { } s && (best is null || !best.IsDescendantOf(s)))
        {
            var to = Math.Clamp(s.VerticalOffset + (dir == PadKey.Down ? 1 : -1) * Math.Max(80, at.Height), 0, s.ScrollableHeight);
            if (Math.Abs(to - s.VerticalOffset) > 1) { s.ScrollToVerticalOffset(to); s.Dispatcher.InvokeAsync(() => Move(dir, false), DispatcherPriority.Loaded); return; }
        }
        if (best is not null) Focus(best);
    }

    private void Focus(FrameworkElement e)
    {
        Send(Key.F24); // Windows only draws the focus ring after a key press. This one means nothing to anything.
        e.Focus();
        e.BringIntoView();
    }

    private static double Gap(double a1, double a2, double b1, double b2) => Math.Max(0, Math.Max(b1 - a2, a1 - b2));
    private static Rect Box(FrameworkElement e, Visual area)
    {
        try { return e.TransformToAncestor(area).TransformBounds(new Rect(e.RenderSize)); }
        catch (InvalidOperationException) { return Rect.Empty; }
    }

    private static FrameworkElement? First(FrameworkElement area)
    {
        var all = Targets(area).Select(t => (T: t, B: Box(t, area))).Where(x => !x.B.IsEmpty && x.B.Top >= 0 && x.B.Bottom <= area.ActualHeight).ToList();
        // The page, not the sidebar.
        return all.Where(x => x.T is not RadioButton { GroupName: "Nav" } && x.B.Left > 240).Concat(all).Select(x => x.T).FirstOrDefault();
    }

    private static List<FrameworkElement> Targets(DependencyObject area)
    {
        var l = new List<FrameworkElement>();
        void Look(DependencyObject x)
        {
            if (x is UIElement { IsVisible: false } or UIElement { IsEnabled: false }) return;
            if (x is Control { Focusable: true, IsTabStop: true } c and (ButtonBase or TextBoxBase or ComboBox or Slider or PasswordBox) && c is not RepeatButton) l.Add(c);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(x); i++) Look(VisualTreeHelper.GetChild(x, i));
        }
        Look(area);
        return l;
    }

    private static void Activate(DependencyObject? o)
    {
        switch (o)
        {
            case ComboBox c: c.IsDropDownOpen = true; break;
            case RadioButton r: r.IsChecked = true; Run(r); break;
            case ToggleButton t: t.IsChecked = t.IsChecked != true; Run(t); break;
            case Button b when b.IsEnabled: ((IInvokeProvider)new ButtonAutomationPeer(b)).Invoke(); break;
        }
        static void Run(ButtonBase b) { if (b.Command is { } c && c.CanExecute(b.CommandParameter)) c.Execute(b.CommandParameter); }
    }

    private static ScrollViewer? Scroller(DependencyObject? o)
    {
        for (; o is Visual; o = VisualTreeHelper.GetParent(o)) if (o is ScrollViewer { ScrollableHeight: > 0 } s) return s;
        return null;
    }
    private static ScrollViewer? Biggest(DependencyObject o)
    {
        ScrollViewer? best = null;
        void Look(DependencyObject x)
        {
            if (x is UIElement { IsVisible: false }) return;
            if (x is ScrollViewer { ScrollableHeight: > 0 } s && s.ActualWidth * s.ActualHeight > (best?.ActualWidth * best?.ActualHeight ?? 0)) best = s;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(x); i++) Look(VisualTreeHelper.GetChild(x, i));
        }
        Look(o);
        return best;
    }
}
