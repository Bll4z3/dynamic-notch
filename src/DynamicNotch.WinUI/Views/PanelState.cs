using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// What a list area shows when it has no rows: loading (a small spinner and a line), empty (an icon and a line), or a
/// problem (an icon, the message and "Try again"). Used by the playlist panel's search results and playlists and by a
/// playlist's songs, so none of them is ever just a blank area. Each new state fades and rises in.
/// </summary>
public sealed class PanelState : StackPanel
{
    public enum Kind { None, Loading, Empty, Error }

    private readonly ProgressRing _ring = new() { Width = 20, Height = 20, IsIndeterminate = true, IsActive = false };
    private readonly VectorIcon _icon = new() { Size = 22 };
    private readonly TextBlock _text = new();
    private readonly PillButton _retry = new(Icons.Retry, "Try again", quiet: true) { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly CompSpring _show;
    private Kind _kind;
    private string _shown = "";

    public PanelState()
    {
        Spacing = Theme.S2 + 2;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        _ring.Foreground = Theme.MediaSecondaryText;
        _ring.HorizontalAlignment = HorizontalAlignment.Center;
        _icon.Foreground = Theme.MediaTertiaryText;
        _icon.HorizontalAlignment = HorizontalAlignment.Center;
        _text.Style = (Style)Application.Current.Resources["MediaSecondaryText"];
        _text.TextWrapping = TextWrapping.Wrap;
        _text.TextTrimming = TextTrimming.None;
        _text.TextAlignment = TextAlignment.Center;
        _text.HorizontalAlignment = HorizontalAlignment.Center;
        _text.MaxWidth = 400;
        _retry.Click += () => RetryClicked?.Invoke();
        Children.Add(_ring);
        Children.Add(_icon);
        Children.Add(_text);
        Children.Add(_retry);
        Visibility = Visibility.Collapsed;

        var c = Anim.VisualOf(this).Compositor;
        (_show, var set) = Motions.Value(c, Motion.FadeIn, 0);
        var v = Anim.VisualOf(this, translation: true);
        v.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        v.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, (1 - Clamp(p.v, 0, 1)) * 6, 0)", ("p", set)));
    }

    /// <summary>"Try again" was clicked (only offered for <see cref="Kind.Error"/> with retry).</summary>
    public event Action? RetryClicked;

    public Kind Current => _kind;

    /// <summary>Shows a state (<see cref="Kind.None"/> hides it). <paramref name="icon"/> defaults per kind.</summary>
    public void Show(Kind kind, string text = "", bool retry = false, string? icon = null)
    {
        string key = $"{kind}|{text}|{retry}|{icon}";
        if (key == _shown) return;
        bool rise = _kind != kind; // a new state rises in; the same kind with new text just swaps the line
        _shown = key;
        _kind = kind;
        if (kind == Kind.None)
        {
            _ring.IsActive = false;
            Visibility = Visibility.Collapsed;
            _show.Snap(0);
            return;
        }
        _ring.IsActive = kind == Kind.Loading;
        _ring.Visibility = kind == Kind.Loading ? Visibility.Visible : Visibility.Collapsed;
        _icon.Data = icon ?? (kind == Kind.Error ? Icons.Alert : Icons.Search);
        _icon.Visibility = kind == Kind.Loading ? Visibility.Collapsed : Visibility.Visible;
        _icon.Foreground = kind == Kind.Error ? Theme.MediaSecondaryText : Theme.MediaTertiaryText;
        _text.Text = text;
        _text.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _retry.Visibility = kind == Kind.Error && retry ? Visibility.Visible : Visibility.Collapsed;
        IsHitTestVisible = _retry.Visibility == Visibility.Visible;
        Visibility = Visibility.Visible;
        if (!Anim.Enabled) { _show.Snap(1); return; }
        if (rise) _show.Snap(0);
        _show.SetTarget(1, Motion.FadeIn);
    }
}
