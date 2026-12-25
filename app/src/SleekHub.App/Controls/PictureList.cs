using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace SleekHub.App.Controls;

/// <summary>A list whose rows each hold a few pictures. It works out how many fit next to each other; the page then fills the rows. Only visible rows exist.</summary>
public sealed class PictureList : ListBox
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int), typeof(PictureList), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty TileHeightProperty = DependencyProperty.Register(nameof(TileHeight), typeof(double), typeof(PictureList), new PropertyMetadata(130.0));
    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public double TileHeight { get => (double)GetValue(TileHeightProperty); set => SetValue(TileHeightProperty, value); }
    public double MinTile { get; set; } = 216;
    /// <summary>Space the scroll bar needs at the side.</summary>
    public double Side { get; set; } = 16;

    protected override void OnRenderSizeChanged(SizeChangedInfo i)
    {
        base.OnRenderSizeChanged(i);
        if (!i.WidthChanged || ActualWidth < 50) return;
        var width = ActualWidth - Side;
        var n = Math.Max(1, (int)(width / MinTile));
        TileHeight = Math.Round((width / n - 10) * 9 / 16);
        if (Columns != n) SetCurrentValue(ColumnsProperty, n);
    }
}

/// <summary>
/// Reads screenshots at the size of their tile. A full screen picture takes 8 MB or more while it is unpacked, so only two are at a time,
/// JPEGs are unpacked small in the first place, and the memory is given back at once rather than whenever the runtime next tidies up.
/// </summary>
public static class ThumbCache
{
    private const long Keep = 12L << 20;
    private static readonly SemaphoreSlim Gate = new(2);
    private static readonly LinkedList<(string File, int Width, ImageSource Image, long Bytes)> Kept = new(); // newest first
    private static long _bytes;

    public static ImageSource? Get(string file, int width)
    {
        lock (Kept)
        {
            for (var n = Kept.First; n is not null; n = n.Next)
                if (n.Value.Width == width && n.Value.File == file) { Kept.Remove(n); Kept.AddFirst(n); return n.Value.Image; }
            return null;
        }
    }
    public static void Clear() { lock (Kept) { Kept.Clear(); _bytes = 0; } }

    public static async Task<ImageSource?> LoadAsync(string file, int width, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        BitmapSource? small;
        try { small = await Task.Run(() => Read(file, width), ct); }
        finally { Gate.Release(); }
        ct.ThrowIfCancellationRequested();
        if (small is null) return await ImageLoader.LoadAsync(file, width, ct); // a kind only Windows knows
        lock (Kept)
        {
            var size = (long)small.PixelWidth * small.PixelHeight * 4;
            Kept.AddFirst((file, width, small, size));
            for (_bytes += size; _bytes > Keep && Kept.Count > 1; Kept.RemoveLast()) _bytes -= Kept.Last!.Value.Bytes;
        }
        return small;
    }

    private static BitmapSource? Read(string file, int width)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
            using var from = new SKManagedStream(fs);
            using var codec = SKCodec.Create(from);
            if (codec is null || codec.Info.Width > 16384 || codec.Info.Height > 16384) return null;
            var size = codec.GetScaledDimensions(Math.Min(1f, 2f * width / codec.Info.Width)); // JPEG can do an eighth, a quarter or a half by itself
            using var part = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (codec.GetPixels(part.Info, part.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
            using var small = part.Width > width ? part.Resize(part.Info.WithSize(width, Math.Max(1, part.Height * width / part.Width)), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) : null;
            var use = small ?? part;
            var b = BitmapSource.Create(use.Width, use.Height, 96, 96, PixelFormats.Pbgra32, null, use.GetPixels(), use.ByteCount, use.RowBytes);
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException) { return null; }
    }
}

/// <summary>One small picture. It loads only while it is on screen: scrolled past or left behind, its turn in the queue is given up.</summary>
public sealed class Thumb : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(Thumb), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (o, _) => ((Thumb)o).Reload()));
    public string? Source { get => (string?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    private ImageSource? _img;
    private CancellationTokenSource? _cts;
    private int _width;

    public Thumb()
    {
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => { _cts?.Cancel(); _cts = null; _img = null; };
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }
    private int Wanted() => (int)(Math.Ceiling(ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX / 128) * 128);
    protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); if (Wanted() != _width) Reload(); }

    private async void Reload()
    {
        _cts?.Cancel();
        _cts = null;
        if (!IsLoaded || ActualWidth < 1) return;
        _width = Wanted();
        _img = Source is { } s ? ThumbCache.Get(s, _width) : null;
        InvalidateVisual();
        if (_img is not null || Source is not { Length: > 0 } src) return;
        var mine = _cts = new CancellationTokenSource();
        try
        {
            await Task.Delay(70, mine.Token); // flying past is not worth reading a file for
            var i = await ThumbCache.LoadAsync(src, _width, mine.Token);
            if (mine.IsCancellationRequested) return;
            _img = i;
            if (i is not null && !Ui.ReduceMotion) BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
            InvalidateVisual();
        }
        catch (OperationCanceledException) { }
        finally { if (_cts == mine) _cts = null; mine.Dispose(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(0, 0, ActualWidth, ActualHeight);
        if (r.Width < 1 || r.Height < 1) return;
        dc.PushClip(new RectangleGeometry(r, 10, 10));
        dc.DrawRectangle((Brush)FindResource("Raised"), null, r);
        if (_img is { } img)
        {
            var k = Math.Max(r.Width / img.Width, r.Height / img.Height);
            dc.DrawImage(img, new Rect((r.Width - img.Width * k) / 2, (r.Height - img.Height * k) / 2, img.Width * k, img.Height * k));
        }
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("Border"), 1), Rect.Inflate(r, -0.5, -0.5), 10, 10);
    }
}

/// <summary>Holds the keyboard while it is shown, so arrow keys work at once, also after a question was answered.</summary>
public sealed class KeyStage : DockPanel
{
    public KeyStage()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Background = Brushes.Transparent;
        Loaded += (_, _) => Take();
        IsVisibleChanged += (_, _) => Take();
        IsEnabledChanged += (_, _) => Take();
        MouseDown += (_, _) => Take();
    }
    private void Take() => Dispatcher.InvokeAsync(() => { if (IsVisible && IsEnabled && !IsKeyboardFocusWithin) Keyboard.Focus(this); }, System.Windows.Threading.DispatcherPriority.ContextIdle);
}
