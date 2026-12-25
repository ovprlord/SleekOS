using System.Windows;
using System.Windows.Media;

namespace SleekHub.App.Controls;

/// <summary>One stick of a controller, seen from above. The inner ring is what most games ignore.</summary>
public sealed class StickView : FrameworkElement
{
    private static DependencyProperty Reg<T>(string n, T d) => DependencyProperty.Register(n, typeof(T), typeof(StickView), new FrameworkPropertyMetadata(d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty XProperty = Reg(nameof(X), 0.0), YProperty = Reg(nameof(Y), 0.0), PressedProperty = Reg(nameof(Pressed), false);
    public double X { get => (double)GetValue(XProperty); set => SetValue(XProperty, value); }
    public double Y { get => (double)GetValue(YProperty); set => SetValue(YProperty, value); }
    public bool Pressed { get => (bool)GetValue(PressedProperty); set => SetValue(PressedProperty, value); }

    protected override void OnRender(DrawingContext d)
    {
        Brush B(string k) => (Brush)FindResource(k);
        var r = Math.Min(ActualWidth, ActualHeight) / 2 - 8;
        if (r <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        d.DrawEllipse(B("Raised"), new Pen(B("BorderStrong"), 1), c, r, r);
        d.DrawEllipse(null, new Pen(B("BorderStrong"), 1) { DashStyle = DashStyles.Dash }, c, r * .24, r * .24);
        d.DrawEllipse(B(Pressed ? "Warn" : "Accent"), null, new(c.X + X * r, c.Y - Y * r), 7, 7);
    }
}
