using System.ComponentModel;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Views;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch;

/// <summary>
/// The clock is ONE element shared by the closed and the open notch. It lives in its own layer above both (never
/// re-parented, never hidden and re-shown) and is moved and scaled by the compositor from the closed notch's time slot to
/// the header's, on the shell's own timeline (the height's progress), so it arrives exactly as the shell lands and runs at
/// the display's refresh rate with no work on the UI thread.
/// <para>
/// The text is laid out once at the header's (larger) size and scaled down for the closed notch (font sizes 13 / 15: a
/// scale of ~0.87), so it stays crisp in both and nothing re-lays out while it moves. Both states use the same bold
/// weight, so there's no switch. The closed and header clocks stay in the layout only as invisible slot markers (they
/// give the two positions). With the date shown in the closed notch the two texts differ, so the shared clock steps aside
/// and the two slots show as before.
/// </para>
/// The closed notch's mini art fades out quickly (in the first ~12% of the open) and stays where it is.
/// </summary>
public sealed partial class NotchWindow
{
    private Canvas _clockLayer = null!;
    private CrossfadeText _sharedClock = null!;
    private CompositionPropertySet _clockK = null!;
    private CompSpring _clockHide = null!;

    private void BuildSharedClock()
    {
        var c = _shape.Compositor;
        _clockLayer = new Canvas { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _sharedClock = new CrossfadeText { IsHitTestVisible = false };
        _sharedClock.SetStyle(t => t.Style = (Style)Application.Current.Resources["HeaderTimeText"]);
        _sharedClock.Text = Vm.Status.TimeText;
        _clockLayer.Children.Add(_sharedClock);
        ContentRoot.Children.Add(_clockLayer); // above the closed and open content

        var k = _clockK = c.CreatePropertySet();
        foreach (var name in new[] { "cx", "cy", "ox", "oy", "t", "p" }) k.InsertScalar(name, 0);
        foreach (var name in new[] { "w", "h" }) k.InsertScalar(name, 1);
        k.InsertScalar("s", (float)(Theme.FontClock / Theme.FontHeaderClock));
        k.InsertScalar("act", 1);
        k.InsertScalar("morph", 1);
        k.InsertScalar("cvis", 1);
        k.InsertScalar("hold", 0); // 1: rest at the header spot (no flight; see ClaudeHoldsClosed)
        _clockHide = new CompSpring(k, "hh", Motion.FadeOut, 0); // 1 while a header pill is widened: the time steps aside (SetHeaderTextHidden)

        // Progress = the shell's: 0 closed .. 1 open ("p"); the clock's own "t" is off while a pill / activity has the notch,
        // and pinned at the header spot while the Claude strip has the closed notch ("hold").
        var p = c.CreateExpressionAnimation($"Clamp((N.H - {Anim.F(Theme.CollapsedHeight)}) / Max(1, N.Full - {Anim.F(Theme.CollapsedHeight)}), 0, 1)");
        p.SetReferenceParameter("N", _shape.Props);
        k.StartAnimation("p", p);
        var t = c.CreateExpressionAnimation("K.hold + (1 - K.hold) * K.act * K.p");
        t.SetReferenceParameter("K", k);
        k.StartAnimation("t", t);

        var v = Anim.VisualOf(_sharedClock, translation: true);
        ExpressionAnimation E(string expr)
        {
            var e = c.CreateExpressionAnimation(expr);
            e.SetReferenceParameter("K", k);
            e.SetReferenceParameter("L", Anim.VisualOf(CollapsedLayer));
            e.SetReferenceParameter("X", Anim.VisualOf(_frame.ContentElement));
            return e;
        }
        v.StartAnimation("Translation", E("Vector3(K.cx + (K.ox - K.cx) * K.t - K.w / 2, K.cy + (K.oy - K.cy) * K.t - K.h / 2, 0)"));
        v.StartAnimation("Scale", E("Vector3(K.s + (1 - K.s) * K.t, K.s + (1 - K.s) * K.t, 1)"));
        // Visible like the closed clock while closed and like the header clock once opening: the closed layer's fade-out
        // never dims it mid-move (the header side takes over in the first 15% of the open).
        // Held (Claude strip): it fades in at the header spot with the open, like the header's other items.
        v.StartAnimation("Opacity", E($"K.morph * Max(L.Opacity * K.cvis, X.Opacity * ((1 - K.hold) * {Anim.SmoothStep(0, 0.15, "K.t")} + K.hold * {Anim.SmoothStep(Motion.MatchedFadeFrom, Motion.MatchedFadeTo, "K.p")})) * (1 - Clamp(K.hh, 0, 1) * K.t)"));
        // The two slot clocks only mark positions while the shared one shows.
        Anim.VisualOf(CollapsedTime).StartAnimation("Opacity", E("1 - K.morph"));
        Anim.VisualOf(_frame.HeaderTime).StartAnimation("Opacity", E("(1 - K.morph) * (1 - Clamp(K.hh, 0, 1))"));
        // The mini art doesn't travel: it fades out quickly as the notch starts to open (and back in as it closes).
        Anim.VisualOf(MiniArt).StartAnimation("Opacity", E("1 - Clamp(K.t * 8, 0, 1)"));

        _sharedClock.SizeChanged += (_, e) =>
        {
            k.InsertScalar("w", (float)e.NewSize.Width);
            k.InsertScalar("h", (float)e.NewSize.Height);
            v.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
        };
        CollapsedTime.SizeChanged += (_, _) => MeasureClockSlots();
        _frame.HeaderTime.SizeChanged += (_, _) => MeasureClockSlots();
        _frame.LayoutUpdated += (_, _) => MeasureClockSlots(); // the header clock moves when the rings beside it show / hide
        CollapsedTime.Loaded += (_, _) => MeasureClockSlots();

        Vm.Status.PropertyChanged += OnClockText;
        UpdateClockMorph();
    }

    private void OnClockText(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModels.StatusViewModel.TimeText) or "" or null) _sharedClock.Text = Vm.Status.TimeText;
        if (e.PropertyName is nameof(ViewModels.StatusViewModel.TimeText) or nameof(ViewModels.StatusViewModel.CollapsedText) or "" or null) UpdateClockMorph();
    }

    /// <summary>The shared clock shows when both states show the same text (no date in the closed notch).</summary>
    private void UpdateClockMorph() =>
        _clockK.InsertScalar("morph", string.Equals(Vm.Status.CollapsedText, Vm.Status.TimeText, StringComparison.Ordinal) ? 1 : 0);

    /// <summary>Settings ▸ General ▸ Show clock (the closed notch only; the header always has it).</summary>
    private void SetClosedClockShown(bool shown) => _clockK?.InsertScalar("cvis", shown ? 1 : 0);

    /// <summary>Off while a pill or activity has the notch (the clock then stays in its closed slot, faded with it).</summary>
    private void UpdateClockActive() => _clockK?.InsertScalar("act", _state is NotchState.Pill or NotchState.Activity ? 0 : 1);

    private Windows.Foundation.Point _closedSlot, _openSlot;

    /// <summary>The two slots' centres, in the clock layer's coordinates (layout only: their resting places).</summary>
    private void MeasureClockSlots()
    {
        if (_clockLayer.XamlRoot == null || CollapsedTime.XamlRoot == null || _frame.HeaderTime.XamlRoot == null) return;
        try
        {
            var a = CollapsedTime.TransformToVisual(_clockLayer).TransformPoint(new Windows.Foundation.Point(CollapsedTime.ActualWidth / 2, CollapsedTime.ActualHeight / 2));
            var b = _frame.HeaderTime.TransformToVisual(_clockLayer).TransformPoint(new Windows.Foundation.Point(_frame.HeaderTime.ActualWidth / 2, _frame.HeaderTime.ActualHeight / 2));
            if (a == _closedSlot && b == _openSlot) return;
            _closedSlot = a;
            _openSlot = b;
            _clockK.InsertScalar("cx", (float)a.X);
            _clockK.InsertScalar("cy", (float)a.Y);
            _clockK.InsertScalar("ox", (float)b.X);
            _clockK.InsertScalar("oy", (float)b.Y);
        }
        catch { /* not in the tree yet */ }
    }
}
