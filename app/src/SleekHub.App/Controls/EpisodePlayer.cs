using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SleekHub.App.Controls;

/// <summary>What the player tells the page: where the video is, and when it reached the end.</summary>
public interface IEpisodeSpot
{
    string Path { get; }
    double StartAt { get; }
    void At(double seconds, double length);
    void Failed();
}

/// <summary>Plays one of the user's own video files and remembers the position. F or F11 fills the screen, Space pauses, arrows skip ten seconds.</summary>
public sealed partial class EpisodePlayer : ContentControl
{
    public static readonly DependencyProperty EpisodeProperty = DependencyProperty.Register(nameof(Episode), typeof(IEpisodeSpot), typeof(EpisodePlayer), new PropertyMetadata(null, (o, e) => ((EpisodePlayer)o).Load(e.NewValue as IEpisodeSpot)));
    public IEpisodeSpot? Episode { get => (IEpisodeSpot?)GetValue(EpisodeProperty); set => SetValue(EpisodeProperty, value); }

    private readonly MediaElement _m = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, ScrubbingEnabled = true, Stretch = Stretch.Uniform, Volume = 0.7 };
    private readonly Button _play = Btn("play", "Play"), _full = Btn("maximize-2", "Full screen (F)");
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0), Text = "0:00" };
    private readonly Bar _seek = new("Position"), _volume = new("Volume") { Width = 90, Part = 0.7 };
    private readonly DockPanel _all;
    private readonly Border _row;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Window? _screen;
    private bool _playing, _open;
    private int _ticks, _tries;
    private double? _resume;
    public double Position => _m.Position.TotalSeconds;

    private static Button Btn(string icon, string name)
    {
        var b = new Button { MinHeight = 38, Width = 42, ToolTip = name };
        b.SetResourceReference(StyleProperty, "B.Ghost");
        Ui.SetIcon(b, icon);
        AutomationProperties.SetName(b, name);
        return b;
    }

    public EpisodePlayer()
    {
        Focusable = false;
        _time.SetResourceReference(StyleProperty, "T.Small");
        var vol = new TextBlock { Text = "Volume", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) };
        vol.SetResourceReference(StyleProperty, "T.Small");
        var bar = new DockPanel();
        foreach (var (e, d) in new (FrameworkElement, Dock)[] { (_play, Dock.Left), (_time, Dock.Left), (_full, Dock.Right), (_volume, Dock.Right), (vol, Dock.Right) }) { DockPanel.SetDock(e, d); bar.Children.Add(e); }
        bar.Children.Add(_seek);
        _row = new Border { Child = bar, Padding = new Thickness(10, 7, 10, 7) };
        _row.SetResourceReference(Border.BackgroundProperty, "Surface");
        DockPanel.SetDock(_row, Dock.Bottom);
        var picture = new Border { Background = Brushes.Black, Child = _m, ClipToBounds = true };
        _all = new DockPanel { Focusable = true, FocusVisualStyle = null, Children = { _row, picture } };
        AutomationProperties.SetName(_all, "Video");
        Content = _all;

        _play.Click += (_, _) => Toggle();
        _full.Click += (_, _) => Full();
        picture.MouseLeftButtonDown += (_, e) => { _all.Focus(); if (e.ClickCount == 2) Full(); else Toggle(); };
        _all.PreviewKeyDown += Keys;
        _seek.Moved += p => { _resume = null; if (Length > 0) Seek(p * Length); };
        _volume.Moved += p => { _m.Volume = p; _volume.Part = p; };
        _m.MediaOpened += (_, _) =>
        {
            _open = true;
            if (Episode is { StartAt: > 5 } e && e.StartAt < Length * 0.9) { (_resume, _tries) = (e.StartAt, 0); Seek(e.StartAt); }
            Show();
        };
        _m.MediaFailed += (_, _) => { _play.IsEnabled = false; Pause(); Episode?.Failed(); };
        _m.MediaEnded += (_, _) => { var l = Length; Pause(); if (l > 0) Episode?.At(l, l); };
        _timer.Tick += (_, _) =>
        {
            // Windows' player can drop a jump that comes while it is still starting. Ask again until it is there.
            if (_resume is { } to) { if (Position >= to - 1 || ++_tries > 20) _resume = null; else _m.Position = TimeSpan.FromSeconds(to); }
            Show();
            if (++_ticks % 20 == 0 && _resume is null) Tell();
        };
        Unloaded += (_, _) => { _screen?.Close(); Close(); };
    }

    private double Length => _m.NaturalDuration.HasTimeSpan ? _m.NaturalDuration.TimeSpan.TotalSeconds : 0;
    private void Tell() { if (_open && _resume is null && Length > 0 && _m.Position.TotalSeconds > 0) Episode?.At(_m.Position.TotalSeconds, Length); }
    private void Load(IEpisodeSpot? e)
    {
        Close();
        if (e is null) return;
        _play.IsEnabled = true;
        _m.Source = new Uri(e.Path);
        Play();
    }
    private void Close()
    {
        Tell();
        Pause();
        (_open, _resume) = (false, null);
        _m.Close(); // lets go of the file
        _m.Source = null;
    }
    private void Play() { _playing = true; _m.Play(); _timer.Start(); Mark("pause", "Pause"); StayAwake(true); }
    private void Pause() { _playing = false; _m.Pause(); _timer.Stop(); Mark("play", "Play"); StayAwake(false); }
    private void Mark(string icon, string name) { Ui.SetIcon(_play, icon); _play.ToolTip = name; AutomationProperties.SetName(_play, name); }
    private void Toggle() { if (!_play.IsEnabled) return; if (_playing) { Pause(); Tell(); } else { if (Length > 0 && _m.Position.TotalSeconds >= Length - 0.5) Seek(0); Play(); } }
    private void Seek(double s) { _m.Position = TimeSpan.FromSeconds(Math.Clamp(s, 0, Math.Max(0, Length))); Show(); }
    private void Show()
    {
        double at = _m.Position.TotalSeconds, all = Length;
        _seek.Part = all > 0 ? at / all : 0;
        _time.Text = all > 0 ? $"{Clock(at)} / {Clock(all)}" : Clock(at);
    }
    public static string Clock(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}"; }

    private void Keys(object o, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space when e.OriginalSource is not Button: Toggle(); break;
            case Key.Left when e.OriginalSource != _volume: Seek(_m.Position.TotalSeconds - 10); break;
            case Key.Right when e.OriginalSource != _volume: Seek(_m.Position.TotalSeconds + 10); break;
            case Key.F or Key.F11: Full(); break;
            case Key.Escape when _screen is not null: Full(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The same picture moves into a window of its own and back, so it keeps playing.</summary>
    private void Full()
    {
        if (_screen is { } open) { open.Close(); return; }
        Content = null;
        var w = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowState = WindowState.Maximized, Background = Brushes.Black, Title = "SleekHub video", Content = _all, Owner = Window.GetWindow(this) };
        _screen = w;
        _full.ToolTip = "Leave full screen (Esc)";
        // The controls hide while the mouse rests, and the picture gets the whole screen.
        var idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        idle.Tick += (_, _) => { if (_playing) { _row.Visibility = Visibility.Collapsed; w.Cursor = Cursors.None; idle.Stop(); } };
        var last = new Point(-1, -1);
        w.PreviewMouseMove += (_, e) => { var p = e.GetPosition(w); if (p == last) return; last = p; _row.Visibility = Visibility.Visible; w.Cursor = null; idle.Stop(); idle.Start(); };
        idle.Start();
        w.Closed += (_, _) =>
        {
            idle.Stop();
            _screen = null;
            w.Content = null;
            _row.Visibility = Visibility.Visible;
            _full.ToolTip = "Full screen (F)";
            Content = _all;
            _all.Focus();
        };
        w.Show();
        w.Activate();
        _all.Focus();
    }

    [LibraryImport("kernel32.dll")] private static partial uint SetThreadExecutionState(uint flags);
    /// <summary>Keeps the screen on while a video plays, and hands that back at once.</summary>
    private static void StayAwake(bool on) => _ = SetThreadExecutionState(on ? 0x80000003 : 0x80000000);

    private sealed class Bar : FrameworkElement
    {
        public event Action<double>? Moved;
        private double _part;
        public double Part { get => _part; set { _part = Math.Clamp(value, 0, 1); InvalidateVisual(); } }
        public Bar(string name) { Height = 24; Focusable = true; Cursor = Cursors.Hand; ToolTip = name; AutomationProperties.SetName(this, name); }
        private void Go(MouseEventArgs e) => Moved?.Invoke(Math.Clamp((e.GetPosition(this).X - 6) / Math.Max(1, ActualWidth - 12), 0, 1));
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); CaptureMouse(); Go(e); e.Handled = true; }
        protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Go(e); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key is not (Key.Left or Key.Right)) return;
            Moved?.Invoke(Math.Clamp(_part + (e.Key == Key.Left ? -0.05 : 0.05), 0, 1));
            e.Handled = true;
        }
        protected override void OnRender(DrawingContext dc)
        {
            Brush B(string k) => (Brush)FindResource(k);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            double w = Math.Max(1, ActualWidth - 12), y = ActualHeight / 2;
            dc.DrawRoundedRectangle(B("BorderStrong"), null, new Rect(6, y - 2, w, 4), 2, 2);
            dc.DrawRoundedRectangle(B("AccentStrong"), null, new Rect(6, y - 2, w * _part, 4), 2, 2);
            dc.DrawEllipse(B("AccentStrong"), null, new Point(6 + w * _part, y), 6, 6);
        }
    }
}
