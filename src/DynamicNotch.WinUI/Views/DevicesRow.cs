using System.Collections.Specialized;
using System.ComponentModel;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// Connected devices (bottom-right of the open notch): one battery indicator per device, right-aligned, newest on the far
/// right. Ring style: a small ring with the device glyph and its % beside it. Pill style: a small circle with just the
/// glyph, which widens on hover to show the % (its neighbours slide aside). Items pop in, leaving items fade and shrink
/// out in place, and the rest slide to their new slots with a spring (compositor Translation only, never layout per frame).
/// </summary>
public sealed class DevicesRow : Grid
{
    private sealed class Item
    {
        public required DeviceItemViewModel Vm;
        public required Grid Slot;
        public required Grid Body;
        public required ProgressIndicator Ring;
        public required CompSpring X;
    }

    private readonly List<Item> _items = new();

    public DevicesRow(DevicesViewModel vm)
    {
        Height = Math.Max(Theme.DeviceRingSize, Theme.DevicePillSize);
        HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var d in vm.Items) Add(d, animate: false);
        vm.Items.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var i in _items) Children.Remove(i.Slot);
                _items.Clear();
                foreach (var d in vm.Items) Add(d, animate: false);
            }
            if (e.OldItems != null)
                foreach (DeviceItemViewModel d in e.OldItems) Remove(d);
            if (e.NewItems != null)
                foreach (DeviceItemViewModel d in e.NewItems) Add(d, animate: true);
            Reflow();
        };
        Loaded += (_, _) => { ProgressIndicator.GlobalStyleChanged -= OnStyle; ProgressIndicator.GlobalStyleChanged += OnStyle; Reflow(); };
        Unloaded += (_, _) => ProgressIndicator.GlobalStyleChanged -= OnStyle;
        Reflow();
    }

    /// <summary>The indicator size for the current style (the pill's circle is a little smaller than the ring).</summary>
    private static double Size => ProgressIndicator.GlobalStyle == ProgressStyle.Pill ? Theme.DevicePillSize : Theme.DeviceRingSize;

    /// <summary>Space between two devices.</summary>
    private const double Gap = Theme.S2;

    /// <summary>An item's room: its resting width, plus the % it shows while hovered (pill style).</summary>
    private static double ItemWidth(Item i) => i.Ring.RestWidth + (i.Ring.IsHovered ? i.Ring.ExpandedExtra : 0);

    private void OnStyle(bool animate)
    {
        foreach (var i in _items) i.Ring.RingSize = Size;
        Reflow(animate);
    }

    private void Add(DeviceItemViewModel d, bool animate)
    {
        var ring = new ProgressIndicator
        {
            RingSize = Size,
            Thickness = Theme.DeviceRingThickness,
            Glyph = d.Glyph,
            Percent = d.RingPercent,
            CompactPill = true,
            HorizontalAlignment = HorizontalAlignment.Right, // a hovered pill widens to the left
            VerticalAlignment = VerticalAlignment.Center,
        };
        var body = new Grid { Background = Theme.TransparentBrush };
        body.Children.Add(ring);
        ToolTipService.SetToolTip(body, d.Tooltip);
        var slot = new Grid { HorizontalAlignment = HorizontalAlignment.Right };
        slot.Children.Add(body);
        Children.Add(slot);

        var visual = Anim.VisualOf(slot, translation: true);
        var (x, set) = Motions.Value(visual.Compositor, Motion.Reflow, 0, precision: 50);
        visual.StartAnimation("Translation", Anim.Expr(visual.Compositor, "Vector3(p.v, 0, 0)", ("p", set)));
        var item = new Item { Vm = d, Slot = slot, Body = body, Ring = ring, X = x };
        _items.Add(item);

        d.PropertyChanged += (_, e) => OnItemChanged(item, e);
        // Hovering a pill (or its % gaining a digit) changes its room: the devices to its left slide aside.
        ring.HoverChanged += _ => Reflow();
        ring.RestWidthChanged += () => Reflow();
        if (animate) body.Loaded += (_, _) => Motions.PopIn(body);
        slot.Width = ItemWidth(item);
        x.Snap(SlotX(item)); // new items appear in their slot
    }

    private void OnItemChanged(Item item, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DeviceItemViewModel.RingPercent):
                item.Ring.Percent = item.Vm.RingPercent;
                break;
            case nameof(DeviceItemViewModel.Tooltip):
                ToolTipService.SetToolTip(item.Body, item.Vm.Tooltip);
                break;
            case nameof(DeviceItemViewModel.IsLeaving) when item.Vm.IsLeaving:
                Motions.Leave(item.Body);
                Reflow(); // the others slide over right away
                break;
        }
    }

    private void Remove(DeviceItemViewModel d)
    {
        var item = _items.FirstOrDefault(i => i.Vm == d);
        if (item == null) return;
        _items.Remove(item);
        Children.Remove(item.Slot);
    }

    /// <summary>Slot offset from the right edge: the newest active item sits on the far right.</summary>
    private double SlotX(Item item)
    {
        var active = _items.Where(i => !i.Vm.IsLeaving).ToList();
        int index = active.IndexOf(item);
        if (index < 0) return item.X.Target; // leaving: stay put while fading out
        return -active.Skip(index + 1).Sum(i => ItemWidth(i) + Gap);
    }

    private void Reflow(bool animate = true)
    {
        var active = _items.Where(i => !i.Vm.IsLeaving).ToList();
        Width = Math.Max(1, active.Sum(ItemWidth) + Gap * Math.Max(0, active.Count - 1));
        foreach (var i in _items)
        {
            if (!i.Vm.IsLeaving) i.Slot.Width = Math.Max(1, ItemWidth(i));
            if (animate) i.X.SetTarget(SlotX(i), Motion.Reflow); else i.X.Snap(SlotX(i));
        }
    }
}
