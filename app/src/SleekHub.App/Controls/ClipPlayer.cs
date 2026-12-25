using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SleekHub.App.ViewModels;

namespace SleekHub.App.Controls;

/// <summary>Plays a recording and lets both ends of a bar be dragged to choose what to keep.</summary>
public sealed class ClipPlayer : DockPanel
{
    private static DependencyProperty Reg<T>(string n, T d, bool two = false) => DependencyProperty.Register(n, typeof(T), typeof(ClipPlayer), new FrameworkPropertyMetadata(d, two ? FrameworkPropertyMetadataOptions.BindsTwoWayByDefault : 0, (o, e) => ((ClipPlayer)o).Changed(e.Property)));
    public static readonly DependencyProperty SourceProperty = Reg<string?>(nameof(Source), null);
    public static readonly DependencyProperty LengthProperty = Reg(nameof(Length), 0.0);
    public static readonly DependencyProperty StartProperty = Reg(nameof(Start), 0.0, true);
    public static readonly DependencyProperty EndProperty = Reg(nameof(End), 0.0, true);
    public string? Source { get => (string?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public double Length { get => (double)GetValue(LengthProperty); set => SetValue(LengthProperty, value); }
    public double Start { get => (double)GetValue(StartProperty); set => SetValue(StartProperty, value); }
    public double End { get => (double)GetValue(EndProperty); set => SetValue(EndProperty, value); }

    private readonly MediaElement _m = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, ScrubbingEnabled = true, Stretch = Stretch.Uniform };
    private readonly TrimBar _bar;
    private readonly Button _play = new() { MinHeight = 40, Width = 44, Margin = new Thickness(0, 0, 12, 0) };
    private readonly TextBlock _failed = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Visibility = Visibility.Collapsed, Foreground = Brushes.White, Text = "Windows cannot show this video here. Cutting and shrinking may still work." };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private bool _playing;

    public ClipPlayer()
    {
        _bar = new TrimBar(this) { Height = 52 };
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        SetDock(row, Dock.Bottom);
        SetDock(_play, Dock.Left);
        row.Children.Add(_play);
        row.Children.Add(_bar);
        Children.Add(row);
        var screen = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(12), Child = new Grid { Children = { _m, _failed } }, ClipToBounds = true };
        Children.Add(screen);
        _play.SetResourceReference(StyleProperty, "B.Base");
        Icon("play");
        _play.Click += (_, _) => Toggle();
        screen.MouseLeftButtonUp += (_, _) => Toggle();
        _timer.Tick += (_, _) => { if (_m.Position.TotalSeconds >= End) { Pause(); Seek(Start); } _bar.InvalidateVisual(); };
        _m.MediaOpened += (_, _) => { if (!_playing) { _m.Pause(); Seek(Start); } };
        _m.MediaFailed += (_, _) => { _failed.Visibility = Visibility.Visible; _play.IsEnabled = false; Pause(); };
        _m.MediaEnded += (_, _) => { Pause(); Seek(Start); };
        // Closing also lets go of the file, so it can be deleted or moved afterwards.
        Unloaded += (_, _) => { _timer.Stop(); _playing = false; _m.Close(); };
    }
    private void Icon(string i) { Ui.SetIcon(_play, i); System.Windows.Automation.AutomationProperties.SetName(_play, i == "play" ? "Play" : "Pause"); }
    private void Changed(DependencyProperty p)
    {
        if (p == SourceProperty && Source is { } s)
        {
            _m.Source = new Uri(s);
            _m.Volume = 0.6;
            _m.Play(); // loads the first picture; paused again as soon as it is there
            Dispatcher.InvokeAsync(() => { if (!_playing) _m.Pause(); }, DispatcherPriority.Background);
        }
        _bar.InvalidateVisual();
    }
    public double Position => _m.Position.TotalSeconds;
    public void Seek(double s) { _m.Position = TimeSpan.FromSeconds(s); _bar.InvalidateVisual(); }
    public void Pause() { _playing = false; _timer.Stop(); _m.Pause(); Icon("play"); }
    private void Toggle()
    {
        if (!_play.IsEnabled) return;
        if (_playing) { Pause(); return; }
        if (Position < Start || Position >= End - 0.05) Seek(Start);
        _playing = true;
        _m.Play();
        _timer.Start();
        Icon("pause");
    }

    private sealed class TrimBar : FrameworkElement
    {
        private readonly ClipPlayer _p;
        private int _grab; // 1 start, 2 end, 3 position
        public TrimBar(ClipPlayer p) { _p = p; Focusable = true; Cursor = Cursors.Hand; System.Windows.Automation.AutomationProperties.SetName(this, "What to keep"); ToolTip = "Drag the ends to choose what to keep"; }
        private const double Pad = 9;
        private double X(double s) => Pad + (_p.Length <= 0 ? 0 : s / _p.Length * (ActualWidth - 2 * Pad));
        private double S(double x) => Math.Clamp((x - Pad) / Math.Max(1, ActualWidth - 2 * Pad), 0, 1) * _p.Length;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (_p.Length <= 0) return;
            Focus();
            var x = e.GetPosition(this).X;
            double a = Math.Abs(x - X(_p.Start)), b = Math.Abs(x - X(_p.End));
            _grab = Math.Min(a, b) > 14 ? 3 : a < b || (a == b && x < X(_p.Start)) ? 1 : 2;
            _p.Pause();
            CaptureMouse();
            Move(x);
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (_grab != 0) Move(e.GetPosition(this).X); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { _grab = 0; ReleaseMouseCapture(); }
        private void Move(double x)
        {
            var s = S(x);
            if (_grab == 1) _p.Start = Math.Max(0, Math.Min(s, _p.End - 0.5)); else if (_grab == 2) _p.End = Math.Min(_p.Length, Math.Max(s, _p.Start + 0.5)); else s = Math.Clamp(s, _p.Start, _p.End);
            _p.Seek(_grab == 1 ? _p.Start : _grab == 2 ? Math.Max(_p.Start, _p.End - 0.05) : s);
        }
        /// <summary>Arrows move the start, with Shift the end.</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key is not (Key.Left or Key.Right) || _p.Length <= 0) return;
            var d = e.Key == Key.Left ? -0.5 : 0.5;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { _p.End = Math.Clamp(_p.End + d, Math.Min(_p.Start + 0.5, _p.Length), _p.Length); _p.Seek(_p.End - 0.05); }
            else { _p.Start = Math.Clamp(_p.Start + d, 0, Math.Max(0, _p.End - 0.5)); _p.Seek(_p.Start); }
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            Brush B(string k) => (Brush)FindResource(k);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var all = new Rect(Pad, 4, Math.Max(1, ActualWidth - 2 * Pad), 24);
            dc.DrawRoundedRectangle(B("Raised"), null, all, 6, 6);
            if (_p.Length <= 0) return;
            double a = X(_p.Start), b = X(_p.End);
            dc.DrawRectangle(B("AccentSoft"), null, new Rect(a, 4, Math.Max(1, b - a), 24));
            dc.DrawRectangle(B("AccentStrong"), null, new Rect(a, 4, Math.Max(1, b - a), 2));
            dc.DrawRectangle(B("AccentStrong"), null, new Rect(a, 26, Math.Max(1, b - a), 2));
            foreach (var x in new[] { a, b }) dc.DrawRoundedRectangle(B("AccentStrong"), null, new Rect(x - 5, 0, 10, 32), 4, 4);
            var at = X(Math.Clamp(_p.Position, 0, _p.Length));
            dc.DrawRectangle(B("Text"), null, new Rect(at - 1, 2, 2, 28));
            FormattedText T(string s) => new(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("Font"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12, B("Text2"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var (l, r) = (T(ClipViewModel.T(_p.Start)), T(ClipViewModel.T(_p.End)));
            var lx = Math.Clamp(a - l.Width / 2, 0, Math.Max(0, ActualWidth - l.Width - r.Width - 10));
            dc.DrawText(l, new Point(lx, 35));
            dc.DrawText(r, new Point(Math.Clamp(b - r.Width / 2, lx + l.Width + 10, Math.Max(lx + l.Width + 10, ActualWidth - r.Width)), 35));
        }
    }
}
