using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ModManager;

public sealed class ObjectCardGridPanel : VirtualizingPanel, IScrollInfo
{
    // The card template uses single-line labels and fixed-height image and action areas.
    private const double RowHeight = 164;
    private const int BufferedRows = 1;
    private const double LineHeight = 16;
    private double offset;
    private int firstRealized;
    private int lastRealized = -1;

    protected override Size MeasureOverride(Size available)
    {
        var itemCount = ItemsControl.GetItemsOwner(this).Items.Count;
        var extent = itemCount * RowHeight;
        var viewport = double.IsFinite(available.Height) ? available.Height : extent;
        var width = double.IsFinite(available.Width) ? available.Width : 0;
        var nextOffset = Math.Clamp(offset, 0, Math.Max(0, extent - viewport));
        if (ExtentHeight != extent || ViewportHeight != viewport || ViewportWidth != width || offset != nextOffset)
        {
            ExtentHeight = extent;
            ViewportHeight = viewport;
            ViewportWidth = width;
            offset = nextOffset;
            ScrollOwner?.InvalidateScrollInfo();
        }

        var first = Math.Max(0, (int)(offset / RowHeight) - BufferedRows);
        var last = Math.Min(itemCount - 1, (int)Math.Ceiling((offset + viewport) / RowHeight) - 1 + BufferedRows);
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        for (var index = children.Count - 1; index >= 0; index--)
        {
            var position = new GeneratorPosition(index, 0);
            var itemIndex = generator.IndexFromGeneratorPosition(position);
            if (itemIndex >= first && itemIndex <= last)
                continue;

            if (generator is IRecyclingItemContainerGenerator recycling)
                recycling.Recycle(position, 1);
            else
                generator.Remove(position, 1);
            RemoveInternalChildRange(index, 1);
        }

        var start = generator.GeneratorPositionFromIndex(first);
        var childIndex = start.Index + (start.Offset == 0 ? 0 : 1);
        using (generator.StartAt(start, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
        {
            for (var index = first; index <= last; index++, childIndex++)
            {
                var child = (UIElement)generator.GenerateNext(out var newlyRealized);
                if (newlyRealized || VisualTreeHelper.GetParent(child) != this)
                {
                    InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(new Size(available.Width, RowHeight));
            }
        }

        firstRealized = first;
        lastRealized = last;
        return new Size(width, Math.Min(extent, viewport));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var top = firstRealized * RowHeight - offset;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(0, top, finalSize.Width, RowHeight));
            top += RowHeight;
        }
        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        if (args.ItemUICount > 0)
        {
            if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace)
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
            else if (args.Action == NotifyCollectionChangedAction.Move)
                RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
        }

        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        if (index * RowHeight < offset)
            SetVerticalOffset(index * RowHeight);
        else if ((index + 1) * RowHeight > offset + ViewportHeight)
            SetVerticalOffset((index + 1) * RowHeight - ViewportHeight);
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual == this || !IsAncestorOf(visual) || rectangle.IsEmpty)
            return Rect.Empty;

        var bounds = visual.TransformToAncestor(this).TransformBounds(rectangle);
        var oldOffset = offset;
        if (bounds.Bottom > ViewportHeight)
            SetVerticalOffset(offset + bounds.Bottom - ViewportHeight);
        else if (bounds.Top < 0)
            SetVerticalOffset(offset + bounds.Top);
        bounds.Offset(0, oldOffset - offset);
        bounds.Intersect(new Rect(0, 0, ViewportWidth, ViewportHeight));
        return bounds;
    }

    public void SetVerticalOffset(double value)
    {
        var next = Math.Clamp(value, 0, Math.Max(0, ExtentHeight - ViewportHeight));
        if (offset == next)
            return;
        offset = next;
        var first = Math.Max(0, (int)(offset / RowHeight) - BufferedRows);
        var last = Math.Min(ItemsControl.GetItemsOwner(this).Items.Count - 1,
            (int)Math.Ceiling((offset + ViewportHeight) / RowHeight) - 1 + BufferedRows);
        if (first == firstRealized && last == lastRealized)
            InvalidateArrange();
        else
            InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentHeight { get; private set; }
    public double ViewportHeight { get; private set; }
    public double VerticalOffset => offset;
    public double ExtentWidth => ViewportWidth;
    public double ViewportWidth { get; private set; }
    public double HorizontalOffset => 0;
    public ScrollViewer? ScrollOwner { get; set; }
    public void LineDown() => SetVerticalOffset(offset + LineHeight);
    public void LineUp() => SetVerticalOffset(offset - LineHeight);
    public void PageDown() => SetVerticalOffset(offset + ViewportHeight);
    public void PageUp() => SetVerticalOffset(offset - ViewportHeight);
    private double WheelHeight => SystemParameters.WheelScrollLines < 0
        ? ViewportHeight : SystemParameters.WheelScrollLines * LineHeight;
    public void MouseWheelDown() => SetVerticalOffset(offset + WheelHeight);
    public void MouseWheelUp() => SetVerticalOffset(offset - WheelHeight);
    public void SetHorizontalOffset(double value) { }
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
}
