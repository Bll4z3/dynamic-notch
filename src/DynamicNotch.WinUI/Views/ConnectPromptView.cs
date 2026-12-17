using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// The Notch Link pairing prompt (an activity pill): a phone tile on the left, "Allow &lt;phone&gt; to connect?" above
/// the phone's model, and Deny / Allow on the right. Only the buttons answer; a click elsewhere on the pill does
/// nothing, so a stray click can't pair a phone. Same layout and motion as the sign-in code pill: the tile pops in, the
/// text rises in a beat later, the buttons fade in.
/// </summary>
public sealed class ConnectPromptView : Grid
{
    private readonly Border _tile = new();
    private readonly StackPanel _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new(), _subtitle = new();
    private readonly PillButton _allow, _deny;
    private readonly CompSpring _tileIn, _textIn, _buttonIn;
    private Activity? _current;
    private bool _answered;

    /// <summary>The user answered: the pill should go now. Carries the request key.</summary>
    public event Action<string>? DismissRequested;

    public ConnectPromptView()
    {
        Height = Theme.ActivitySignInCodeHeight;
        VerticalAlignment = VerticalAlignment.Top;
        Background = Theme.TransparentBrush;
        var c = Anim.VisualOf(this).Compositor;

        var row = new Grid { Margin = new Thickness(Theme.S3, 0, Theme.S3, 0) };
        foreach (var w in new[] { GridLength.Auto, Theme.GapS3, new GridLength(1, GridUnitType.Star), Theme.GapS3, GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Children.Add(row);

        // ---- Phone tile ----
        double tile = Theme.SignInCodeTileSize;
        _tile.Width = _tile.Height = tile;
        _tile.CornerRadius = new CornerRadius(tile * 0.3);
        _tile.Background = Theme.TileBrush;
        _tile.VerticalAlignment = VerticalAlignment.Center;
        _tile.IsHitTestVisible = false;
        _tile.Child = new VectorIcon
        {
            Data = Icons.Phone, Size = Theme.IconMedium, Foreground = Theme.AccentBrush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(_tile);

        // ---- "Allow … to connect?" · model ----
        _title.FontFamily = Theme.FontSemiBold;
        _title.FontWeight = FontWeights.SemiBold;
        _title.FontSize = Theme.FontBody;
        _title.Foreground = Theme.PrimaryText;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.TextWrapping = TextWrapping.NoWrap;
        _title.IsHitTestVisible = false;
        _subtitle.FontSize = Theme.FontCaption + 1;
        _subtitle.Foreground = Theme.SecondaryText;
        _subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _subtitle.TextWrapping = TextWrapping.NoWrap;
        _subtitle.IsHitTestVisible = false;
        _text.Children.Add(_title);
        _text.Children.Add(_subtitle);
        SetColumn(_text, 2);
        row.Children.Add(_text);

        // ---- Deny · Allow ----
        _deny = new PillButton(null, "Deny", quiet: true) { VerticalAlignment = VerticalAlignment.Center };
        _allow = new PillButton(Icons.Check, "Allow") { VerticalAlignment = VerticalAlignment.Center, Margin = Theme.GapLeftS2 };
        _deny.Click += () => Answer(false);
        _allow.Click += () => Answer(true);
        _buttons.Children.Add(_deny);
        _buttons.Children.Add(_allow);
        SetColumn(_buttons, 4);
        row.Children.Add(_buttons);

        // ---- Motion (compositor springs) ----
        (_tileIn, var tileSet) = Motions.Value(c, Motion.Pop, 1);
        var tv = Anim.VisualOf(_tile);
        tv.CenterPoint = new Vector3((float)tile / 2, (float)tile / 2, 0);
        tv.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.72 + 0.28 * p.v, 0.72 + 0.28 * p.v, 1)", ("p", tileSet)));
        tv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v * 1.6, 0, 1)", ("p", tileSet)));
        (_textIn, var textSet) = Motions.Value(c, Motion.FadeIn, 1);
        var xv = Anim.VisualOf(_text, translation: true);
        xv.StartAnimation("Opacity", Anim.Expr(c, Anim.Fade("p.v"), ("p", textSet)));
        xv.StartAnimation("Translation", Anim.Expr(c, "Vector3((1 - p.v) * -10, (1 - p.v) * 4, 0)", ("p", textSet)));
        (_buttonIn, var buttonSet) = Motions.Value(c, Motion.FadeIn, 1);
        var bv = Anim.VisualOf(_buttons, translation: true);
        bv.StartAnimation("Opacity", Anim.Expr(c, Anim.Fade("p.v"), ("p", buttonSet)));
        var rise = Anim.Expr(c, "Vector3(0, (1 - p.v) * R, 0)", ("p", buttonSet));
        rise.SetScalarParameter("R", (float)Motion.ActivityRise);
        bv.StartAnimation("Translation", rise);
    }

    /// <summary>Shows the request in <paramref name="a"/> (Title = phone name, Subtitle = model, Key = request key).</summary>
    public void Apply(Activity a, bool fresh)
    {
        _current = a;
        _answered = false;
        string name = string.IsNullOrWhiteSpace(a.Title) ? "a phone" : a.Title;
        _title.Text = $"Allow {name} to connect?";
        _subtitle.Text = string.IsNullOrWhiteSpace(a.Subtitle) ? "Notch Link pairing" : $"Notch Link pairing · {a.Subtitle}";
        ToolTipService.SetToolTip(_title, _title.Text);
        if (fresh) { _tileIn.Snap(0); _textIn.Snap(0); _buttonIn.Snap(0); }
        else Enter();
    }

    /// <summary>Staggered entrance: the tile pops in, the text rises beside it, the buttons fade in.</summary>
    public void Enter()
    {
        if (!Anim.Enabled) { _tileIn.Snap(1); _textIn.Snap(1); _buttonIn.Snap(1); return; }
        _tileIn.Snap(0);
        _tileIn.SetTarget(1, Motion.Pop);
        _textIn.Snap(0);
        _textIn.SetTarget(1, Motion.FadeIn, Motion.ActivityStaggerMs * 2 / 1000.0 * Motion.StaggerScale);
        _buttonIn.Snap(0);
        _buttonIn.SetTarget(1, Motion.FadeIn, Motion.ActivityStaggerMs * 3 / 1000.0 * Motion.StaggerScale);
    }

    private void Answer(bool allow)
    {
        if (_current == null || _answered) return;
        _answered = true;
        _current.OnDecide?.Invoke(allow);
        if (_current.Key is { } key) DismissRequested?.Invoke(key);
    }
}
