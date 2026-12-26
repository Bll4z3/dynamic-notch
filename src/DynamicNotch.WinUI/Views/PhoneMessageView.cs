using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// A Notch Link message from the phone while the notch is closed (an activity pill): a phone tile on the left (with a
/// count when several arrived), the phone's name above a one-line preview, and "+N" when more came in. A click opens
/// the Phone page. Same layout and motion as the pairing prompt: the tile pops in, the text rises in a beat later; a
/// newer message updates the text in place.
/// </summary>
public sealed class PhoneMessageView : Grid
{
    private readonly Border _tile = new(), _count = new();
    private readonly TextBlock _countText = new();
    private readonly StackPanel _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new(), _preview = new();
    private readonly CompSpring _tileIn, _textIn;

    public PhoneMessageView()
    {
        Height = Theme.ActivitySignInCodeHeight;
        VerticalAlignment = VerticalAlignment.Top;
        Background = Theme.TransparentBrush;
        var c = Anim.VisualOf(this).Compositor;

        var row = new Grid { Margin = new Thickness(Theme.S3, 0, Theme.S4, 0) };
        foreach (var w in new[] { GridLength.Auto, Theme.GapS3, new GridLength(1, GridUnitType.Star) })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Children.Add(row);

        // ---- Phone tile (with the count badge) ----
        double tile = Theme.SignInCodeTileSize;
        var tileHost = new Grid { Width = tile, Height = tile, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _tile.CornerRadius = new CornerRadius(tile * 0.3);
        _tile.Background = Theme.TileBrush;
        _tile.Child = new VectorIcon
        {
            Data = Icons.Phone, Size = Theme.IconMedium, Foreground = Theme.AccentBrush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        tileHost.Children.Add(_tile);
        _count.MinWidth = 16;
        _count.Height = 16;
        _count.CornerRadius = new CornerRadius(8);
        _count.Background = Theme.AccentBrush;
        _count.BorderBrush = Theme.NotchBrush;
        _count.BorderThickness = new Thickness(1.5);
        _count.HorizontalAlignment = HorizontalAlignment.Right;
        _count.VerticalAlignment = VerticalAlignment.Top;
        _count.Margin = new Thickness(0, -4, -4, 0);
        _count.Padding = new Thickness(4, 0, 4, 0);
        _countText.FontSize = Theme.FontCaption - 2;
        _countText.FontFamily = Theme.FontBold;
        _countText.FontWeight = FontWeights.Bold;
        _countText.Foreground = Theme.OnAccentBrush;
        _countText.HorizontalAlignment = HorizontalAlignment.Center;
        _countText.VerticalAlignment = VerticalAlignment.Center;
        _count.Child = _countText;
        tileHost.Children.Add(_count);
        row.Children.Add(tileHost);

        // ---- Phone name · preview ----
        _title.FontFamily = Theme.FontSemiBold;
        _title.FontWeight = FontWeights.SemiBold;
        _title.FontSize = Theme.FontBody;
        _title.Foreground = Theme.PrimaryText;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.TextWrapping = TextWrapping.NoWrap;
        _preview.FontSize = Theme.FontCaption + 1;
        _preview.Foreground = Theme.SecondaryText;
        _preview.TextTrimming = TextTrimming.CharacterEllipsis;
        _preview.TextWrapping = TextWrapping.NoWrap;
        _text.IsHitTestVisible = false;
        _text.Children.Add(_title);
        _text.Children.Add(_preview);
        SetColumn(_text, 2);
        row.Children.Add(_text);

        // ---- Motion (compositor springs) ----
        (_tileIn, var tileSet) = Motions.Value(c, Motion.Pop, 1);
        var tv = Anim.VisualOf(tileHost);
        tv.CenterPoint = new Vector3((float)tile / 2, (float)tile / 2, 0);
        tv.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.72 + 0.28 * p.v, 0.72 + 0.28 * p.v, 1)", ("p", tileSet)));
        tv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v * 1.6, 0, 1)", ("p", tileSet)));
        (_textIn, var textSet) = Motions.Value(c, Motion.FadeIn, 1);
        var xv = Anim.VisualOf(_text, translation: true);
        xv.StartAnimation("Opacity", Anim.Expr(c, Anim.Fade("p.v"), ("p", textSet)));
        xv.StartAnimation("Translation", Anim.Expr(c, "Vector3((1 - p.v) * -10, (1 - p.v) * 4, 0)", ("p", textSet)));
    }

    /// <summary>Title = phone name, Subtitle = preview, Level = how many unread arrived (the count badge from 2).</summary>
    public void Apply(Activity a, bool fresh)
    {
        _title.Text = string.IsNullOrWhiteSpace(a.Title) ? "Phone" : a.Title;
        _preview.Text = a.Subtitle ?? "";
        int count = (int)(a.Level ?? 1);
        _countText.Text = count > 99 ? "99+" : count.ToString();
        _count.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (fresh) { _tileIn.Snap(0); _textIn.Snap(0); }
        else if (!Motion.LowPower && Anim.Enabled)
        {
            // A newer message in place: the text dips and rises again.
            _textIn.Snap(0.4);
            _textIn.SetTarget(1, Motion.FadeIn);
        }
    }

    /// <summary>Staggered entrance: the tile pops in, the text rises beside it.</summary>
    public void Enter()
    {
        if (!Anim.Enabled) { _tileIn.Snap(1); _textIn.Snap(1); return; }
        _tileIn.Snap(0);
        _tileIn.SetTarget(1, Motion.Pop);
        _textIn.Snap(0);
        _textIn.SetTarget(1, Motion.FadeIn, Motion.ActivityStaggerMs * 2 / 1000.0 * Motion.StaggerScale);
    }
}
