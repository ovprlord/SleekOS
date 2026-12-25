using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SleekHub.App.Controls;

/// <summary>
/// Virtualising grid of equal-size cards. Columns stretch so rows always fill the width. Only visible rows exist as controls,
/// which keeps a library of thousands of games as quick as one of ten.
/// </summary>
public sealed class CardPanel : VirtualizingPanel, IScrollInfo
{
    public double MinCardWidth { get; set; } = 164;
    public double Gap { get; set; } = 18;
    /// <summary>Card height = width × Ratio + Extra (the text under the cover).</summary>
    public double Ratio { get; set; } = 1.5;
    public double Extra { get; set; } = 54;

    private int _cols = 1;
    private double _w, _h;
    private int Count => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    protected override Size MeasureOverride(Size avail)
    {
        var width = double.IsInfinity(avail.Width) ? 1000 : avail.Width;
        var height = double.IsInfinity(avail.Height) ? 800 : avail.Height;
        _cols = Math.Max(1, (int)((width + Gap) / (MinCardWidth + Gap)));
        _w = Math.Floor((width - Gap * (_cols - 1)) / _cols);
        _h = _w * Ratio + Extra;
        var rows = (Count + _cols - 1) / _cols;
        SetExtent(new Size(width, Math.Max(0, rows * (_h + Gap) - Gap + 4)), new Size(width, height));

        _ = InternalChildren; // the generator only exists after this has been touched
        var gen = ItemContainerGenerator;
        var first = Math.Max(0, (int)(VerticalOffset / (_h + Gap)) - 1) * _cols;
        var last = Math.Min(Count - 1, ((int)((VerticalOffset + height) / (_h + Gap)) + 2) * _cols - 1);

        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var idx = gen.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (idx >= first && idx <= last) continue;
            gen.Remove(new GeneratorPosition(i, 0), 1);
            RemoveInternalChildRange(i, 1);
        }
        if (Count > 0 && last >= first)
        {
            var pos = gen.GeneratorPositionFromIndex(first);
            var at = pos.Offset == 0 ? pos.Index : pos.Index + 1;
            using (gen.StartAt(pos, GeneratorDirection.Forward, true))
                for (var i = first; i <= last; i++, at++)
                {
                    if (gen.GenerateNext(out var isNew) is not UIElement child) break;
                    if (isNew)
                    {
                        if (at >= InternalChildren.Count) AddInternalChild(child); else InsertInternalChild(at, child);
                        gen.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(_w, _h));
                }
        }
        return new Size(width, double.IsInfinity(avail.Height) ? _extent.Height : height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var idx = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            InternalChildren[i].Arrange(new Rect(idx % _cols * (_w + Gap), idx / _cols * (_h + Gap) - VerticalOffset, _w, _h));
        }
        return final;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs a)
    {
        if (a.Action is System.Collections.Specialized.NotifyCollectionChangedAction.Reset) RemoveInternalChildRange(0, InternalChildren.Count);
        else if (a.Action is not System.Collections.Specialized.NotifyCollectionChangedAction.Add && a.ItemUICount > 0) RemoveInternalChildRange(a.Position.Index, a.ItemUICount);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int i) => SetVerticalOffset(i / _cols * (_h + Gap));

    // ---------- IScrollInfo ----------
    private Size _extent, _view;
    private void SetExtent(Size e, Size v)
    {
        if (e == _extent && v == _view) return;
        (_extent, _view) = (e, v);
        VerticalOffset = Math.Clamp(VerticalOffset, 0, Math.Max(0, e.Height - v.Height));
        ScrollOwner?.InvalidateScrollInfo();
    }
    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _view.Width;
    public double ViewportHeight => _view.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset { get; private set; }
    public void SetHorizontalOffset(double o) { }
    public void SetVerticalOffset(double o)
    {
        o = Math.Clamp(o, 0, Math.Max(0, _extent.Height - _view.Height));
        if (Math.Abs(o - VerticalOffset) < 0.1) return;
        VerticalOffset = o;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }
    public Rect MakeVisible(Visual v, Rect r)
    {
        if (v is not UIElement e || !IsAncestorOf(v)) return r;
        var top = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize));
        if (top.Top < 0) SetVerticalOffset(VerticalOffset + top.Top - 8);
        else if (top.Bottom > ViewportHeight) SetVerticalOffset(VerticalOffset + top.Bottom - ViewportHeight + 8);
        return r;
    }
    public void LineUp() => SetVerticalOffset(VerticalOffset - 48);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 48);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - 110);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + 110);
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight * 0.9);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight * 0.9);
    public void LineLeft() { } public void LineRight() { } public void PageLeft() { } public void PageRight() { } public void MouseWheelLeft() { } public void MouseWheelRight() { }
}
