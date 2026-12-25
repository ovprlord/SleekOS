using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace SleekHub.App.Controls;

/// <summary>Attached extras for the shared control styles.</summary>
public static class Ui
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(Ui));
    public static string? GetIcon(DependencyObject o) => (string?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, string? v) => o.SetValue(IconProperty, v);

    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(Ui), new PropertyMetadata(""));
    public static string GetHint(DependencyObject o) => (string)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string v) => o.SetValue(HintProperty, v);

    /// <summary>Keeps the selected row in view while the keyboard focus stays in a search box.</summary>
    public static readonly DependencyProperty FollowSelectionProperty = DependencyProperty.RegisterAttached("FollowSelection", typeof(bool), typeof(Ui), new PropertyMetadata(false, (o, e) =>
    {
        if (o is ListBox l && e.NewValue is true) l.SelectionChanged += (_, _) => { if (l.SelectedItem is { } i) l.ScrollIntoView(i); };
    }));
    public static bool GetFollowSelection(DependencyObject o) => (bool)o.GetValue(FollowSelectionProperty);
    public static void SetFollowSelection(DependencyObject o, bool v) => o.SetValue(FollowSelectionProperty, v);

    /// <summary>For a dialog's main text box: typing works the moment the dialog opens.</summary>
    public static readonly DependencyProperty TakeFocusProperty = DependencyProperty.RegisterAttached("TakeFocus", typeof(bool), typeof(Ui), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not FrameworkElement f || e.NewValue is not true) return;
        void Take() => f.Dispatcher.InvokeAsync(() => { if (f.IsVisible) System.Windows.Input.Keyboard.Focus(f); }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        f.Loaded += (_, _) => Take();
        // A box that a button reveals was loaded long before it is seen.
        f.IsVisibleChanged += (_, a) => { if (a.NewValue is true && f.IsLoaded) { Take(); (f as TextBox)?.SelectAll(); } };
    }));
    public static bool GetTakeFocus(DependencyObject o) => (bool)o.GetValue(TakeFocusProperty);
    public static void SetTakeFocus(DependencyObject o, bool v) => o.SetValue(TakeFocusProperty, v);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Runtime.CompilerServices.StrongBox<double>> Offsets = [];
    /// <summary>Remembers how far a list was scrolled, so coming back from a page opened from it lands in the same place.</summary>
    public static readonly DependencyProperty KeepScrollProperty = DependencyProperty.RegisterAttached("KeepScroll", typeof(bool), typeof(Ui), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not ListBox l || e.NewValue is not true) return;
        l.Loaded += (_, _) => l.Dispatcher.InvokeAsync(() => { if (l.DataContext is { } d && Offsets.TryGetValue(d, out var at) && Scroller(l) is { } s) s.ScrollToVerticalOffset(at.Value); }, System.Windows.Threading.DispatcherPriority.Loaded);
        l.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, a) => { if (l.IsVisible && a.VerticalChange != 0 && l.DataContext is { } d) Offsets.AddOrUpdate(d, new(a.VerticalOffset)); }));
    }));
    private static ScrollViewer? Scroller(DependencyObject o)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if ((c as ScrollViewer ?? Scroller(c)) is { } s) return s; }
        return null;
    }
    public static bool GetKeepScroll(DependencyObject o) => (bool)o.GetValue(KeepScrollProperty);
    public static void SetKeepScroll(DependencyObject o, bool v) => o.SetValue(KeepScrollProperty, v);

    /// <summary>For a log that grows: stays at the newest line until the user scrolls up.</summary>
    public static readonly DependencyProperty StickToEndProperty = DependencyProperty.RegisterAttached("StickToEnd", typeof(bool), typeof(Ui), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not ListBox l || e.NewValue is not true) return;
        var stick = true;
        l.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, a) =>
        {
            if (a.ExtentHeightChange == 0) stick = a.VerticalOffset + a.ViewportHeight >= a.ExtentHeight - 2;
            else if (stick) (a.OriginalSource as ScrollViewer)?.ScrollToEnd();
        }));
    }));
    public static bool GetStickToEnd(DependencyObject o) => (bool)o.GetValue(StickToEndProperty);
    public static void SetStickToEnd(DependencyObject o, bool v) => o.SetValue(StickToEndProperty, v);

    public static bool ReduceMotion { get; set; }
}

/// <summary>A stroked line icon from Themes/Icons.xaml, drawn on a 24-unit grid.</summary>
public sealed class Icon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(Icon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(nameof(Foreground), typeof(Brush), typeof(Icon), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FilledProperty = DependencyProperty.Register(nameof(Filled), typeof(bool), typeof(Icon), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public string? Kind { get => (string?)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool Filled { get => (bool)GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Kind) || TryFindResource("Icon." + Kind) is not Geometry g) return;
        var s = Math.Min(ActualWidth, ActualHeight) / 24;
        if (s <= 0) return;
        // Keep the stroke near 1.6 px at small sizes so icons stay crisp, and let it grow gently when large.
        var pen = new Pen(Foreground, Math.Max(1.5, 1.75 * s) / s) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new TranslateTransform((ActualWidth - 24 * s) / 2, (ActualHeight - 24 * s) / 2));
        dc.PushTransform(new ScaleTransform(s, s));
        dc.DrawGeometry(Filled ? Foreground : null, pen, g);
        dc.Pop(); dc.Pop();
    }
}

/// <summary>Loads images off the UI thread, decoded at display size, with a small cache so scrolling a big library stays smooth.</summary>
public static class ImageLoader
{
    private static readonly ConcurrentDictionary<(string, int), WeakReference<ImageSource>> Cache = new();
    // Pictures on screen are held by the screen itself. This only keeps the last few, by size, so going back is instant.
    private static readonly Queue<(ImageSource Image, long Bytes)> Recent = new();
    private static long _held;
    public static long KeepBytes { get; set; } = 16L << 20;
    public static void Forget()
    {
        lock (Recent) { Recent.Clear(); _held = 0; }
        foreach (var k in Cache.Where(c => !c.Value.TryGetTarget(out _)).Select(c => c.Key).ToList()) Cache.TryRemove(k, out _);
    }
    private static readonly SemaphoreSlim Gate = new(4);
    public static HttpClient? Http { get; set; }
    public static Func<string, ImageSource?>? ExeIcon { get; set; }
    public static Func<string, int, ImageSource?>? VideoPicture { get; set; }

    public static ImageSource? TryCached(string path, int width) => Cache.TryGetValue((path, width), out var w) && w.TryGetTarget(out var i) ? i : null;

    public static async Task<ImageSource?> LoadAsync(string path, int width, CancellationToken ct = default)
    {
        if (TryCached(path, width) is { } hit) return hit;
        await Gate.WaitAsync(ct);
        try
        {
            var img = await Task.Run(async () =>
            {
                try
                {
                    byte[] bytes;
                    if (path.StartsWith("data:", StringComparison.Ordinal)) bytes = Convert.FromBase64String(path[(path.IndexOf(',') + 1)..]);
                    else if (path.IndexOf("!/", StringComparison.Ordinal) is > 0 and var bang)
                    {
                        // A picture inside a mod or pack file.
                        using var fs = new FileStream(path[..bang], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Read);
                        if (zip.GetEntry(path[(bang + 2)..]) is not { Length: < 8 * 1024 * 1024 } entry) return null;
                        using var from = entry.Open();
                        using var to = new MemoryStream();
                        from.CopyTo(to);
                        bytes = to.ToArray();
                    }
                    else if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        var kept = Kept(path);
                        if (kept is not null && File.Exists(kept)) return Decode(await File.ReadAllBytesAsync(kept, ct), width);
                        if (Http is null) return null;
                        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        limit.CancelAfter(12000);
                        using var r = await Http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                        if (!r.IsSuccessStatusCode || r.Content.Headers.ContentLength > 8 * 1024 * 1024) return null;
                        bytes = await r.Content.ReadAsByteArrayAsync(limit.Token);
                        var img = Decode(bytes, width); // only what turned out to be a picture is kept
                        if (kept is not null && bytes.Length < 2 * 1024 * 1024) Keep(kept, bytes);
                        return img;
                    }
                    else
                    {
                        var clean = path.Split(',')[0].Trim('"');
                        if (!File.Exists(clean)) return null;
                        if (Path.GetExtension(clean).ToLowerInvariant() is ".exe" or ".dll" or ".lnk") return ExeIcon?.Invoke(clean);
                        if (Path.GetExtension(clean).ToLowerInvariant() is ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" or ".wmv" or ".m4v") return VideoPicture?.Invoke(clean, width);
                        bytes = await File.ReadAllBytesAsync(clean, ct);
                    }
                    return Decode(bytes, width);
                }
                // A damaged or unsupported picture shows the fallback tile rather than an error.
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or HttpRequestException or OperationCanceledException or InvalidOperationException
                    or System.Runtime.InteropServices.COMException or OverflowException or FileFormatException or FormatException or InvalidDataException or DllNotFoundException) { return null; }
            }, ct);
            if (img is not null)
            {
                Cache[(path, width)] = new WeakReference<ImageSource>(img);
                var size = img is BitmapSource b ? (long)b.PixelWidth * b.PixelHeight * 4 : 64 * 1024;
                lock (Recent) { Recent.Enqueue((img, size)); _held += size; while (_held > KeepBytes && Recent.Count > 1) _held -= Recent.Dequeue().Bytes; }
            }
            return img;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Icons from the web, so a list that was seen before shows at once and without the internet.</summary>
    public static string? KeepFolder { get; set; }
    private const long KeepOnDisk = 48L << 20;
    private static int _added;
    private static string? Kept(string url) => KeepFolder is null ? null : Path.Combine(KeepFolder, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)))[..32]);
    private static void Keep(string file, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(KeepFolder!);
            var tmp = file + "." + Guid.NewGuid().ToString("N")[..6];
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, file, true);
            if (Interlocked.Increment(ref _added) % 100 != 1) return; // now and then, drop the oldest
            long sum = 0;
            foreach (var f in new DirectoryInfo(KeepFolder!).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc)) if ((sum += f.Length) > KeepOnDisk) f.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Most icons on Modrinth are WebP, which Windows can only show with an extra component that WPF does not reliably get.</summary>
    private static BitmapSource? WebP(byte[] b, int width)
    {
        if (b.Length < 16 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F' || b[8] != 'W' || b[9] != 'E' || b[10] != 'B' || b[11] != 'P') return null;
        using var data = SkiaSharp.SKData.CreateCopy(b);
        using var codec = SkiaSharp.SKCodec.Create(data) ?? throw new NotSupportedException("Not a readable WebP picture.");
        if (codec.Info.Width > 8192 || codec.Info.Height > 8192) throw new NotSupportedException("Picture too large.");
        var info = new SkiaSharp.SKImageInfo(codec.Info.Width, codec.Info.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        using var full = SkiaSharp.SKBitmap.Decode(codec, info) ?? throw new NotSupportedException("Not a readable WebP picture.");
        using var small = width > 0 && info.Width > width ? full.Resize(info.WithSize(width, Math.Max(1, info.Height * width / info.Width)), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear)) : null;
        var use = small ?? full;
        var s = BitmapSource.Create(use.Width, use.Height, 96, 96, PixelFormats.Pbgra32, null, use.GetPixels(), use.ByteCount, use.RowBytes);
        s.Freeze();
        return s;
    }

    public static BitmapSource Decode(byte[] bytes, int width)
    {
        if (WebP(bytes, width) is { } web) return web;
        using var ms = new MemoryStream(bytes);
        var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var best = frame.Frames.MaxBy(f => f.PixelWidth)!; // .ico files hold several sizes
        var w = best.PixelWidth;
        ms.Position = 0;
        if (frame is IconBitmapDecoder)
        {
            var c = new WriteableBitmap(best);
            c.Freeze();
            return c;
        }
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (width > 0 && w > width) b.DecodePixelWidth = width;
        b.StreamSource = ms;
        b.EndInit();
        b.Freeze();
        return b;
    }

    public static void Forget(string path) { foreach (var k in Cache.Keys.Where(k => k.Item1 == path)) Cache.TryRemove(k, out _); }
}

/// <summary>
/// Artwork with rounded corners. Without a picture it draws a quiet tile from the item's own icon or initials,
/// so games with no cover still look deliberate.
/// </summary>
public sealed class Artwork : FrameworkElement
{
    private static FrameworkPropertyMetadata Load(object? d) => new(d, FrameworkPropertyMetadataOptions.AffectsRender, (o, _) => ((Artwork)o).Reload());
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(Artwork), Load(null));
    public static readonly DependencyProperty IconSourceProperty = DependencyProperty.Register(nameof(IconSource), typeof(string), typeof(Artwork), Load(null));
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(Artwork), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double), typeof(Artwork), new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ShowTitleProperty = DependencyProperty.Register(nameof(ShowTitle), typeof(bool), typeof(Artwork), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty DimProperty = DependencyProperty.Register(nameof(Dim), typeof(double), typeof(Artwork), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public string? Source { get => (string?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public string? IconSource { get => (string?)GetValue(IconSourceProperty); set => SetValue(IconSourceProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public bool ShowTitle { get => (bool)GetValue(ShowTitleProperty); set => SetValue(ShowTitleProperty, value); }
    /// <summary>Shows the whole picture instead of filling the space.</summary>
    public bool Fit { get; set; }
    /// <summary>Darkens the left side so text on top stays readable over any picture.</summary>
    public double Dim { get => (double)GetValue(DimProperty); set => SetValue(DimProperty, value); }

    private ImageSource? _img, _icon;
    private int _gen, _width;

    public Artwork() { Loaded += (_, _) => Reload(); RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); }
    protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); if (Wanted() != _width) Reload(); }

    // Round up to coarse steps so a resize does not decode the same picture over and over.
    private int Wanted() => (int)(Math.Ceiling(Math.Max(ActualWidth, ActualHeight * 0.67) * VisualTreeHelper.GetDpi(this).DpiScaleX / 128) * 128);

    private async void Reload()
    {
        if (!IsLoaded || ActualWidth < 1) return;
        var gen = ++_gen;
        _width = Wanted();
        var (src, ico) = (Source, IconSource);
        _img = src is null ? null : ImageLoader.TryCached(src, _width);
        _icon = ico is null ? null : ImageLoader.TryCached(ico, 128);
        InvalidateVisual();
        try
        {
            if (_img is null && !string.IsNullOrEmpty(src))
            {
                var i = await ImageLoader.LoadAsync(src, _width);
                if (gen != _gen) return;
                _img = i;
                if (i is not null && !Ui.ReduceMotion) BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
                InvalidateVisual();
            }
            if (_img is null && _icon is null && !string.IsNullOrEmpty(ico))
            {
                var i = await ImageLoader.LoadAsync(ico, 128);
                if (gen != _gen) return;
                _icon = i;
                InvalidateVisual();
            }
        }
        catch (OperationCanceledException) { }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(0, 0, ActualWidth, ActualHeight);
        if (r.Width < 1 || r.Height < 1) return;
        dc.PushClip(new RectangleGeometry(r, Radius, Radius));
        if (_img is { } img)
        {
            // A banner cut down to a square tile would show only its middle, so it is shown whole.
            var whole = Fit || r.Width <= 80 && Math.Abs(r.Width - r.Height) < 1 && (img.Width > img.Height * 1.5 || img.Height > img.Width * 1.5);
            if (whole) dc.DrawRectangle((Brush)FindResource("Raised"), null, r);
            var k = whole ? Math.Min(r.Width / img.Width, r.Height / img.Height) : Math.Max(r.Width / img.Width, r.Height / img.Height);
            if (Fit) k = Math.Min(k, 2); // small pictures are not blown up into mush
            dc.DrawImage(img, new Rect((r.Width - img.Width * k) / 2, (r.Height - img.Height * k) / 2, img.Width * k, img.Height * k));
        }
        else
        {
            dc.DrawRectangle((Brush)FindResource("Raised"), null, r);
            if (r.Height > r.Width * 1.2 || r.Width > 300) Texture(dc, r);
            var size = Math.Min(r.Width, r.Height) * (ShowTitle ? 0.42 : 0.62);
            var cy = ShowTitle ? r.Height * 0.4 : r.Height / 2;
            if (_icon is { } ic) dc.DrawImage(ic, new Rect((r.Width - size) / 2, cy - size / 2, size, size));
            else if (Title.Length > 0)
            {
                var initials = string.Concat(Title.Split([' ', ':', '-'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).Select(w => char.ToUpper(w[0], CultureInfo.CurrentCulture)));
                var t = Write(initials, Math.Max(9, size * (ShowTitle ? 0.62 : 0.56)), "Text2", FontWeights.SemiBold, r.Width);
                dc.DrawText(t, new Point((r.Width - t.WidthIncludingTrailingWhitespace) / 2, cy - t.Height / 2));
            }
            if (ShowTitle && r.Width > 90)
            {
                var t = Write(Title, 13.5, "Text", FontWeights.SemiBold, r.Width - 24);
                t.TextAlignment = TextAlignment.Center; t.MaxLineCount = 3; t.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(t, new Point(12, r.Height * 0.72));
            }
        }
        if (Dim > 0) dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb((byte)(255 * Dim), 8, 10, 9), Color.FromArgb((byte)(90 * Dim), 8, 10, 9), 0), null, r);
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("Border"), 1), Rect.Inflate(r, -0.5, -0.5), Radius, Radius);
    }

    private void Texture(DrawingContext dc, Rect r)
    {
        var pen = new Pen((Brush)FindResource("Hover"), 1);
        for (var x = -r.Height; x < r.Width; x += 22) dc.DrawLine(pen, new Point(x, r.Height), new Point(x + r.Height, 0));
    }

    private FormattedText Write(string s, double size, string brush, FontWeight w, double max) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("FontDisplay"), FontStyles.Normal, w, FontStretches.Normal), size, (Brush)FindResource(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(1, max) };
}

public sealed class ToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public static bool Truthy(object? v) => v switch { null => false, bool b => b, string s => s.Length > 0, int i => i != 0, long l => l != 0, System.Collections.ICollection c => c.Count > 0, _ => true };
    public object Convert(object? v, Type t, object? p, CultureInfo c) => Truthy(v) != Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>For radio buttons bound to an enum or string.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c) => string.Equals(v?.ToString(), p?.ToString(), StringComparison.Ordinal);
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c)
    {
        if (v is not true || p is null) return Binding.DoNothing;
        return t.IsEnum ? Enum.Parse(t, p.ToString()!) : p;
    }
}

/// <summary>The layout every page shares. Fill gives the content the whole height, for pages whose list scrolls by itself.</summary>
public sealed class PageFrame : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(PageFrame));
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(PageFrame));
    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(nameof(Actions), typeof(object), typeof(PageFrame));
    public static readonly DependencyProperty ToolbarProperty = DependencyProperty.Register(nameof(Toolbar), typeof(object), typeof(PageFrame));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(bool), typeof(PageFrame));
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => (string?)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public object? Actions { get => GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
    public object? Toolbar { get => GetValue(ToolbarProperty); set => SetValue(ToolbarProperty, value); }
    public bool Fill { get => (bool)GetValue(FillProperty); set => SetValue(FillProperty, value); }
}

/// <summary>Shows one page at a time and fades the next one in with a small rise.</summary>
public sealed class PageHost : ContentControl
{
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (Ui.ReduceMotion || newContent is null) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var t = new TranslateTransform();
        RenderTransform = t;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }
}

/// <summary>Shows something only where there is room: visible when the bound width is at least the parameter.</summary>
public sealed class AtLeastConverter : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c) => v is double w && w >= double.Parse((string)p!, CultureInfo.InvariantCulture) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}
