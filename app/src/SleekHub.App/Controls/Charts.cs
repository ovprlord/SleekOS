using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SleekHub.Core.Cleanup;

namespace SleekHub.App.Controls;

/// <summary>One line on a chart. Nulls are gaps: a missing reading is never drawn as zero.</summary>
public sealed record ChartSeries(string Name, double?[] Values, string Brush = "Series1");

/// <summary>Time chart with a light area fill, hairline grid and a hover read-out. Compact mode drops everything but the line.</summary>
public sealed class LineChart : FrameworkElement
{
    private static DependencyProperty Reg<T>(string n, T d) => DependencyProperty.Register(n, typeof(T), typeof(LineChart), new FrameworkPropertyMetadata(d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SeriesProperty = Reg<IReadOnlyList<ChartSeries>?>(nameof(Series), null);
    public static readonly DependencyProperty MaximumProperty = Reg(nameof(Maximum), 100.0);
    public static readonly DependencyProperty CompactProperty = Reg(nameof(Compact), false);
    public static readonly DependencyProperty CapacityProperty = Reg(nameof(Capacity), 60);
    public static readonly DependencyProperty SecondsPerPointProperty = Reg(nameof(SecondsPerPoint), 1.0);
    public static readonly DependencyProperty FormatterProperty = Reg<Func<double, string>?>(nameof(Formatter), null);
    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    /// <summary>Zero or less scales to the data.</summary>
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
    /// <summary>How many points fill the width; a short history starts at the right edge.</summary>
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }
    public double SecondsPerPoint { get => (double)GetValue(SecondsPerPointProperty); set => SetValue(SecondsPerPointProperty, value); }
    public Func<double, string>? Formatter { get => (Func<double, string>?)GetValue(FormatterProperty); set => SetValue(FormatterProperty, value); }

    private double? _hover;
    protected override void OnMouseMove(MouseEventArgs e) { if (!Compact) { _hover = e.GetPosition(this).X; InvalidateVisual(); } }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = null; InvalidateVisual(); }

    private Brush B(string k) => (Brush)FindResource(k);
    private FormattedText Txt(string s, string brush, double size = 11, bool bold = false) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)FindResource("Font"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, B(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static double NiceMax(double m)
    {
        if (m <= 1) return 1;
        var p = Math.Pow(1024, Math.Floor(Math.Log(m, 1024)));
        foreach (var s in new[] { 1, 2, 4, 5, 10, 20, 50, 100, 200, 500, 1024 }) if (m <= s * p) return s * p;
        return m;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // hit area for hover
        var max = Maximum > 0 ? Maximum : NiceMax(Series?.SelectMany(s => s.Values).Max() ?? 0);
        var fmt = Formatter ?? (v => $"{v:0}%");
        double left = 0, bottom = 0, top = 2;
        if (!Compact)
        {
            var hi = Txt(fmt(max), "Text3");
            left = Math.Max(34, hi.Width + 10); bottom = 20; top = 8;
        }
        var plot = new Rect(left, top, Math.Max(1, ActualWidth - left - (Compact ? 0 : 6)), Math.Max(1, ActualHeight - top - bottom - (Compact ? 2 : 0)));
        if (!Compact)
        {
            var grid = new Pen(B("Border"), 1);
            for (var i = 0; i <= 4; i += 2)
            {
                var y = Math.Round(plot.Bottom - plot.Height * i / 4) + 0.5;
                dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                var t = Txt(fmt(max * i / 4), "Text3");
                dc.DrawText(t, new Point(left - t.Width - 8, y - t.Height / 2));
            }
            var span = TimeSpan.FromSeconds((Capacity - 1) * SecondsPerPoint);
            var a = Txt(span.TotalDays >= 1 ? Core.Format.Count((int)Math.Round(span.TotalDays), "day") + " ago" : span.TotalMinutes >= 1.5 ? $"{span.TotalMinutes:0} min ago" : $"{span.TotalSeconds:0} s ago", "Text3");
            var n = Txt(SecondsPerPoint >= 86400 ? "Today" : "Now", "Text3");
            dc.DrawText(a, new Point(plot.Left, plot.Bottom + 5));
            dc.DrawText(n, new Point(plot.Right - n.Width, plot.Bottom + 5));
        }
        if (Series is null) return;
        var step = plot.Width / Math.Max(1, Capacity - 1);
        double X(int i, int count) => plot.Right - (count - 1 - i) * step;
        double Y(double v) => plot.Bottom - plot.Height * Math.Clamp(v / max, 0, 1);

        foreach (var s in Series)
        {
            var brush = B(s.Brush);
            StreamGeometry line = new(), area = new();
            using (var l = line.Open())
            using (var f = area.Open())
            {
                for (var i = 0; i < s.Values.Length;)
                {
                    if (s.Values[i] is null) { i++; continue; }
                    var j = i;
                    while (j < s.Values.Length && s.Values[j] is not null) j++;
                    var pts = Enumerable.Range(i, j - i).Select(k => new Point(X(k, s.Values.Length), Y(s.Values[k]!.Value))).ToList();
                    l.BeginFigure(pts[0], false, false);
                    l.PolyLineTo(pts, true, true);
                    f.BeginFigure(new Point(pts[0].X, plot.Bottom), true, true);
                    f.PolyLineTo(pts, false, false);
                    f.LineTo(new Point(pts[^1].X, plot.Bottom), false, false);
                    i = j;
                }
            }
            line.Freeze(); area.Freeze();
            dc.PushClip(new RectangleGeometry(Rect.Inflate(plot, 0, 2)));
            dc.PushOpacity(0.10); dc.DrawGeometry(brush, null, area); dc.Pop();
            dc.DrawGeometry(null, new Pen(brush, Compact ? 1.5 : 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
            dc.Pop();
        }

        if (_hover is not { } hx || Series.Count == 0 || Series[0].Values.Length == 0 || hx < plot.Left) return;
        var len = Series[0].Values.Length;
        var idx = len - 1 - (int)Math.Round((plot.Right - hx) / step);
        if (idx < 0 || idx >= len) return;
        var px = X(idx, len);
        dc.DrawLine(new Pen(B("BorderStrong"), 1), new Point(px, plot.Top), new Point(px, plot.Bottom));
        var ago = (len - 1 - idx) * SecondsPerPoint;
        var rows = new List<(FormattedText T, string? Brush)> { (Txt(SecondsPerPoint >= 86400 ? DateTime.Now.AddSeconds(-ago).ToString("d MMM") : ago < 1 ? "Now" : ago < 90 ? $"{ago:0} s ago" : $"{ago / 60:0.0} min ago", "Text3"), null) };
        foreach (var s in Series)
        {
            var v = idx < s.Values.Length ? s.Values[idx] : null;
            if (v is { } q) { dc.DrawEllipse(B("Surface"), null, new Point(px, Y(q)), 6, 6); dc.DrawEllipse(B(s.Brush), null, new Point(px, Y(q)), 4, 4); }
            rows.Add((Txt($"{(Series.Count > 1 ? s.Name + "  " : "")}{(v is { } w ? fmt(w) : "No reading")}", "Text", 12, true), Series.Count > 1 ? s.Brush : null));
        }
        var width = rows.Max(r => r.T.Width + (r.Brush is null ? 0 : 14)) + 20;
        var height = rows.Sum(r => r.T.Height + 2) + 12;
        var bx = px + 12 + width > ActualWidth ? px - 12 - width : px + 12;
        dc.DrawRoundedRectangle(B("Raised"), new Pen(B("BorderStrong"), 1), new Rect(bx, plot.Top + 2, width, height), 6, 6);
        var ty = plot.Top + 8;
        foreach (var (t, br) in rows)
        {
            if (br is not null) dc.DrawRoundedRectangle(B(br), null, new Rect(bx + 10, ty + t.Height / 2 - 4, 8, 8), 2, 2);
            dc.DrawText(t, new Point(bx + 10 + (br is null ? 0 : 14), ty));
            ty += t.Height + 2;
        }
    }
}

public sealed record Bar(string Label, double Minutes, string Text);

/// <summary>Minutes per day as thin bars from one baseline, with the exact time on hover.</summary>
public sealed class DayBars : FrameworkElement
{
    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(nameof(Bars), typeof(IReadOnlyList<Bar>), typeof(DayBars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<Bar>? Bars { get => (IReadOnlyList<Bar>?)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    private int _hot = -1;
    private Rect _plot;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        var i = Bars is { Count: > 0 } b && p.X >= _plot.Left && p.X < _plot.Right ? (int)((p.X - _plot.Left) / _plot.Width * b.Count) : -1;
        if (i != _hot) { _hot = i; InvalidateVisual(); }
    }
    protected override void OnMouseLeave(MouseEventArgs e) { _hot = -1; InvalidateVisual(); }

    private FormattedText Txt(string s, string brush, double size = 11, bool bold = false) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)FindResource("Font"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, (Brush)FindResource(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Bars is not { Count: > 0 } bars) return;
        var top = bars.Max(b => b.Minutes);
        // Bars can stand for months too, so the scale goes on past a day.
        var max = new[] { 30.0, 60, 120, 240, 360, 480, 720, 960, 1440 }.Concat(new[] { 40.0, 60, 100, 200, 400, 1000 }.Select(h => h * 60)).FirstOrDefault(m => m >= top, top);
        static string Axis(double m) => m == 0 ? "0" : m < 60 ? $"{m:0} min" : $"{m / 60:0.#} h";
        _plot = new Rect(52, 8, Math.Max(1, ActualWidth - 58), Math.Max(1, ActualHeight - 32));
        var grid = new Pen((Brush)FindResource("Border"), 1);
        for (var i = 0; i <= 2; i++)
        {
            var y = Math.Round(_plot.Bottom - _plot.Height * i / 2) + 0.5;
            dc.DrawLine(grid, new Point(_plot.Left, y), new Point(_plot.Right, y));
            var t = Txt(Axis(max * i / 2), "Text3");
            dc.DrawText(t, new Point(_plot.Left - t.Width - 10, y - t.Height / 2));
        }
        var step = _plot.Width / bars.Count;
        var w = Math.Clamp(step - Math.Max(2, step * 0.35), 1, 28);
        var fill = (Brush)FindResource("Series1");
        for (var i = 0; i < bars.Count; i++)
        {
            var h = _plot.Height * Math.Min(1, bars[i].Minutes / max);
            if (h <= 0) continue;
            h = Math.Max(h, 2);
            var x = _plot.Left + step * i + (step - w) / 2;
            var r = Math.Min(4, Math.Min(w / 2, h));
            var g = new StreamGeometry();
            using (var c = g.Open()) // round at the top, square on the baseline
            {
                c.BeginFigure(new Point(x, _plot.Bottom), true, true);
                c.LineTo(new Point(x, _plot.Bottom - h + r), false, false);
                c.ArcTo(new Point(x + r, _plot.Bottom - h), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                c.LineTo(new Point(x + w - r, _plot.Bottom - h), false, false);
                c.ArcTo(new Point(x + w, _plot.Bottom - h + r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                c.LineTo(new Point(x + w, _plot.Bottom), false, false);
            }
            g.Freeze();
            dc.PushOpacity(_hot >= 0 && _hot != i ? 0.45 : 1);
            dc.DrawGeometry(fill, null, g);
            dc.Pop();
        }
        // As many day names as fit, counted back from today.
        var every = Math.Max(1, (int)Math.Ceiling(84 / step));
        for (var i = bars.Count - 1; i >= 0; i -= every)
        {
            var t = Txt(i == bars.Count - 1 ? "Today" : bars[i].Label, "Text3");
            dc.DrawText(t, new Point(Math.Clamp(_plot.Left + step * (i + 0.5) - t.Width / 2, 0, Math.Max(0, ActualWidth - t.Width)), _plot.Bottom + 7));
        }
        if (_hot < 0 || _hot >= bars.Count) return;
        var (a, b) = (Txt(bars[_hot].Label, "Text3"), Txt(bars[_hot].Text, "Text", 12, true));
        var width = Math.Max(a.Width, b.Width) + 20;
        var bx = Math.Clamp(_plot.Left + step * (_hot + 0.5) - width / 2, 0, Math.Max(0, ActualWidth - width));
        dc.DrawRoundedRectangle((Brush)FindResource("Raised"), new Pen((Brush)FindResource("BorderStrong"), 1), new Rect(bx, 0, width, a.Height + b.Height + 14), 6, 6);
        dc.DrawText(a, new Point(bx + 10, 6));
        dc.DrawText(b, new Point(bx + 10, 8 + a.Height));
    }
}

/// <summary>Squarified treemap of a folder's children. One hue: bigger share, stronger tint. Click to open a folder.</summary>
public sealed class Treemap : FrameworkElement
{
    public static readonly DependencyProperty NodeProperty = DependencyProperty.Register(nameof(Node), typeof(FolderNode), typeof(Treemap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(Treemap));
    public FolderNode? Node { get => (FolderNode?)GetValue(NodeProperty); set => SetValue(NodeProperty, value); }
    public ICommand? OpenCommand { get => (ICommand?)GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }

    private sealed record Tile(string Name, long Bytes, FolderNode? Folder) { public Rect R; }
    private readonly List<Tile> _tiles = [];
    private Tile? _hot;

    private Tile? At(Point p) => _tiles.FirstOrDefault(t => t.R.Contains(p));
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var t = At(e.GetPosition(this));
        if (t == _hot) return;
        _hot = t;
        Cursor = t?.Folder is { Children.Count: > 0 } ? Cursors.Hand : Cursors.Arrow;
        ToolTip = t is null ? null : $"{t.Name}\n{Core.Format.Bytes(t.Bytes)}";
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e) { _hot = null; InvalidateVisual(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (At(e.GetPosition(this))?.Folder is { Children.Count: > 0 } f) OpenCommand?.Execute(f); }

    protected override void OnRender(DrawingContext dc)
    {
        _tiles.Clear();
        if (Node is not { TotalBytes: > 0 } n || ActualWidth < 20 || ActualHeight < 20) return;
        var items = n.Children.Where(c => c.TotalBytes > n.TotalBytes / 400).Take(40).Select(c => new Tile(c.Name, c.TotalBytes, c)).ToList();
        if (n.OwnBytes > n.TotalBytes / 400) items.Add(new Tile("Files in this folder", n.OwnBytes, null));
        var rest = n.TotalBytes - items.Sum(i => i.Bytes);
        if (rest > n.TotalBytes / 200) items.Add(new Tile("Everything else", rest, null));
        items.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        if (items.Count == 0) return;
        Layout(items, new Rect(0, 0, ActualWidth, ActualHeight), items.Sum(i => (double)i.Bytes));
        var accent = ((SolidColorBrush)FindResource("Series1")).Color;
        var baseC = ((SolidColorBrush)FindResource("Raised")).Color;
        foreach (var t in items)
        {
            _tiles.Add(t);
            var r = new Rect(t.R.X + 1, t.R.Y + 1, Math.Max(0, t.R.Width - 2), Math.Max(0, t.R.Height - 2)); // 2px surface gap
            if (r.Width < 1 || r.Height < 1) continue;
            var k = 0.10 + 0.50 * Math.Sqrt((double)t.Bytes / items[0].Bytes);
            if (t == _hot) k += 0.10;
            var fill = new SolidColorBrush(Color.FromRgb(Mix(baseC.R, accent.R, k), Mix(baseC.G, accent.G, k), Mix(baseC.B, accent.B, k)));
            dc.DrawRoundedRectangle(fill, null, r, 5, 5);
            if (r.Width < 64 || r.Height < 40) continue;
            var name = Text(t.Name, 12.5, true, r.Width - 20);
            dc.DrawText(name, new Point(r.X + 10, r.Y + 8));
            dc.DrawText(Text(Core.Format.Bytes(t.Bytes), 12, false, r.Width - 20), new Point(r.X + 10, r.Y + 9 + name.Height));
        }
        static byte Mix(byte a, byte b, double k) => (byte)(a + (b - a) * Math.Min(1, k));
    }

    private FormattedText Text(string s, double size, bool bold, double max) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("Font"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, (Brush)FindResource("Text"), VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(1, max), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    private static void Layout(List<Tile> items, Rect area, double total)
    {
        var i = 0;
        while (i < items.Count && area.Width > 0 && area.Height > 0)
        {
            var side = Math.Min(area.Width, area.Height);
            var scale = area.Width * area.Height / Math.Max(1, total);
            double sum = 0, worst = double.MaxValue;
            var j = i;
            for (; j < items.Count; j++)
            {
                var s2 = sum + items[j].Bytes * scale;
                double hi = items[i].Bytes * scale, lo = items[j].Bytes * scale;
                var w = Math.Max(side * side * hi / (s2 * s2), s2 * s2 / (side * side * Math.Max(lo, 1e-9)));
                if (w > worst) break;
                (worst, sum) = (w, s2);
            }
            var thick = sum / side;
            var pos = 0.0;
            for (var k = i; k < j; k++)
            {
                var len = items[k].Bytes * scale / Math.Max(thick, 1e-9);
                items[k].R = area.Width >= area.Height ? new Rect(area.X, area.Y + pos, thick, len) : new Rect(area.X + pos, area.Y, len, thick);
                pos += len;
                total -= items[k].Bytes;
            }
            area = area.Width >= area.Height ? new Rect(area.X + thick, area.Y, Math.Max(0, area.Width - thick), area.Height) : new Rect(area.X, area.Y + thick, area.Width, Math.Max(0, area.Height - thick));
            i = j;
        }
    }
}
