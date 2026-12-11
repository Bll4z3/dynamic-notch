using System.ComponentModel;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using DynamicNotch.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace DynamicNotch;

/// <summary>
/// The activity pill host. Collapsed (or showing a notification pill), the notch itself springs into
/// the activity pill: the body morphs to the kind's width and <see cref="Theme.ActivityHeight"/>, and the
/// content fades and rises in once the shape is far enough along. Open, a slim twin appears at the
/// top of the notch (centred in the header) without moving the page. Hovering the pill keeps it up
/// (and lets the level track be dragged) instead of opening the notch; clicking it dismisses it.
/// </summary>
public sealed partial class NotchWindow
{
    private ActivityPillView _activityView = null!, _activityCompact = null!;
    private CompSpring _activityContent = null!, _compactShow = null!;
    private bool _hoverActivity;

    private void BuildActivity()
    {
        var c = _shape.Compositor;
        var n = _shape.Props;

        // Collapsed form: the notch body is the background.
        _activityView = new ActivityPillView(compact: false) { Width = Theme.ActivityWidthSlider };
        ActivityLayer.Children.Add(_activityView);
        ActivityLayer.Width = Theme.ActivityWidthSlider;
        ActivityLayer.Height = Theme.ActivityHeight;
        // "Next song" has its own layout (cover, label, title, artist over the blurred cover), in the same layer.
        _nextSongView = new NextSongView { Width = Theme.ActivityWidthNextSong, Visibility = Visibility.Collapsed };
        ActivityLayer.Children.Add(_nextSongView);
        // Sign-in codes: sender, the code and a Copy button (Views/SignInCodeView.cs), in the same layer.
        _signInCodeView = new SignInCodeView { Width = Theme.ActivityWidthSignInCode, Visibility = Visibility.Collapsed };
        _signInCodeView.DismissRequested += code => { if (Vm.Activity.Current is { Kind: ActivityKind.SignInCode } a && a.Key == code) Vm.Activity.Dismiss(); };
        ActivityLayer.Children.Add(_signInCodeView);
        // Notch Link pairing: "Allow <phone> to connect?" with Deny / Allow (Views/ConnectPromptView.cs), in the same layer.
        _connectPromptView = new ConnectPromptView { Width = Theme.ActivityWidthConnectRequest, Visibility = Visibility.Collapsed };
        _connectPromptView.DismissRequested += key => Vm.Activity.Withdraw(key);
        ActivityLayer.Children.Add(_connectPromptView);
        // Notch Link chat: a message from the phone while the notch is closed (Views/PhoneMessageView.cs), in the same layer.
        _phoneMessageView = new PhoneMessageView { Width = Theme.ActivityWidthPhoneMessage, Visibility = Visibility.Collapsed };
        ActivityLayer.Children.Add(_phoneMessageView);
        _activityContent = new CompSpring(n, "Act", Motion.Pop, 0);
        var lv = Anim.VisualOf(ActivityLayer);
        lv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(N.Act, 0, 1)", ("N", n)));
        var s = Anim.Expr(c, "Vector3(S + (1 - S) * Clamp(N.Act, 0, 1.1), S + (1 - S) * Clamp(N.Act, 0, 1.1), 1)", ("N", n));
        s.SetScalarParameter("S", (float)Motion.PillStartScale);
        lv.StartAnimation("Scale", s);
        ActivityLayer.SizeChanged += (_, e) => lv.CenterPoint = new Vector3((float)e.NewSize.Width / 2, 0, 0);
        // A pairing prompt only answers through its buttons: a click elsewhere must not dismiss it unanswered.
        ActivityLayer.Tapped += (_, e) => { e.Handled = true; if (!IsConnectRequestActivity) Vm.Activity.Click(); };
        BuildActivityBlur(c, n);

        // Open form: a slim capsule in the header's free centre.
        _activityCompact = new ActivityPillView(compact: true)
        {
            Width = Theme.ActivityCompactWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, Theme.ExpandedPadding.Top + (Theme.HeaderHeight - Theme.ActivityCompactHeight) / 2, 0, 0),
        };
        ExpandedLayer.Children.Add(_activityCompact);
        var (show, set) = Motions.Value(c, Motion.Pop, 0);
        _compactShow = show;
        var cv = Anim.VisualOf(_activityCompact, translation: true);
        cv.CenterPoint = new Vector3((float)Theme.ActivityCompactWidth / 2, (float)Theme.ActivityCompactHeight / 2, 0);
        cv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        cv.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.85 + 0.15 * p.v, 0.85 + 0.15 * p.v, 1)", ("p", set)));
        cv.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, (1 - p.v) * -6, 0)", ("p", set)));
        _activityCompact.IsHitTestVisible = false;
        _activityCompact.Tapped += (_, e) => { e.Handled = true; Vm.Activity.Click(); };
        _activityCompact.PointerEntered += (_, _) => Vm.Activity.Hold(true);
        _activityCompact.PointerExited += (_, _) => { if (!_activityCompact.Track.IsDragging) Vm.Activity.Hold(false); };

        _activityView.Track.HoverChanged += over => { if (!over && !_mouseOver) Vm.Activity.Hold(false); };
        Vm.Activity.Updated += OnActivityUpdated;
        Vm.Activity.PropertyChanged += OnActivityChanged;
    }

    // ---- Motion blur (docs/BLUR-PLAN.md Phase B) ----------------------------------------------------------------------
    // A layer riding on the activity layer (its child visual: it scales and fades with it), the layer's own size. It
    // follows the pill's reveal / hide (N.Act) and the three-block view's kind swap (its blocks' Opacity), the latter
    // only while that view is the one showing ("G.Blk"). Only reads the springs.
    private BlurLayer _activityBlur = null!;
    private Microsoft.UI.Composition.CompositionPropertySet _activityBlurGate = null!;

    private void BuildActivityBlur(Microsoft.UI.Composition.Compositor c, Microsoft.UI.Composition.CompositionPropertySet n)
    {
        _activityBlurGate = c.CreatePropertySet();
        _activityBlurGate.InsertScalar("Blk", 1);
        _activityBlur = new BlurLayer(c, "pill");
        var host = c.CreateContainerVisual();
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(ActivityLayer, host);
        _activityBlur.Attach(host);
        _activityBlur.SetBounds(Vector3.Zero, new Vector2((float)Theme.ActivityWidthSlider, (float)Theme.ActivityHeight));
        ActivityLayer.SizeChanged += (_, e) => _activityBlur.SetBounds(Vector3.Zero, new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height));
        var refs = new List<(string, Microsoft.UI.Composition.CompositionObject)> { ("N", n), ("G", _activityBlurGate) };
        var blocks = new List<string>();
        for (int i = 0; i < _activityView.BlockVisuals.Count; i++)
        {
            blocks.Add($"b{i}.Opacity");
            refs.Add(($"b{i}", _activityView.BlockVisuals[i]));
        }
        _activityBlur.Drive(BlurTerms.Activity("N", blocks, "G.Blk"), BlurTuning.Pill, refs.ToArray());
        _activityContent.Changed += ArmActivityBlur;
        foreach (var b in _activityView.BlockSprings)
            b.Changed += () => { if (_activityContent.Target > 0 || _activityContent.Value > 0.01) ArmActivityBlur(); };
    }

    /// <summary>Shows the pill's blur until the reveal / hide and the blocks' stagger have all settled.</summary>
    private void ArmActivityBlur()
    {
        double d = _activityContent.Model.RemainingDuration;
        foreach (var b in _activityView.BlockSprings) d = Math.Max(d, b.Model.RemainingDuration);
        if (d > 0.001) _activityBlur.Arm(d);
    }

    private NextSongView _nextSongView = null!;
    private SignInCodeView _signInCodeView = null!;
    private ConnectPromptView _connectPromptView = null!;
    private PhoneMessageView _phoneMessageView = null!;

    private double ActivityWidth() => Vm.Activity.Current is { } a ? ActivityPillView.WidthFor(a.Kind) : Theme.ActivityWidthSlider;
    private double ActivityHeight() => Vm.Activity.Current is { } a ? ActivityPillView.HeightFor(a.Kind) : Theme.ActivityHeight;
    private bool IsNextSongActivity => Vm.Activity.Current?.Kind == ActivityKind.NextSong;
    private bool IsSignInCodeActivity => Vm.Activity.Current?.Kind == ActivityKind.SignInCode;
    private bool IsConnectRequestActivity => Vm.Activity.Current?.Kind == ActivityKind.ConnectRequest;
    private bool IsPhoneMessageActivity => Vm.Activity.Current?.Kind == ActivityKind.PhoneMessage;

    private void OnActivityUpdated(Activity a, bool sameKind)
    {
        double w = ActivityPillView.WidthFor(a.Kind);
        ActivityLayer.Width = w;
        ActivityLayer.Height = ActivityPillView.HeightFor(a.Kind);
        _activityView.Width = w;
        // A new kind while the pill is already up: cross-morph (the shape re-targets in ApplyTargets).
        bool entering = _state != NotchState.Activity;
        bool song = a.Kind == ActivityKind.NextSong, code = a.Kind == ActivityKind.SignInCode, connect = a.Kind == ActivityKind.ConnectRequest;
        bool phone = a.Kind == ActivityKind.PhoneMessage;
        _activityView.Visibility = song || code || connect || phone ? Visibility.Collapsed : Visibility.Visible;
        _nextSongView.Visibility = song ? Visibility.Visible : Visibility.Collapsed;
        _signInCodeView.Visibility = code ? Visibility.Visible : Visibility.Collapsed;
        _connectPromptView.Visibility = connect ? Visibility.Visible : Visibility.Collapsed;
        _phoneMessageView.Visibility = phone ? Visibility.Visible : Visibility.Collapsed;
        _activityBlurGate.InsertScalar("Blk", song || code || connect || phone ? 0 : 1); // blur: the blocks count only while their view shows
        if (song) _nextSongView.Apply(a, entering || !sameKind);
        else if (code) _signInCodeView.Apply(a, entering);
        else if (connect) _connectPromptView.Apply(a, entering);
        else if (phone)
        {
            _phoneMessageView.Apply(a, entering || !sameKind);
            _activityCompact.Apply(a, sameKind, entering: _compactShow.Target < 1); // the open notch's slim twin (another page open)
        }
        else
        {
            _activityView.Apply(a, sameKind, entering);
            _activityCompact.Apply(a, sameKind, entering: _compactShow.Target < 1);
        }
        if (_state == NotchState.Activity && !sameKind) ApplyTargets();
        UpdateCompactActivity();
    }

    private void OnActivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ActivityViewModel.HasActivity)) return;
        if (!Vm.Activity.HasActivity) _hoverActivity = false;
        UpdateState();
        UpdateCompactActivity();
    }

    /// <summary>The slim twin is visible only while the notch is open and an activity is up.</summary>
    private void UpdateCompactActivity()
    {
        bool show = _state == NotchState.Expanded && Vm.Activity.HasActivity && !IsNextSongActivity && !IsSignInCodeActivity && !IsConnectRequestActivity; // the open player shows the song itself; a code or pairing prompt waits for the closed notch (it needs its buttons); a phone message shows here when another page is open
        if (show && _compactShow.Target < 1) _activityCompact.Enter();
        _compactShow.SetTarget(show ? 1 : 0, show ? Motion.Pop : Motion.FadeOut);
        // Hiding stops hit testing, so its PointerExited never comes: drop a hold it made (unless the collapsed pill holds it).
        if (!show && _activityCompact.IsHitTestVisible && !_hoverActivity && !_activityCompact.Track.IsDragging) Vm.Activity.Hold(false);
        _activityCompact.IsHitTestVisible = show;
    }

    /// <summary>Hovering the collapsed activity pill holds it (no expand); leaving releases it.</summary>
    private bool OnActivityPointerEntered()
    {
        if (_state != NotchState.Activity) return false;
        _hoverActivity = true;
        Vm.Activity.Hold(true);
        return true;
    }

    private void OnActivityPointerLeft()
    {
        // Always release when the pointer leaves the notch: the hold may have come from the slim pill in the open notch,
        // which can collapse (and stop hit-testing) under the pointer without ever raising its own "exited", and a hold
        // left on kept every later pill (Caps Lock, Next song) up until it was clicked.
        _hoverActivity = false;
        if (!_activityView.Track.IsDragging && !_activityCompact.Track.IsDragging) Vm.Activity.Hold(false);
    }
}
