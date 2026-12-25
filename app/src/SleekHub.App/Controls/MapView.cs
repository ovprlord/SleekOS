using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SleekHub.App.ViewModels;
using SleekHub.Core.Minecraft;

namespace SleekHub.App.Controls;

/// <summary>A Minecraft world from above. Only what is on screen is read, and only the last few areas are kept.</summary>
public sealed class MapView : FrameworkElement
{
    public static readonly DependencyProperty MapProperty = DependencyProperty.Register(nameof(Map), typeof(WorldMap), typeof(MapView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (o, _) => ((MapView)o).Reset()));
    public WorldMap? Map { get => (WorldMap?)GetValue(MapProperty); set => SetValue(MapProperty, value); }

    private const long MaxBytes = 96L << 20;
    private sealed record Tile(BitmapSource? Image, int Step) { public long Used; }
    private readonly Dictionary<(int, int), Tile> _tiles = [];
    private readonly HashSet<(int, int)> _wanted = [];
    private HashSet<(int, int)> _there = [];
    private CancellationTokenSource _cts = new();
    private int _loading;
    private double _x, _z, _scale = 1; // the block in the middle, and pixels per block
    private Point? _drag;
    private Point _mouse;
    private bool _moved;
    private long _tick;

    public MapView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.SizeAll;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        Unloaded += (_, _) => { _cts.Cancel(); _tiles.Clear(); _wanted.Clear(); };
        Loaded += (_, _) => { if (_cts.IsCancellationRequested) _cts = new(); InvalidateVisual(); };
    }

    private void Reset()
    {
        _cts.Cancel();
        _cts = new();
        _tiles.Clear();
        _wanted.Clear();
        _moved = false;
        _there = Map is { } m ? [.. m.Regions] : [];
        if (DataContext is WorldMapViewModel vm) vm.Picture = Snapshot;
        Centre();
    }
    /// <summary>Starts at the player, or at the middle of what exists, with everything nearby in view.</summary>
    private void Centre()
    {
        if (Map is not { } m || m.Regions.Count == 0 || ActualWidth < 10) return;
        var at = m.Markers.FirstOrDefault();
        double l = m.Regions.Min(r => r.X) * 512, r = (m.Regions.Max(r => r.X) + 1) * 512, t = m.Regions.Min(r => r.Z) * 512, b = (m.Regions.Max(r => r.Z) + 1) * 512;
        (_x, _z) = at is not null ? (at.X, at.Z) : ((l + r) / 2, (t + b) / 2);
        _scale = Math.Clamp(Math.Min(ActualWidth / (r - l), ActualHeight / (b - t)), 0.5, 2);
        InvalidateVisual();
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); if (!_moved) Centre(); else InvalidateVisual(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); _drag = e.GetPosition(this); CaptureMouse(); e.Handled = true; }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { _drag = null; ReleaseMouseCapture(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        _mouse = e.GetPosition(this);
        if (_drag is { } d) { _x -= (_mouse.X - d.X) / _scale; _z -= (_mouse.Y - d.Y) / _scale; _drag = _mouse; _moved = true; }
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e) => InvalidateVisual();
    protected override void OnMouseWheel(MouseWheelEventArgs e) { Zoom(e.Delta > 0 ? 1.25 : 0.8, e.GetPosition(this)); e.Handled = true; }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        var step = 80 / _scale;
        switch (e.Key)
        {
            case Key.Left: _x -= step; break;
            case Key.Right: _x += step; break;
            case Key.Up: _z -= step; break;
            case Key.Down: _z += step; break;
            case Key.OemPlus or Key.Add: Zoom(1.25, new Point(ActualWidth / 2, ActualHeight / 2)); break;
            case Key.OemMinus or Key.Subtract: Zoom(0.8, new Point(ActualWidth / 2, ActualHeight / 2)); break;
            case Key.Home: _moved = false; Centre(); break;
            default: return;
        }
        if (e.Key != Key.Home) _moved = true;
        e.Handled = true;
        InvalidateVisual();
    }
    private void Zoom(double by, Point at)
    {
        var to = Math.Clamp(_scale * by, 1 / 16.0, 12);
        var (bx, bz) = Block(at);
        _scale = to;
        (_x, _z) = (bx - (at.X - ActualWidth / 2) / to, bz - (at.Y - ActualHeight / 2) / to);
        _moved = true;
        InvalidateVisual();
    }
    private (double X, double Z) Block(Point p) => (_x + (p.X - ActualWidth / 2) / _scale, _z + (p.Y - ActualHeight / 2) / _scale);
    private int Step => _scale >= 0.75 ? 1 : _scale >= 0.35 ? 2 : 4;

    private FormattedText Txt(string s, Brush b, double size = 12) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("Font"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle((Brush)FindResource("Raised"), null, new Rect(RenderSize));
        if (Map is not { } m || ActualWidth < 10) return;
        Draw(dc, m);
        if (!IsMouseOver) return;
        var (bx, bz) = Block(_mouse);
        var t = Txt($"x {Math.Floor(bx):0}   z {Math.Floor(bz):0}", Brushes.White);
        var r = new Rect(14, ActualHeight - 42, t.Width + 22, 28);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(200, 16, 18, 20)), null, r, 8, 8);
        dc.DrawText(t, new Point(r.X + 11, r.Y + 6));
    }

    private void Draw(DrawingContext dc, WorldMap m)
    {
        double w = ActualWidth, h = ActualHeight;
        _tick++;
        var (l, t) = Block(new Point(0, 0));
        var (r, b) = Block(new Point(w, h));
        var need = new List<(int X, int Z)>();
        for (var z = (int)Math.Floor(t / 512); z <= (int)Math.Floor(b / 512); z++)
        for (var x = (int)Math.Floor(l / 512); x <= (int)Math.Floor(r / 512); x++)
        {
            if (!_there.Contains((x, z))) continue;
            // Whole pixels, or hairlines show between the areas.
            double x0 = Math.Round((x * 512 - _x) * _scale + w / 2), y0 = Math.Round((z * 512 - _z) * _scale + h / 2), x1 = Math.Round(((x + 1) * 512 - _x) * _scale + w / 2), y1 = Math.Round(((z + 1) * 512 - _z) * _scale + h / 2);
            var rect = new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
            if (_tiles.TryGetValue((x, z), out var tile)) { tile.Used = _tick; if (tile.Image is { } i) dc.DrawImage(i, rect); if (tile.Step <= Step) continue; }
            else dc.DrawRectangle((Brush)FindResource("Border"), null, rect);
            need.Add((x, z));
        }
        foreach (var n in need.OrderBy(n => Math.Abs(n.X * 512 + 256 - _x) + Math.Abs(n.Z * 512 + 256 - _z))) Load(m, n);
        foreach (var k in m.Markers)
        {
            var p = new Point((k.X - _x) * _scale + w / 2, (k.Z - _z) * _scale + h / 2);
            if (p.X < -80 || p.Y < -30 || p.X > w + 80 || p.Y > h + 30) continue;
            dc.DrawEllipse((Brush)FindResource("Accent"), new Pen(Brushes.White, 2.5), p, 7, 7);
            var x = Txt(k.Name, Brushes.White);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(200, 16, 18, 20)), null, new Rect(p.X + 12, p.Y - 12, x.Width + 14, 24), 7, 7);
            dc.DrawText(x, new Point(p.X + 19, p.Y - 8));
        }
    }

    private void Load(WorldMap m, (int X, int Z) at)
    {
        if (_loading >= 2 || !_wanted.Add(at)) return;
        _loading++;
        var (ct, step) = (_cts.Token, Step);
        Task.Run(() =>
        {
            if (m.Render(at.X, at.Z, step, ct) is not { } t) return null;
            var i = BitmapSource.Create(t.Size, t.Size, 96, 96, PixelFormats.Bgra32, null, t.Pixels, t.Size * 4);
            i.Freeze();
            return (BitmapSource?)i;
        }, ct).ContinueWith(x => Dispatcher.InvokeAsync(() =>
        {
            _loading--;
            if (ct.IsCancellationRequested) { InvalidateVisual(); return; }
            _wanted.Remove(at);
            _tiles[at] = new Tile(x.IsCompletedSuccessfully ? x.Result : null, step) { Used = _tick };
            var sum = _tiles.Values.Sum(v => v.Image is { } i ? (long)i.PixelWidth * i.PixelHeight * 4 : 0);
            foreach (var (k, v) in _tiles.Where(v => v.Value.Used < _tick - 1).OrderBy(v => v.Value.Used).ToList())
            {
                if (sum <= MaxBytes) break;
                sum -= v.Image is { } i ? (long)i.PixelWidth * i.PixelHeight * 4 : 0;
                _tiles.Remove(k);
            }
            InvalidateVisual();
        }), TaskScheduler.Default);
    }

    /// <summary>The view as a picture, without the read-out.</summary>
    private BitmapSource? Snapshot()
    {
        if (Map is not { } m || ActualWidth < 10) return null;
        var v = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.NearestNeighbor);
        using (var dc = v.RenderOpen()) { dc.PushClip(new RectangleGeometry(new Rect(RenderSize))); dc.DrawRectangle((Brush)FindResource("Raised"), null, new Rect(RenderSize)); Draw(dc, m); dc.Pop(); }
        var dpi = VisualTreeHelper.GetDpi(this);
        var b = new RenderTargetBitmap((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        b.Render(v);
        return b;
    }
}

/// <summary>A Minecraft skin as the character wears it, from the front and from behind.</summary>
public sealed class SkinView : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(SkinView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (o, e) => ((SkinView)o).Load((string?)e.NewValue)));
    public string? Source { get => (string?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    private BitmapSource? _b;
    private bool _slim;
    public SkinView() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);

    private void Load(string? file)
    {
        _b = null;
        if (file is null) return;
        try
        {
            var b = new FormatConvertedBitmap(ImageLoader.Decode(System.IO.File.ReadAllBytes(file), 0), PixelFormats.Bgra32, null, 0);
            b.Freeze();
            if (b.PixelWidth != 64 || b.PixelHeight is not (64 or 32)) return;
            _b = b;
            // Thin arms leave the last column of an arm's back side empty.
            var px = new byte[4];
            b.CopyPixels(new Int32Rect(54, 20, 1, 1), px, 4, 0);
            _slim = b.PixelHeight == 64 && px[3] == 0;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.IO.FileFormatException or OverflowException) { }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_b is not { } b) return;
        // Two figures, 16 wide and 32 tall each, with a gap of 6.
        var s = Math.Max(1, Math.Floor(Math.Min(ActualWidth / 38, ActualHeight / 32)));
        double x0 = Math.Round((ActualWidth - 38 * s) / 2), y0 = Math.Round((ActualHeight - 32 * s) / 2);
        var old = b.PixelHeight == 32;
        var a = _slim ? 3 : 4;
        void Part(double ox, int u, int v, int w, int h, double x, double y, bool mirror = false, double grow = 0)
        {
            var r = new Rect(x0 + (ox + x) * s - grow * s, y0 + y * s - grow * s, (w + 2 * grow) * s, (h + 2 * grow) * s);
            var c = new CroppedBitmap(b, new Int32Rect(u, v, w, h));
            if (mirror) { dc.PushTransform(new ScaleTransform(-1, 1, r.X + r.Width / 2, 0)); dc.DrawImage(c, r); dc.Pop(); } else dc.DrawImage(c, r);
        }
        const double g = 0.25; // the outer layer stands a little off the body
        // Front
        Part(0, 20, 20, 8, 12, 4, 8);
        Part(0, 44, 20, a, 12, 4 - a, 8);
        Part(0, 4, 20, 4, 12, 4, 20);
        if (old) { Part(0, 44, 20, a, 12, 12, 8, true); Part(0, 4, 20, 4, 12, 8, 20, true); }
        else
        {
            Part(0, 36, 52, a, 12, 12, 8); Part(0, 20, 52, 4, 12, 8, 20);
            Part(0, 4, 36, 4, 12, 4, 20, false, g); Part(0, 4, 52, 4, 12, 8, 20, false, g); Part(0, 20, 36, 8, 12, 4, 8, false, g); Part(0, 44, 36, a, 12, 4 - a, 8, false, g); Part(0, 52, 52, a, 12, 12, 8, false, g);
        }
        Part(0, 8, 8, 8, 8, 4, 0);
        if (Hat(b)) Part(0, 40, 8, 8, 8, 4, 0, false, 0.5);
        // Back, where left and right swap sides
        const double o = 22;
        Part(o, 32, 20, 8, 12, 4, 8);
        Part(o, 48 + a, 20, a, 12, 12, 8);
        Part(o, 12, 20, 4, 12, 8, 20);
        if (old) { Part(o, 48 + a, 20, a, 12, 4 - a, 8, true); Part(o, 12, 20, 4, 12, 4, 20, true); }
        else
        {
            Part(o, 40 + a, 52, a, 12, 4 - a, 8); Part(o, 28, 52, 4, 12, 4, 20);
            Part(o, 12, 36, 4, 12, 8, 20, false, g); Part(o, 12, 52, 4, 12, 4, 20, false, g); Part(o, 32, 36, 8, 12, 4, 8, false, g); Part(o, 48 + a, 36, a, 12, 12, 8, false, g); Part(o, 56 + a, 52, a, 12, 4 - a, 8, false, g);
        }
        Part(o, 24, 8, 8, 8, 4, 0);
        if (Hat(b)) Part(o, 56, 8, 8, 8, 4, 0, false, 0.5);
    }
    /// <summary>The oldest skins have a solid black hat area that the game ignores.</summary>
    private static bool Hat(BitmapSource b)
    {
        var px = new byte[32 * 16 * 4];
        b.CopyPixels(new Int32Rect(32, 0, 32, 16), px, 32 * 4, 0);
        for (var i = 3; i < px.Length; i += 4) if (px[i] < 128) return true;
        return false;
    }
}
