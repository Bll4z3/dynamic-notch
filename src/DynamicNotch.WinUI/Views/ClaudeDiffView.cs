using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DynamicNotch.Views;

/// <summary>
/// A compact coloured diff for the permission prompt: one monospaced row per line with old and new line numbers, a
/// +/− sign, green rows for added lines and red rows for removed ones, gap rows for folded or trimmed lines. It scrolls
/// both ways inside the height it is given (<see cref="MaxViewHeight"/>), which the card switches between compact and
/// expanded. Every colour and size is in <see cref="ClaudeMotion"/>.
/// </summary>
public sealed class ClaudeDiffView : UserControl
{
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Auto,
        ZoomMode = ZoomMode.Disabled,
    };
    private readonly StackPanel _rows = new();
    private readonly Border _box = new();

    private static readonly SolidColorBrush AddedBack = new(ClaudeMotion.DiffAddedBack), RemovedBack = new(ClaudeMotion.DiffRemovedBack);
    private static readonly SolidColorBrush AddedSign = new(ClaudeMotion.DiffAddedText), RemovedSign = new(ClaudeMotion.DiffRemovedText);

    public ClaudeDiffView()
    {
        _box.Background = Theme.InlineCodeBrush;
        _box.CornerRadius = Theme.RadiusSmall;
        _box.Padding = new Thickness(0, Theme.S1, 0, Theme.S1);
        _rows.HorizontalAlignment = HorizontalAlignment.Left;
        _scroll.Content = _rows;
        _box.Child = _scroll;
        Content = _box;
    }

    /// <summary>The tallest the view grows to before it scrolls.</summary>
    public double MaxViewHeight { get => _scroll.MaxHeight; set => _scroll.MaxHeight = value; }

    /// <summary>The rows' full height, to tell whether "Show more" is worth offering.</summary>
    public double ContentHeight => _rows.Children.Count * ClaudeMotion.DiffRowHeight + _box.Padding.Top + _box.Padding.Bottom;

    public void Show(ClaudeDiffPreview preview)
    {
        _rows.Children.Clear();
        int digits = Math.Max(2, preview.Lines.Select(l => Math.Max(l.OldNo ?? 0, l.NewNo ?? 0)).DefaultIfEmpty(0).Max().ToString().Length);
        double numberWidth = digits * ClaudeMotion.DiffDigitWidth + Theme.S2;
        foreach (var line in preview.Lines) _rows.Children.Add(Row(line, numberWidth));
        if (preview.Lines.Count == 0) _rows.Children.Add(Row(new DiffLine(DiffKind.Gap, null, null, "(empty)"), numberWidth));
        _scroll.ChangeView(0, 0, null, disableAnimation: true);
    }

    private static FrameworkElement Row(DiffLine line, double numberWidth)
    {
        var g = new Grid { Height = ClaudeMotion.DiffRowHeight, MinWidth = ClaudeMotion.PromptInnerWidth };
        if (line.Kind == DiffKind.Gap)
        {
            g.Children.Add(new TextBlock
            {
                Text = line.Text, FontFamily = Theme.MonoFont, FontSize = ClaudeMotion.DiffFontSize - 1, Foreground = Theme.TertiaryText,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(numberWidth * 2 + Theme.S2, 0, Theme.S3, 0),
            });
            return g;
        }
        g.Background = line.Kind switch { DiffKind.Added => AddedBack, DiffKind.Removed => RemovedBack, _ => null };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(numberWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(numberWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ClaudeMotion.DiffSignWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock Num(int? n, int col)
        {
            var t = new TextBlock
            {
                Text = n?.ToString() ?? "", FontFamily = Theme.MonoFont, FontSize = ClaudeMotion.DiffFontSize - 1, Foreground = Theme.TertiaryText,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Theme.S1 + 2, 0),
            };
            Grid.SetColumn(t, col);
            return t;
        }
        g.Children.Add(Num(line.OldNo, 0));
        g.Children.Add(Num(line.NewNo, 1));
        var sign = new TextBlock
        {
            Text = line.Kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", _ => "" },
            FontFamily = Theme.MonoFont, FontSize = ClaudeMotion.DiffFontSize,
            Foreground = line.Kind == DiffKind.Added ? AddedSign : RemovedSign, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(sign, 2);
        g.Children.Add(sign);
        var text = new TextBlock
        {
            // Tabs as four spaces, so indentation reads the same as in an editor.
            Text = line.Text.Replace("\t", "    "), FontFamily = Theme.MonoFont, FontSize = ClaudeMotion.DiffFontSize,
            Foreground = line.Kind == DiffKind.Same ? Theme.SecondaryText : Theme.PrimaryText,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 0, Theme.S3, 0),
            IsTextSelectionEnabled = false,
        };
        Grid.SetColumn(text, 3);
        g.Children.Add(text);
        return g;
    }
}
