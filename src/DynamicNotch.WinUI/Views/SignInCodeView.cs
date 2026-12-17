using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace DynamicNotch.Views;

/// <summary>
/// The sign-in code activity pill: a key tile on the left, the sender above the code in large tabular digits
/// ("482 913"), and a Copy button on the right. Copy (or a click anywhere on the pill) puts the code on the clipboard
/// kept out of clipboard history; the button turns into "Copied" and the pill goes away a moment later. With "Blur code
/// until hover" (<see cref="Activity.On"/>) a compositor blur sits over the digits and fades away while the pointer is
/// on the pill. Motion matches Next song: the tile pops in, the text rises in a beat later, the button fades in.
/// </summary>
public sealed class SignInCodeView : Grid
{
    private readonly Border _tile = new(), _blurHost = new() { IsHitTestVisible = false };
    private readonly Grid _codeHost = new();
    private readonly StackPanel _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sender = new(), _code = new();
    private readonly PillButton _copy;
    private readonly CompSpring _tileIn, _textIn, _buttonIn, _blurShown;
    private readonly DispatcherQueueTimer _dismiss;
    private SpriteVisual? _blurSprite;
    private bool _blurFailed, _blurOn, _over, _copied;
    private Activity? _current;

    /// <summary>The pill should go now (after "Copied"); carries the code it was showing.</summary>
    public event Action<string>? DismissRequested;

    public SignInCodeView()
    {
        Height = Theme.ActivitySignInCodeHeight;
        VerticalAlignment = VerticalAlignment.Top;
        Background = Theme.TransparentBrush;
        var c = Anim.VisualOf(this).Compositor;

        var row = new Grid { Margin = new Thickness(Theme.S3, 0, Theme.S3, 0) };
        foreach (var w in new[] { GridLength.Auto, Theme.GapS3, new GridLength(1, GridUnitType.Star), Theme.GapS3, GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Children.Add(row);

        // ---- Key tile ----
        double tile = Theme.SignInCodeTileSize;
        _tile.Width = _tile.Height = tile;
        _tile.CornerRadius = new CornerRadius(tile * 0.3);
        _tile.Background = Theme.TileBrush;
        _tile.VerticalAlignment = VerticalAlignment.Center;
        _tile.IsHitTestVisible = false;
        _tile.Child = new VectorIcon
        {
            Data = Icons.Key, Size = Theme.IconMedium, Foreground = Theme.AccentBrush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(_tile);

        // ---- Sender · code ----
        _sender.FontSize = Theme.FontCaption + 1;
        _sender.Foreground = Theme.SecondaryText;
        _sender.TextTrimming = TextTrimming.CharacterEllipsis;
        _sender.TextWrapping = TextWrapping.NoWrap;
        _sender.IsHitTestVisible = false;
        _code.FontFamily = Theme.FontBold;
        _code.FontWeight = FontWeights.Bold;
        _code.FontSize = Theme.FontSignInCode;
        _code.CharacterSpacing = 60;
        _code.Foreground = Theme.PrimaryText;
        _code.TextWrapping = TextWrapping.NoWrap;
        _code.LineHeight = Theme.FontSignInCode + 4;
        _code.IsHitTestVisible = false;
        Typography.SetNumeralAlignment(_code, FontNumeralAlignment.Tabular);
        Typography.SetNumeralStyle(_code, FontNumeralStyle.Lining);
        _codeHost.HorizontalAlignment = HorizontalAlignment.Left;
        _codeHost.Children.Add(_code);
        _codeHost.Children.Add(_blurHost); // drawn over the digits
        _text.Children.Add(_sender);
        _text.Children.Add(_codeHost);
        SetColumn(_text, 2);
        row.Children.Add(_text);

        // ---- Copy ----
        _copy = new PillButton(Icons.Copy, "Copy") { VerticalAlignment = VerticalAlignment.Center };
        _copy.Click += OnCopy;
        SetColumn(_copy, 4);
        row.Children.Add(_copy);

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
        var bv = Anim.VisualOf(_copy, translation: true);
        bv.StartAnimation("Opacity", Anim.Expr(c, Anim.Fade("p.v"), ("p", buttonSet)));
        var rise = Anim.Expr(c, "Vector3(0, (1 - p.v) * R, 0)", ("p", buttonSet));
        rise.SetScalarParameter("R", (float)Motion.ActivityRise);
        bv.StartAnimation("Translation", rise);
        (_blurShown, var blurSet) = Motions.Value(c, Motion.FadeIn, 0);
        Anim.VisualOf(_blurHost).StartAnimation("Opacity", Anim.Expr(c, Anim.Fade("p.v"), ("p", blurSet)));

        _dismiss = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _dismiss.IsRepeating = false;
        _dismiss.Interval = TimeSpan.FromMilliseconds(Motion.SignInCodeCopiedMs);
        _dismiss.Tick += (_, _) => { _dismiss.Stop(); if (_current?.Value is { } code) DismissRequested?.Invoke(code); };

        PointerEntered += (_, _) => { _over = true; UpdateBlur(); };
        PointerExited += (_, _) => { _over = false; UpdateBlur(); };
        PointerCanceled += (_, _) => { _over = false; UpdateBlur(); };
    }

    /// <summary>Shows the code in <paramref name="a"/> (Title = sender, Value = code, On = blur until hover).</summary>
    public void Apply(Activity a, bool fresh)
    {
        _current = a;
        _copied = false;
        _dismiss.Stop();
        _copy.SetContent(Icons.Copy, "Copy");
        _sender.Text = string.IsNullOrWhiteSpace(a.Title) ? "Sign-in code" : a.Title;
        _blurOn = a.On;
        if (_blurOn) EnsureBlur();
        ShowCode();
        _blurShown.Snap(_blurOn && !_over && !_blurFailed ? 1 : 0);
        if (fresh) { _tileIn.Snap(0); _textIn.Snap(0); _buttonIn.Snap(0); }
        else Enter();
    }

    /// <summary>Staggered entrance: the tile pops in, the code rises beside it, the button fades in.</summary>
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

    private void OnCopy()
    {
        if (_current == null || _copied) return;
        _current.OnClick?.Invoke(); // copies (SignInCodeService.CopyCode)
        _copied = true;
        _copy.SetContent(Icons.Check, "Copied");
        _dismiss.Stop();
        _dismiss.Start();
    }

    /// <summary>The digits, grouped; masked when the blur is wanted but the compositor blur isn't available.</summary>
    private void ShowCode()
    {
        string code = _current?.Value ?? "";
        bool mask = _blurOn && _blurFailed && !_over;
        _code.Text = mask ? new string(OtpExtractor.Group(code).Select(ch => ch == ' ' ? ' ' : '•').ToArray()) : OtpExtractor.Group(code);
    }

    private void UpdateBlur()
    {
        if (!_blurOn) return;
        if (_blurFailed) { ShowCode(); return; }
        _blurShown.SetTarget(_over ? 0 : 1, _over ? Motion.FadeOut : Motion.FadeIn);
    }

    // Just past the digits: wider would cover the tile and the sender line above.
    private const float BlurPadX = 8, BlurPadY = 1;

    /// <summary>A sprite over the digits that blurs what's behind it (backdrop + Gaussian blur).</summary>
    private void EnsureBlur()
    {
        if (_blurSprite != null || _blurFailed) return;
        try
        {
            var c = Anim.VisualOf(this).Compositor;
            var effect = new GaussianBlurEffect
            {
                Name = "Blur",
                BlurAmount = 9f,
                BorderMode = EffectBorderMode.Soft, // the edges fade out instead of ending in a hard box
                Optimization = EffectOptimization.Balanced,
                Source = new CompositionEffectSourceParameter("backdrop"),
            };
            var brush = c.CreateEffectFactory(effect).CreateBrush();
            brush.SetSourceParameter("backdrop", c.CreateBackdropBrush());
            var sprite = c.CreateSpriteVisual();
            sprite.Brush = brush;
            ElementCompositionPreview.SetElementChildVisual(_blurHost, sprite);
            // A little wider than the digits, so their edges blur too.
            _codeHost.SizeChanged += (_, e) =>
            {
                sprite.Size = new Vector2((float)e.NewSize.Width + 2 * BlurPadX, (float)e.NewSize.Height + 2 * BlurPadY);
                sprite.Offset = new Vector3(-BlurPadX, -BlurPadY, 0);
            };
            sprite.Size = new Vector2((float)_codeHost.ActualWidth + 2 * BlurPadX, (float)_codeHost.ActualHeight + 2 * BlurPadY);
            sprite.Offset = new Vector3(-BlurPadX, -BlurPadY, 0);
            _blurSprite = sprite;
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            _blurFailed = true;
        }
    }
}
