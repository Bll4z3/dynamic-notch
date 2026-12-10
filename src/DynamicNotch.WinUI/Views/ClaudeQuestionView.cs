using DynamicNotch.Animation;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VirtualKey = Windows.System.VirtualKey;

namespace DynamicNotch.Views;

/// <summary>
/// The body of the prompt card for Claude's multiple-choice questions (AskUserQuestion): the question, its options as
/// tappable cards (radio for one answer, ticks for several), the chosen option's preview, and a box to type your own
/// answer. With 2–4 questions, chips along the top show each one (ticked once answered) and switch between them. Picking
/// is never final: the card's Submit sends everything (<see cref="Answers"/>). Values are in <see cref="ClaudeMotion"/>.
/// </summary>
public sealed class ClaudeQuestionView : UserControl
{
    private readonly StackPanel _root = new();
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = Theme.S1 + 2 };
    private readonly TextBlock _text = new(), _hint = new();
    private readonly Grid _options = new() { ColumnSpacing = Theme.S2, RowSpacing = Theme.S2 };
    private readonly Border _previewBox = new();
    private readonly TextBlock _preview = new();
    private readonly TextBox _own;
    private IReadOnlyList<ClaudeQuestion> _questions = Array.Empty<ClaudeQuestion>();
    private List<HashSet<string>> _picked = new();
    private List<string> _typed = new();
    private int _index;
    private bool _syncing;

    // The question's own part (text, hint, options, preview): it slides in from the side it comes from on a switch.
    private readonly StackPanel _body = new();
    private readonly CompSpring _bodyO, _bodyX;
    // The chips sit on a layer with a pill behind the current one that glides between chips.
    private readonly Grid _chipLayer = new();
    private readonly ClaudeGlidePill _chipPill = new(ClaudeMotion.QuestionChipHeight)
    {
        FillColor = () => Theme.CardHoverBrush.Color,
        StrokeColor = () => Theme.CardBorderBrush.Color,
    };
    /// <summary>The option just picked: its mark pops in when the options are rebuilt.</summary>
    private string? _justPicked;

    public ClaudeQuestionView()
    {
        Content = _root;
        _chipLayer.Margin = new Thickness(0, Theme.S2, 0, 0);
        _chipLayer.Height = ClaudeMotion.QuestionChipHeight;
        _chipPill.VerticalAlignment = VerticalAlignment.Top;
        _chips.HorizontalAlignment = HorizontalAlignment.Left;
        _chipLayer.Children.Add(_chipPill);
        _chipLayer.Children.Add(_chips);
        _chips.LayoutUpdated += (_, _) => MoveChipPill(animate: true);
        _root.Children.Add(_chipLayer);
        _root.Children.Add(_body);
        var bv = Anim.VisualOf(_body, translation: true);
        var bc = bv.Compositor;
        var bp = bc.CreatePropertySet();
        _bodyO = new CompSpring(bp, "o", Motion.FadeIn, 1);
        _bodyX = new CompSpring(bp, "x", Motion.FadeIn, 0, precision: 10);
        bv.StartAnimation("Opacity", Anim.Expr(bc, "Clamp(p.o, 0, 1)", ("p", bp)));
        bv.StartAnimation("Translation", Anim.Expr(bc, "Vector3(p.x, 0, 0)", ("p", bp)));
        _text.FontFamily = Theme.FontSemiBold;
        _text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _text.FontSize = Theme.FontBody;
        _text.Foreground = Theme.PrimaryText;
        _text.TextWrapping = TextWrapping.Wrap;
        _text.Margin = new Thickness(0, Theme.S2 + 2, 0, 0);
        _body.Children.Add(_text);
        _hint.Style = PhonePage.StyleOf("CaptionText");
        _hint.Foreground = Theme.TertiaryText;
        _hint.Margin = new Thickness(0, 2, 0, 0);
        _body.Children.Add(_hint);
        _options.Margin = new Thickness(0, Theme.S2, 0, 0);
        _options.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _options.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.Children.Add(_options);

        _preview.FontFamily = Theme.MonoFont;
        _preview.FontSize = Theme.FontCaption + 0.5;
        _preview.Foreground = Theme.SecondaryText;
        _preview.TextWrapping = TextWrapping.Wrap;
        _previewBox.Child = new ScrollViewer { Content = _preview, MaxHeight = ClaudeMotion.QuestionPreviewMax, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _previewBox.Background = Theme.InlineCodeBrush;
        _previewBox.CornerRadius = Theme.RadiusSmall;
        _previewBox.Padding = new Thickness(Theme.S3 - 2, Theme.S2, Theme.S3 - 2, Theme.S2);
        _previewBox.Margin = new Thickness(0, Theme.S2, 0, 0);
        _body.Children.Add(_previewBox);

        _own = new TextBox
        {
            PlaceholderText = "Type your own answer…",
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = Theme.Font,
            FontSize = Theme.FontBody,
            Padding = Theme.AskInputPadding,
            MinHeight = ClaudeMotion.QuestionInputHeight,
            MaxHeight = ClaudeMotion.QuestionInputHeight * 2.4,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(ClaudeMotion.QuestionInputHeight / 2),
            SelectionHighlightColor = Theme.AccentBrush,
            IsSpellCheckEnabled = false,
            Margin = new Thickness(0, Theme.S2, 0, 0),
        };
        InputStyle.Apply(_own);
        _own.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => FocusRequested?.Invoke()), handledEventsToo: true);
        _own.TextChanged += (_, _) =>
        {
            if (_syncing || _index >= _typed.Count) return;
            _typed[_index] = _own.Text;
            // One answer only: typing your own replaces the picked option.
            if (!_questions[_index].MultiSelect && _own.Text.Trim().Length > 0 && _picked[_index].Count > 0) { _picked[_index].Clear(); BuildOptions(); }
            RefreshChips();
            Changed?.Invoke();
        };
        _own.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; SubmitRequested?.Invoke(); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; ReleaseFocusRequested?.Invoke(); }
        };
        _root.Children.Add(_own);
    }

    /// <summary>The picks or the typed text changed (the card updates Next / Submit).</summary>
    public event Action? Changed;
    /// <summary>The answer box was clicked: the window takes keyboard focus.</summary>
    public event Action? FocusRequested;
    /// <summary>Enter in the answer box.</summary>
    public event Action? SubmitRequested;
    /// <summary>Esc in the answer box: hand focus back.</summary>
    public event Action? ReleaseFocusRequested;

    public int Index => _index;
    public int Count => _questions.Count;
    public bool IsLast => _index >= _questions.Count - 1;
    public bool CurrentAnswered => _index < _questions.Count && AnswerOf(_index) != null;
    public bool AllAnswered => _questions.Count > 0 && Enumerable.Range(0, _questions.Count).All(i => AnswerOf(i) != null);

    /// <summary>Each question's text → its answer, for the hook (only answered questions).</summary>
    public IReadOnlyDictionary<string, string> Answers()
    {
        var map = new Dictionary<string, string>();
        for (int i = 0; i < _questions.Count; i++)
            if (AnswerOf(i) is { } a) map[_questions[i].Text] = a;
        return map;
    }

    private string? AnswerOf(int i) => _questions[i].AnswerText(_picked[i], _typed[i]);

    /// <summary>Shows a new set of questions, nothing picked.</summary>
    public void Show(IReadOnlyList<ClaudeQuestion> questions)
    {
        _questions = questions;
        _picked = questions.Select(_ => new HashSet<string>()).ToList();
        _typed = questions.Select(_ => "").ToList();
        _index = 0;
        _justPicked = null;
        _bodyO.Snap(1);
        _bodyX.Snap(0);
        ShowCurrent();
    }

    public void Go(int index)
    {
        if (index < 0 || index >= _questions.Count || index == _index) return;
        int dir = index > _index ? 1 : -1;
        _index = index;
        _justPicked = null;
        ShowCurrent();
        // The new question slides in from the side it comes from (from wherever a quick switch left it).
        if (!ClaudeMotion.Plain)
        {
            _bodyO.Snap(Math.Min(_bodyO.Value, 0.25));
            _bodyX.Snap(_bodyX.Value + dir * 12);
            _bodyO.SetTarget(1, Motion.FadeIn);
            _bodyX.SetTarget(0, ClaudeMotion.Spring(SpringPreset.FromResponse(0.34, 0.86)));
        }
        Changed?.Invoke();
    }

    public void ClearFocus()
    {
        if (XamlRoot != null) Focus(FocusState.Programmatic);
    }

    private void ShowCurrent()
    {
        if (_questions.Count == 0) return;
        var q = _questions[_index];
        _text.Text = q.Text;
        _hint.Text = q.MultiSelect ? "Pick any that apply, or type your own" : "Pick one, or type your own";
        _syncing = true;
        _own.Text = _typed[_index];
        _syncing = false;
        BuildOptions();
        RefreshChips();
    }

    private void RefreshChips()
    {
        _chips.Children.Clear();
        _chipLayer.Visibility = _questions.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_questions.Count < 2) { _chipPill.Hide(false); return; }
        for (int i = 0; i < _questions.Count; i++)
        {
            int at = i;
            bool current = i == _index, done = AnswerOf(i) != null;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            if (done) row.Children.Add(new VectorIcon { Data = Icons.Check, Size = 10, Foreground = new SolidColorBrush(ClaudeMotion.Done), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock
            {
                Text = _questions[i].Header is { Length: > 0 } h ? h : $"Question {i + 1}",
                Style = PhonePage.StyleOf("CaptionText"), FontFamily = current ? Theme.FontSemiBold : Theme.Font,
                Foreground = current ? Theme.PrimaryText : Theme.SecondaryText, VerticalAlignment = VerticalAlignment.Center,
            });
            var chip = new Border
            {
                Child = row, Height = ClaudeMotion.QuestionChipHeight, Padding = new Thickness(Theme.S2 + 2, 0, Theme.S2 + 2, 0),
                CornerRadius = new CornerRadius(ClaudeMotion.QuestionChipHeight / 2),
                // The current chip's look is the gliding pill behind it.
                Background = current ? Theme.TransparentBrush : Theme.CardBrush, BorderBrush = current ? null : Theme.CardBorderBrush, BorderThickness = new Thickness(1),
            };
            chip.Tapped += (_, e) => { e.Handled = true; Go(at); };
            _chips.Children.Add(chip);
        }
    }

    private void MoveChipPill(bool animate)
    {
        if (_questions.Count < 2 || _index >= _chips.Children.Count || _chips.Children[_index] is not FrameworkElement chip || chip.ActualWidth <= 0) return;
        double l = chip.ActualOffset.X;
        _chipPill.MoveTo(l, l + chip.ActualWidth, animate && IsLoaded);
    }

    private void BuildOptions()
    {
        _options.Children.Clear();
        _options.RowDefinitions.Clear();
        var q = _questions[_index];
        int rows = (q.Options.Count + 1) / 2;
        for (int r = 0; r < rows; r++) _options.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < q.Options.Count; i++)
        {
            var card = OptionCard(q, q.Options[i]);
            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            // An odd last option spans both columns, so the grid never leaves a hole.
            if (i == q.Options.Count - 1 && q.Options.Count % 2 == 1) Grid.SetColumnSpan(card, 2);
            _options.Children.Add(card);
        }
        var previewed = q.Options.LastOrDefault(o => _picked[_index].Contains(o.Label) && !string.IsNullOrEmpty(o.Preview));
        _preview.Text = previewed?.Preview ?? "";
        _previewBox.Visibility = previewed != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement OptionCard(ClaudeQuestion q, ClaudeQuestionOption o)
    {
        bool on = _picked[_index].Contains(o.Label);
        var g = new Grid { ColumnSpacing = Theme.S2 + 2 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mark = Mark(q.MultiSelect, on);
        g.Children.Add(mark);
        // The option just picked: its mark pops in with a little overshoot (the cards are rebuilt on every pick).
        if (on && o.Label == _justPicked && !ClaudeMotion.Plain)
        {
            var mv = Anim.VisualOf(mark);
            mv.CenterPoint = new System.Numerics.Vector3(8, 8, 0);
            var (spring, set) = Motions.Value(mv.Compositor, ClaudeMotion.Spring(Motion.HeartPop), 0.55, precision: 0.5);
            mv.StartAnimation("Scale", Anim.Expr(mv.Compositor, "Vector3(p.v, p.v, 1)", ("p", set)));
            spring.SetTarget(1, ClaudeMotion.Spring(Motion.HeartPop));
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = o.Label, FontFamily = Theme.FontSemiBold, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = Theme.FontBody - 0.5,
            Foreground = Theme.PrimaryText, TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(o.Description) && o.Description != o.Label)
            text.Children.Add(new TextBlock
            {
                Text = o.Description, Style = PhonePage.StyleOf("CaptionText"), Foreground = Theme.SecondaryText,
                TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
            });
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var card = new Border
        {
            Child = g, MinHeight = ClaudeMotion.QuestionOptionHeight, Padding = new Thickness(Theme.S3 - 2, Theme.S2, Theme.S3, Theme.S2),
            CornerRadius = Theme.RadiusSmall, BorderThickness = new Thickness(1),
            Background = on ? Theme.AccentTintBrush : Theme.CardBrush,
            BorderBrush = on ? Theme.AccentBrush : Theme.CardBorderBrush,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, o.Label);
        ToolTipService.SetToolTip(card, string.IsNullOrWhiteSpace(o.Description) ? o.Label : $"{o.Label}: {o.Description}");
        Motions.PressScale(card);
        Motions.HoverLift(card, () => ClaudeMotion.HoverLift, () => ClaudeMotion.Rich);
        card.PointerEntered += (_, _) => { if (!_picked[_index].Contains(o.Label)) card.Background = Theme.CardHoverBrush; };
        card.PointerExited += (_, _) => { if (!_picked[_index].Contains(o.Label)) card.Background = Theme.CardBrush; };
        card.Tapped += (_, e) => { e.Handled = true; Pick(q, o); };
        return card;
    }

    private static FrameworkElement Mark(bool multi, bool on)
    {
        var box = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        if (multi)
        {
            box.Children.Add(new Rectangle
            {
                Width = 15, Height = 15, RadiusX = 4, RadiusY = 4, StrokeThickness = 1.4,
                Stroke = on ? Theme.AccentBrush : Theme.TertiaryText, Fill = on ? Theme.AccentBrush : null,
            });
            if (on) box.Children.Add(new VectorIcon { Data = Icons.Check, Size = 11, Foreground = Theme.OnAccentBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            box.Children.Add(new Ellipse { Width = 15, Height = 15, StrokeThickness = 1.4, Stroke = on ? Theme.AccentBrush : Theme.TertiaryText });
            if (on) box.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Theme.AccentBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        return box;
    }

    private void Pick(ClaudeQuestion q, ClaudeQuestionOption o)
    {
        var set = _picked[_index];
        _justPicked = set.Contains(o.Label) ? null : o.Label;
        if (q.MultiSelect) { if (!set.Remove(o.Label)) set.Add(o.Label); }
        else
        {
            bool was = set.Contains(o.Label);
            set.Clear();
            if (!was) set.Add(o.Label);
            // Picking an option replaces your own text for a one-answer question.
            if (!was && _typed[_index].Length > 0) { _typed[_index] = ""; _syncing = true; _own.Text = ""; _syncing = false; }
        }
        BuildOptions();
        RefreshChips();
        Changed?.Invoke();
    }
}
