using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Xaml.Media;

namespace DynamicNotch;

/// <summary>
/// Live customisation on the notch (ThemeService): radius (the shape springs, the window region and hover
/// targets follow), border highlight and shadow, the album glow (on / intensity / colour source), the
/// collapsed visualiser style, notch scale / monitor, the collapsed notch's items and the
/// hover timings. Accent and tile radii reach the views through Theme's shared brushes and the radius walk.
/// </summary>
public sealed partial class NotchWindow
{
    private ThemeService? _theme;

    public void AttachTheme(ThemeService theme)
    {
        _theme = theme;
        theme.RegisterRoot(Root);
        theme.Changed += OnThemeChanged;
        ApplyTheme(ThemeService.Part.All, animate: false);
    }

    private void OnThemeChanged(ThemeService.Part parts) => ApplyTheme(parts, animate: true);

    private void ApplyTheme(ThemeService.Part parts, bool animate)
    {
        if (_theme == null) return;
        var s = _theme.Current;
        if (parts.HasFlag(ThemeService.Part.Radius))
        {
            _shape.SetRadius(Theme.CornerRadius, animate);
            UpdateHitArea();
            UpdateRegion();
        }
        if (parts.HasFlag(ThemeService.Part.Surface))
        {
            _shape.SetSurface(Theme.HighlightColor, Theme.ShadowOpacity);
            _frame?.SetNavigatorTint(s.NavigatorAccentTint);
        }
        if (parts.HasFlag(ThemeService.Part.Glow) || parts.HasFlag(ThemeService.Part.Accent))
        {
            UpdateGlowColor(animate);
            UpdateGlowLevel();
        }
        if (parts.HasFlag(ThemeService.Part.Visualizer))
        {
            Bars.Style = s.Visualizer;
            Bars.Colorful = s.VisualizerColor == "accent";
            UpdateState();
        }
        if (parts.HasFlag(ThemeService.Part.Layout)) PositionWindow();
        if (parts.HasFlag(ThemeService.Part.Motion)) _frame?.ApplyPageTransition(); // Page change: depth, slide or smooth
        if (parts.HasFlag(ThemeService.Part.Lyrics))
        {
            Vm.Lyrics.ApplySettings(s); // text size, word-by-word, sync offset, closed-notch line: all live
            ApplyTargets();
        }
        if (parts.HasFlag(ThemeService.Part.Collapsed))
        {
            NotchRing.Opacity = s.ShowBatteryRing ? 1 : 0;
            ApplyTargets(); // a pill battery widens the closed notch while it shows
            CollapsedTime.Opacity = s.ShowClock ? 1 : 0;
            SetClosedClockShown(s.ShowClock);
            ClockService.ClockFormat = s.ClockFormat;
            StatusViewModel.ShowDateCollapsed = s.ShowDate;
            Vm.Status.Refresh();
        }
        if (parts.HasFlag(ThemeService.Part.UsageRings)) ApplyUsageRings(animate);
        // Hover timings (Settings ▸ Customisation ▸ Behaviour) are read each time a timer starts
        // (HoverDelayMs / CollapseDelayMs below), so a change applies from the very next hover.
        // "Click to open notch" is read on each hover / click; re-apply so the hover lift follows it at once.
        if (parts.HasFlag(ThemeService.Part.Behaviour))
        {
            if (ClickToOpen) _expandTimer.Stop(); // a hover already counting down must not open it now
            ApplyTargets();
        }
    }

    /// <summary>How long the pointer rests on the notch before it opens (the user's setting).</summary>
    private double HoverDelayMs => _theme?.Current.HoverDelayMs ?? Motion.HoverExpandDelayMs;

    /// <summary>How long the notch stays open after the pointer leaves (the user's setting).</summary>
    private double CollapseDelayMs => _theme?.Current.CollapseDelayMs ?? Motion.HoverCollapseDelayMs;

    /// <summary>Settings ▸ Customisation ▸ Music-reactive glow (on by default).</summary>
    private bool MusicReactiveGlow => _theme?.Current.MusicReactiveGlow ?? true;

    /// <summary>Settings ▸ Customisation ▸ Click to open notch: hovering no longer opens it (off by default).</summary>
    private bool ClickToOpen => _theme?.Current.ClickToOpen == true;

    /// <summary>Glow brightness scaled by the Notch look settings (0 when the glow is off).</summary>
    private double GlowScale => _theme is { } t ? (t.Current.GlowEnabled ? t.Current.GlowIntensity : 0) : 1;

    /// <summary>The glow colour: the album's, or the accent when the glow follows the accent.</summary>
    private Windows.UI.Color GlowColorFor(Windows.UI.Color album) =>
        _theme?.Current.GlowSource == "accent" ? _theme.ChosenAccent() : album;

    /// <summary>The scale the notch is drawn at (Settings ▸ Customisation ▸ Notch look).</summary>
    private double NotchScale => _theme?.Current.NotchScale ?? 1;
    private bool UseMouseMonitor => _theme?.Current.Monitor == "mouse";

    private void ApplyNotchScale()
    {
        double s = NotchScale;
        Root.RenderTransform = s == 1 ? null : new ScaleTransform { ScaleX = s, ScaleY = s };
        _frame?.RelayoutNavigators(); // re-measured and re-placed without animating
    }
}
