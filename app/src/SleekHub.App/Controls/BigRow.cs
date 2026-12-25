using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SleekHub.App.Controls;

/// <summary>One long row of equally wide items that keeps the chosen one in the middle. Only items on screen exist as controls.</summary>
public sealed class BigRow : ListBox
{
    public double Step { get; set; } = 250;
    private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register("Offset", typeof(double), typeof(BigRow), new PropertyMetadata(0.0, (o, e) => ((BigRow)o)._scroll?.ScrollToHorizontalOffset((double)e.NewValue)));
    private ScrollViewer? _scroll;

    public BigRow() => SizeChanged += (_, _) => Centre(false);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _scroll = GetTemplateChild("Scroll") as ScrollViewer;
        Dispatcher.InvokeAsync(() => Centre(false), DispatcherPriority.Loaded);
    }
    protected override void OnSelectionChanged(SelectionChangedEventArgs e) { base.OnSelectionChanged(e); Dispatcher.InvokeAsync(() => Centre(true), DispatcherPriority.Loaded); }

    private void Centre(bool smooth)
    {
        if (_scroll is null || SelectedIndex < 0) return;
        // The row starts and ends with empty room, so the first and last item can sit in the middle too.
        var to = Math.Clamp(SelectedIndex * Step + Step / 2 + Padding.Left - ActualWidth / 2, 0, Math.Max(0, _scroll.ScrollableWidth));
        var from = _scroll.HorizontalOffset;
        BeginAnimation(OffsetProperty, null);
        if (!smooth || Ui.ReduceMotion || Math.Abs(to - from) > Step * 8) { SetValue(OffsetProperty, from); SetValue(OffsetProperty, to); return; }
        BeginAnimation(OffsetProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (Items.Count > 0) SelectedIndex = Math.Clamp(SelectedIndex + (e.Delta < 0 ? 1 : -1), 0, Items.Count - 1);
        e.Handled = true;
    }
}
