using System.Windows;
using System.Windows.Media;
using SleekHub.Core.CounterStrike;

namespace SleekHub.App.Controls;

/// <summary>Draws a crosshair at rest, pixel for pixel as on a 1080 screen, or enlarged by whole steps.</summary>
public sealed class CrosshairView : FrameworkElement
{
    private static DependencyProperty Reg<T>(string n, T d) => DependencyProperty.Register(n, typeof(T), typeof(CrosshairView), new FrameworkPropertyMetadata(d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LookProperty = Reg<Crosshair?>(nameof(Look), null);
    public static readonly DependencyProperty ZoomProperty = Reg(nameof(Zoom), 1);
    public Crosshair? Look { get => (Crosshair?)GetValue(LookProperty); set => SetValue(LookProperty, value); }
    public int Zoom { get => (int)GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }

    public CrosshairView() { ClipToBounds = true; IsHitTestVisible = false; SnapsToDevicePixels = true; }

    protected override void OnRender(DrawingContext d)
    {
        if (Look is not { } c || !CrosshairLook.CanDraw(c)) return;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int Px(int v, int least = 0) => c.ScreenHeight == 1080 ? v : v == 0 ? 0 : Math.Max((int)Math.Round(v * 1080.0 / c.ScreenHeight, MidpointRounding.AwayFromZero), v < 0 ? int.MinValue : least);
        int t = Px(c.Thickness, 1), len = Px(c.Length, 1), gap = Px(c.Gap);
        double u = Zoom / dpi;
        // The middle sits on a whole screen pixel, or every edge would be blurred.
        double x = Math.Floor(ActualWidth * dpi / 2) / dpi, y = Math.Floor(ActualHeight * dpi / 2) / dpi;
        int a = -(t / 2), b = a + t;
        var bars = new List<Int32Rect>();
        if (len > 0 && t > 0)
        {
            bars.Add(new(a - gap - len, a, len, t));
            bars.Add(new(b + gap, a, len, t));
            if (!c.TStyle) bars.Add(new(a, a - gap - len, t, len));
            bars.Add(new(a, b + gap, t, len));
        }
        if (c.Dot && t > 0) bars.Add(new(a, a, t, t));
        Brush ink = new SolidColorBrush(Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue)), edge = new SolidColorBrush(Color.FromArgb(c.OutlineAlpha, c.OutlineRed, c.OutlineGreen, c.OutlineBlue));
        ink.Freeze(); edge.Freeze();
        void Fill(Brush br, int l, int tp, int w, int h) => d.DrawRectangle(br, null, new Rect(x + l * u, y + tp * u, w * u, h * u));
        if (c.Outline > 0)
            foreach (var r in bars)
            {
                Fill(edge, r.X - 1, r.Y - 1, r.Width + (c.Outline == 1 ? 2 : 1), 1);
                Fill(edge, r.X - 1, r.Y, 1, r.Height);
                if (c.Outline != 1) continue;
                Fill(edge, r.X + r.Width, r.Y, 1, r.Height);
                Fill(edge, r.X - 1, r.Y + r.Height, r.Width + 2, 1);
            }
        foreach (var r in bars) Fill(ink, r.X, r.Y, r.Width, r.Height);
    }
}

public static class CrosshairLook
{
    /// <summary>The square and quadrant shapes are drawn by the game in ways it does not describe, so they are not guessed at.</summary>
    public static bool CanDraw(Crosshair c) => c.Style is not (7 or Crosshair.StaticSquare or Crosshair.StaticQuadrant);
}
