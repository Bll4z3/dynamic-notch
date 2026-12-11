using System.Globalization;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// Claude Code's permission prompt in the open notch: which tool and which project, what it wants to do (the exact
/// command, monospaced; a coloured diff for an edit; the key details for anything else), and Deny · Always allow · Allow.
/// <list type="bullet">
/// <item>Dangerous requests (<see cref="ClaudePermissionRisk"/>) get a red tint, a warning line and no Always allow.</item>
/// <item>The buttons sleep for the delay set in Settings each time a prompt appears (and after every switch), and never
/// wake up under the pointer: the row moves to the other side, or waits until the pointer has moved off it.</item>
/// <item>Several prompts queue: "1 of 3" with ‹ › to look at the others; a countdown ring shows how long until the
/// notch leaves the prompt to Claude Code's own one.</item>
/// <item>The first Always allow shows the exact rule and the file it goes in, and asks once more.</item>
/// </list>
/// Every size, colour and timing is in <see cref="ClaudeMotion"/>.
/// </summary>
public sealed class ClaudePermissionCard : UserControl
{
    private readonly SettingsService _settings;
    private readonly Border _frame = new();
    private readonly StackPanel _root = new();
    private readonly SolidColorBrush _logoBrush = new(ClaudeMotion.Permission);
    private readonly TextBlock _title = new(), _subtitle = new();
    private readonly StackPanel _nav = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly IconButton _prev, _next;
    private readonly TextBlock _position = new();
    private readonly ClaudeRing _ring = new(ClaudeMotion.PromptRing, ClaudeMotion.PromptRingThickness);
    private readonly SolidColorBrush _secondsBrush = new(Theme.SecondaryText.Color);
    private readonly RollingNumber _seconds;
    private readonly Grid _shell = new();
    private readonly Border _edge = new() { IsHitTestVisible = false }, _tint = new() { IsHitTestVisible = false };
    private readonly SolidColorBrush _edgeBrush = new(ClaudeMotion.Permission), _tintBrush = new(ClaudeMotion.Error);
    private readonly Canvas _fxHost = new() { IsHitTestVisible = false };
    private Microsoft.UI.Composition.ContainerVisual? _fx;
    private Color _edgeColour = ClaudeMotion.Permission;
    private DateTime _confirmUntil;
    private int _lastIndex;
    // The body's slide on a prompt switch, and each button row's wake-up (opacity and a 1 px rise).
    private CompSpring _rootO = null!, _rootX = null!;
    private readonly Dictionary<FrameworkElement, (CompSpring o, CompSpring y)> _rowWake = new();
    private readonly StackPanel _warn = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _warnText = new();
    private readonly TextBlock _description = new(), _fileLine = new();
    private readonly Border _codeBox = new();
    private readonly ScrollViewer _codeScroll = new();
    private readonly TextBlock _code = new();
    private readonly ClaudeDiffView _diff = new();
    private readonly StackPanel _details = new() { Spacing = 2 };
    private readonly TextButton _more = new();
    private readonly Grid _footer = new();
    private readonly TextBlock _hint = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = Theme.S2 };
    private readonly PillButton _deny, _always, _allow, _allowDanger;
    private readonly StackPanel _confirm = new() { Spacing = Theme.S2 };
    private readonly TextBlock _confirmText = new();
    private readonly StackPanel _confirmButtons = new() { Orientation = Orientation.Horizontal, Spacing = Theme.S2 };
    private readonly PillButton _confirmYes, _confirmNo;
    private readonly ClaudeQuestionView _question = new();
    private readonly StackPanel _qButtons = new() { Orientation = Orientation.Horizontal, Spacing = Theme.S2 };
    private readonly PillButton _qTerminal, _qBack, _qNext;
    private readonly DispatcherQueueTimer _tick, _armTimer;

    private IReadOnlyList<PendingPermission> _queue = Array.Empty<PendingPermission>();
    private PendingPermission? _current;
    private bool _expanded, _confirming, _armed, _rightAligned = true, _flippedThisArm, _warnColour;
    private bool _codeOverflows;

    public ClaudePermissionCard(SettingsService settings)
    {
        _settings = settings;
        _seconds = new RollingNumber(_secondsBrush);
        Background = Theme.TransparentBrush;
        // The shell holds the card and its layers: the edge glow, the answer tint and the confirm ripple.
        Content = _shell;
        _shell.Width = ClaudeMotion.PromptWidth - 2 * Theme.S2;
        _shell.HorizontalAlignment = HorizontalAlignment.Center;
        _shell.VerticalAlignment = VerticalAlignment.Top;
        _shell.Margin = new Thickness(0, Theme.S1, 0, 0);
        _shell.Children.Add(_frame);
        BuildLayers();
        _frame.CornerRadius = Theme.Radius;
        _frame.BorderThickness = new Thickness(1);
        _frame.Padding = new Thickness(ClaudeMotion.PromptPadX - Theme.S2, ClaudeMotion.PromptPadTop - Theme.S1, ClaudeMotion.PromptPadX - Theme.S2, ClaudeMotion.PromptPadBottom - Theme.S1);
        _frame.Child = _root;
        _root.SizeChanged += (_, _) => NotchSizeChanged?.Invoke();

        // ---- Header: logo · title and where · queue · countdown ----
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var logo = new ClaudeLogo(ClaudeMotion.PromptLogo, _logoBrush) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Theme.S2 + 2, 0) };
        header.Children.Add(logo);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _title.FontFamily = Theme.FontSemiBold;
        _title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _title.FontSize = Theme.FontBody + 1;
        _title.Foreground = Theme.PrimaryText;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        titles.Children.Add(_title);
        _subtitle.Style = PhonePage.StyleOf("CaptionText");
        _subtitle.Foreground = Theme.SecondaryText;
        _subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        titles.Children.Add(_subtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        _prev = new IconButton(24, Theme.IconSmall) { Icon = Icons.ChevronRight, Tooltip = "Previous prompt" };
        _prev.IconElement.RenderTransformOrigin = new Point(0.5, 0.5);
        _prev.IconElement.RenderTransform = new ScaleTransform { ScaleX = -1 };
        _prev.Click += () => Step(-1);
        _next = new IconButton(24, Theme.IconSmall) { Icon = Icons.ChevronRight, Tooltip = "Next prompt" };
        _next.Click += () => Step(1);
        _position.Style = PhonePage.StyleOf("CaptionText");
        _position.Foreground = Theme.SecondaryText;
        _position.VerticalAlignment = VerticalAlignment.Center;
        _position.Margin = new Thickness(Theme.S1, 0, Theme.S1, 0);
        _nav.Children.Add(_prev);
        _nav.Children.Add(_position);
        _nav.Children.Add(_next);
        _nav.Margin = new Thickness(Theme.S2, 0, Theme.S2, 0);
        Grid.SetColumn(_nav, 2);
        header.Children.Add(_nav);

        var ringBox = new Grid { Width = ClaudeMotion.PromptRing, Height = ClaudeMotion.PromptRing, VerticalAlignment = VerticalAlignment.Center };
        ringBox.Children.Add(_ring);
        // The seconds roll down one by one (not jump), inside the draining ring.
        _seconds.SetFontSize(Theme.FontCaption - 1);
        _seconds.HorizontalAlignment = HorizontalAlignment.Center;
        _seconds.VerticalAlignment = VerticalAlignment.Center;
        ringBox.Children.Add(_seconds);
        ToolTipService.SetToolTip(ringBox, "Time left before Claude Code's own prompt takes over");
        Grid.SetColumn(ringBox, 3);
        header.Children.Add(ringBox);
        _root.Children.Add(header);

        // ---- Danger line ----
        _warn.Margin = new Thickness(0, Theme.S2, 0, 0);
        _warn.Children.Add(new VectorIcon { Data = Icons.Alert, Size = Theme.IconSmall - 2, Foreground = Theme.DangerBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Theme.S1 + 2, 0) });
        _warnText.FontFamily = Theme.FontSemiBold;
        _warnText.FontSize = Theme.FontCaption + 1;
        _warnText.Foreground = Theme.DangerBrush;
        _warnText.TextWrapping = TextWrapping.Wrap;
        _warnText.VerticalAlignment = VerticalAlignment.Center;
        _warnText.MaxWidth = ClaudeMotion.PromptInnerWidth - 24;
        _warn.Children.Add(_warnText);
        _root.Children.Add(_warn);

        // ---- Body ----
        _description.Style = PhonePage.StyleOf("CaptionText");
        _description.Foreground = Theme.SecondaryText;
        _description.TextWrapping = TextWrapping.Wrap;
        _description.Margin = new Thickness(0, Theme.S2, 0, 0);
        _root.Children.Add(_description);
        _fileLine.FontFamily = Theme.MonoFont;
        _fileLine.FontSize = Theme.FontCaption + 0.5;
        _fileLine.Foreground = Theme.SecondaryText;
        _fileLine.TextTrimming = TextTrimming.CharacterEllipsis;
        _fileLine.Margin = new Thickness(0, Theme.S2, 0, 0);
        _root.Children.Add(_fileLine);

        _code.FontFamily = Theme.MonoFont;
        _code.FontSize = Theme.MonoFontSize;
        _code.Foreground = Theme.PrimaryText;
        _code.TextWrapping = TextWrapping.Wrap;
        _code.SizeChanged += (_, _) => UpdateMore();
        _codeScroll.Content = _code;
        _codeScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _codeScroll.HorizontalScrollMode = ScrollMode.Disabled;
        _codeBox.Child = _codeScroll;
        _codeBox.Background = Theme.InlineCodeBrush;
        _codeBox.CornerRadius = Theme.RadiusSmall;
        _codeBox.Padding = new Thickness(Theme.S3 - 2, Theme.S2, Theme.S3 - 2, Theme.S2);
        _codeBox.Margin = new Thickness(0, Theme.S2, 0, 0);
        _root.Children.Add(_codeBox);
        _diff.Margin = new Thickness(0, Theme.S1 + 2, 0, 0);
        _root.Children.Add(_diff);
        _details.Margin = new Thickness(0, Theme.S2, 0, 0);
        _root.Children.Add(_details);
        _question.Visibility = Visibility.Collapsed;
        _question.Changed += UpdateQuestionFooter;
        _question.SubmitRequested += () => { if (_armed && _question.AllAnswered) SubmitQuestion(); else if (_armed && _question.CurrentAnswered && !_question.IsLast) NextQuestion(); };
        _question.FocusRequested += () => FocusRequested?.Invoke();
        _question.ReleaseFocusRequested += () => ReleaseFocusRequested?.Invoke();
        _root.Children.Add(_question);
        _more.SetContent(Icons.ChevronDown, "Show more");
        _more.HorizontalAlignment = HorizontalAlignment.Left;
        _more.Margin = new Thickness(-Theme.S1, Theme.S1, 0, 0);
        _more.Click += () => { _expanded = !_expanded; ApplyBodyHeight(); };
        _root.Children.Add(_more);

        // ---- Footer: keys hint · Deny · Always allow · Allow (or the Always allow confirm) ----
        _footer.Margin = new Thickness(0, Theme.S3, 0, 0);
        _hint.Style = PhonePage.StyleOf("CaptionText");
        _hint.Foreground = Theme.TertiaryText;
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _footer.Children.Add(_hint);
        _deny = new PillButton(Icons.Close, "Deny", quiet: true);
        _deny.Click += () => Choose(ClaudePermissionChoice.Deny);
        _always = new PillButton(Icons.CheckCircle, "Always allow", quiet: true);
        _always.Click += OnAlways;
        _allow = new PillButton(Icons.Check, "Allow");
        _allow.Click += () => Choose(ClaudePermissionChoice.Allow);
        _allowDanger = new PillButton(Icons.Alert, "Allow anyway", quiet: true) { Danger = true };
        _allowDanger.Click += () => Choose(ClaudePermissionChoice.Allow);
        foreach (var b in new[] { _deny, _always, _allow, _allowDanger }) _buttons.Children.Add(b);
        _buttons.VerticalAlignment = VerticalAlignment.Center;
        _footer.Children.Add(_buttons);

        _confirmText.Style = PhonePage.StyleOf("CaptionText");
        _confirmText.Foreground = Theme.SecondaryText;
        _confirmText.TextWrapping = TextWrapping.Wrap;
        _confirm.Children.Add(_confirmText);
        _confirmNo = new PillButton(null, "Cancel", quiet: true);
        _confirmNo.Click += () => { if (!_armed) return; _confirming = false; ShowFooter(); Rearm(); };
        _confirmYes = new PillButton(Icons.Check, "Add rule and allow");
        _confirmYes.Click += () =>
        {
            if (!_armed || _current?.Rule is not { } rule) return;
            _settings.Update(s => s.ClaudeAlwaysAllowConfirmed = true);
            Answer(new ClaudePermissionAnswer(ClaudePermissionChoice.AlwaysAllow, rule));
        };
        _confirmButtons.Children.Add(_confirmNo);
        _confirmButtons.Children.Add(_confirmYes);
        _confirm.Children.Add(_confirmButtons);
        _confirm.Visibility = Visibility.Collapsed;
        _footer.Children.Add(_confirm);
        // Questions: Answer in terminal · Back · Next / Submit.
        _qTerminal = new PillButton(Icons.Terminal, "Answer in terminal", quiet: true) { Tooltip = "Leave this question to Claude Code's own prompt" };
        _qTerminal.Click += () => { if (_armed) Answer(ClaudePermissionAnswer.None); };
        _qBack = new PillButton(null, "Back", quiet: true);
        _qBack.Click += () => { if (!_armed) return; _question.Go(_question.Index - 1); Rearm(); };
        _qNext = new PillButton(Icons.Check, "Submit");
        _qNext.Click += () =>
        {
            if (!_armed) return;
            if (_question.IsLast) { if (_question.AllAnswered) SubmitQuestion(); }
            else if (_question.CurrentAnswered) NextQuestion();
        };
        foreach (var b in new[] { _qTerminal, _qBack, _qNext }) _qButtons.Children.Add(b);
        _qButtons.VerticalAlignment = VerticalAlignment.Center;
        _qButtons.Visibility = Visibility.Collapsed;
        _footer.Children.Add(_qButtons);
        _root.Children.Add(_footer);

        var q = DispatcherQueue.GetForCurrentThread();
        _tick = q.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(250);
        _tick.Tick += (_, _) => UpdateClock();
        _armTimer = q.CreateTimer();
        _armTimer.IsRepeating = false;
        _armTimer.Tick += (_, _) => TryArm();
        settings.Changed += UpdateHint;
        UpdateHint();
        ApplyAlignment();

        // Springs: the body's slide on a switch, the button rows waking, and a hover lift on every button.
        var rv = Anim.VisualOf(_root, translation: true);
        var rc = rv.Compositor;
        var rp = rc.CreatePropertySet();
        _rootO = new CompSpring(rp, "o", Motion.FadeIn, 1);
        _rootX = new CompSpring(rp, "x", Motion.FadeIn, 0, precision: 10);
        rv.StartAnimation("Opacity", Anim.Expr(rc, "Clamp(p.o, 0, 1)", ("p", rp)));
        rv.StartAnimation("Translation", Anim.Expr(rc, "Vector3(p.x, 0, 0)", ("p", rp)));
        foreach (var row in new FrameworkElement[] { _buttons, _confirmButtons, _qButtons })
        {
            var v = Anim.VisualOf(row, translation: true);
            var set = rc.CreatePropertySet();
            var o = new CompSpring(set, "o", Motion.FadeIn, ClaudeMotion.PromptAsleepOpacity);
            var y = new CompSpring(set, "y", Motion.FadeIn, 1, precision: 10);
            v.StartAnimation("Opacity", Anim.Expr(rc, "Clamp(p.o, 0, 1)", ("p", set)));
            v.StartAnimation("Translation", Anim.Expr(rc, "Vector3(0, p.y, 0)", ("p", set)));
            _rowWake[row] = (o, y);
        }
        foreach (var b in new[] { _deny, _always, _allow, _allowDanger, _confirmNo, _confirmYes, _qTerminal, _qBack, _qNext })
            Motions.HoverLift(b, () => ClaudeMotion.HoverLift, () => ClaudeMotion.Rich);
    }

    /// <summary>A prompt was answered here (or by a shortcut): its id and the choice.</summary>
    public event Action<long, ClaudePermissionAnswer>? Answered;
    /// <summary>The card's height changed (the notch follows it).</summary>
    public event Action? NotchSizeChanged;
    /// <summary>The question's answer box was clicked: the window takes keyboard focus.</summary>
    public event Action? FocusRequested;
    /// <summary>Esc in the answer box, or the question went away: hand keyboard focus back.</summary>
    public event Action? ReleaseFocusRequested;
    /// <summary>The buttons woke up or went back to sleep (the window gates the keyboard shortcuts on it).</summary>
    public event Action? ArmedChanged;

    /// <summary>The pointer in window DIPs (null when it can't be read), for keeping the buttons out from under it.</summary>
    public Func<Point?>? CursorDip { get; set; }

    public bool IsArmed => _armed;
    public PendingPermission? Current => _current;

    /// <summary>The window gave keyboard focus back: the answer box lets go of it.</summary>
    public void ClearFocus() => _question.ClearFocus();

    /// <summary>The notch size the card wants: its width, and its content's height within the notch's limits.</summary>
    public (double Width, double Height) DesiredNotchSize
    {
        get
        {
            double h = _frame.ActualHeight + _shell.Margin.Top + Theme.S1;
            return (ClaudeMotion.PromptWidth, Math.Clamp(h, ClaudeMotion.PromptMinHeight, Theme.ExpandedMaxHeight));
        }
    }

    // ---- Queue -------------------------------------------------------------------------------------------------

    /// <summary>The prompts waiting, oldest first. The one on screen stays while it waits; else the next one shows.</summary>
    public void SetQueue(IReadOnlyList<PendingPermission> queue)
    {
        int oldIndex = _current == null ? 0 : Math.Max(0, IndexIn(_queue, _current.Id));
        _queue = queue;
        if (queue.Count == 0)
        {
            _current = null;
            _tick.Stop();
            _armTimer.Stop();
            SetArmed(false);
            return;
        }
        var keep = _current == null ? null : queue.FirstOrDefault(p => p.Id == _current.Id);
        Show(keep ?? queue[Math.Min(oldIndex, queue.Count - 1)]);
    }

    private static int IndexIn(IReadOnlyList<PendingPermission> list, long id)
    {
        for (int i = 0; i < list.Count; i++) if (list[i].Id == id) return i;
        return -1;
    }

    private void Step(int by)
    {
        if (_current == null || _queue.Count < 2) return;
        int i = IndexIn(_queue, _current.Id);
        int next = Math.Clamp(i + by, 0, _queue.Count - 1);
        if (next != i) Show(_queue[next]);
    }

    private void Show(PendingPermission p)
    {
        bool same = ReferenceEquals(p, _current);
        int index = IndexIn(_queue, p.Id);
        _position.Text = $"{index + 1} of {_queue.Count}";
        _nav.Visibility = _queue.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _prev.Enabled = index > 0;
        _next.Enabled = index < _queue.Count - 1;
        if (same) return;
        if (_current?.IsQuestion == true) ReleaseFocusRequested?.Invoke(); // the question that had the answer box is gone
        bool switching = _current != null || ConfirmHolding;
        int dir = index >= _lastIndex ? 1 : -1;
        _lastIndex = index;
        _current = p;
        _expanded = false;
        _confirming = false;
        // Another prompt (‹ ›, or the next one after an answer): the body slides in from the side it comes from, and the
        // edge takes the new prompt's colour.
        SetEdgeColour(EdgeColourFor(p), animate: switching);
        if (switching && !ClaudeMotion.Plain)
        {
            _rootO.Snap(Math.Min(_rootO.Value, 0.2));
            _rootX.Snap(_rootX.Value + dir * ClaudeMotion.PromptSwitchSlide);
            _rootO.SetTarget(1, Motion.FadeIn);
            _rootX.SetTarget(0, ClaudeMotion.Spring(SpringPreset.FromResponse(0.34, 0.86)));
            PulseEdge(1);
        }

        bool danger = p.Risk.Dangerous;
        _frame.Background = danger ? new SolidColorBrush(ClaudeMotion.DangerTint) : null;
        _frame.BorderBrush = danger ? new SolidColorBrush(ClaudeMotion.DangerBorder) : null;
        _logoBrush.Color = danger ? ClaudeMotion.Error : p.IsQuestion || p.IsPlan ? ClaudeMotion.Input : ClaudeMotion.Permission;
        _warn.Visibility = danger ? Visibility.Visible : Visibility.Collapsed;
        _warnText.Text = string.Join(" · ", p.Risk.Reasons);

        _title.Text = TitleFor(p, out var preview);
        var where = new List<string> { ToolWordFor(p), p.ProjectName };
        if (p.SessionTitle is { Length: > 0 } t) where.Add(t);
        if (p.AgentType is { } agent) where.Add($"asked by {agent}");
        _subtitle.Text = string.Join(" · ", where);
        ToolTipService.SetToolTip(_subtitle, p.Cwd ?? p.ProjectName);

        // Body: the question, the plan, the command, the diff, or the details.
        _description.Visibility = _fileLine.Visibility = _codeBox.Visibility = _diff.Visibility = _details.Visibility = Visibility.Collapsed;
        _question.Visibility = Visibility.Collapsed;
        _code.FontFamily = Theme.MonoFont;
        if (p.IsQuestion)
        {
            _question.Show(p.Questions!);
            _question.Visibility = Visibility.Visible;
        }
        else if (p.IsPlan && p.Str("plan") is { Length: > 0 } plan)
        {
            _code.Text = plan;
            _code.FontFamily = Theme.Font;
            _codeBox.Visibility = Visibility.Visible;
            _codeScroll.ChangeView(0, 0, null, disableAnimation: true);
        }
        else if (p.ToolName is "Bash" or "PowerShell" && p.Str("command") is { } command)
        {
            if (p.Str("description") is { Length: > 0 } d) { _description.Text = d; _description.Visibility = Visibility.Visible; }
            _code.Text = command;
            _codeBox.Visibility = Visibility.Visible;
            _codeScroll.ChangeView(0, 0, null, disableAnimation: true);
        }
        else if (preview != null)
        {
            string file = RelativePath(preview.FilePath, p.Cwd);
            _fileLine.Text = $"{file}   +{preview.Added} −{preview.Removed}{(preview.NewFile ? "   new file" : "")}";
            ToolTipService.SetToolTip(_fileLine, preview.FilePath);
            _fileLine.Visibility = Visibility.Visible;
            _diff.Show(preview);
            _diff.Visibility = Visibility.Visible;
        }
        else
        {
            ShowDetails(p);
        }
        ApplyBodyHeight();
        ShowFooter();
        UpdateClock(restart: true);
        _tick.Start();
        Rearm();
    }

    private void ShowDetails(PendingPermission p)
    {
        _details.Children.Clear();
        if (p.McpServer is { Length: > 0 } server) _details.Children.Add(Detail("server", server));
        int shown = 0;
        foreach (var (key, node) in p.Input)
        {
            if (shown >= 5) break;
            if (node is not System.Text.Json.Nodes.JsonValue v) continue;
            string text = v.ToString();
            if (text.Length == 0) continue;
            if (text.Length > 300) text = text[..300] + "…";
            _details.Children.Add(Detail(key, text));
            shown++;
        }
        if (shown == 0 && p.Input.Count > 0)
        {
            string json = p.Input.ToJsonString();
            _details.Children.Add(Detail("input", json.Length > 300 ? json[..300] + "…" : json));
        }
        _details.Visibility = _details.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static FrameworkElement Detail(string key, string value)
    {
        var t = new TextBlock { FontFamily = Theme.MonoFont, FontSize = Theme.FontCaption + 0.5, TextWrapping = TextWrapping.Wrap, MaxLines = 4 };
        t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = key + "  ", Foreground = Theme.TertiaryText });
        t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = value, Foreground = Theme.PrimaryText });
        return t;
    }

    private string TitleFor(PendingPermission p, out ClaudeDiffPreview? preview)
    {
        preview = ClaudeDiff.For(p.ToolName, p.Input, p.Cwd);
        string file = System.IO.Path.GetFileName(p.Str("file_path") ?? p.Str("notebook_path") ?? p.Str("path") ?? "");
        switch (p.ToolName)
        {
            case "AskUserQuestion": return p.Questions!.Count > 1 ? $"Claude has {p.Questions.Count} questions" : "Claude has a question";
            case "ExitPlanMode": return "Approve the plan?";
            case "Bash" or "PowerShell": return "Run this command?";
            case "Edit" or "MultiEdit" or "NotebookEdit": return file.Length > 0 ? $"Edit {file}?" : "Edit a file?";
            case "Write": return preview is { NewFile: true } ? $"Create {file}?" : $"Overwrite {file}?";
            case "Read": return file.Length > 0 ? $"Read {file}?" : "Read a file?";
            case "WebFetch": return Uri.TryCreate(p.Str("url"), UriKind.Absolute, out var u) ? $"Open {u.Host}?" : "Fetch a web page?";
            case "WebSearch": return "Search the web?";
            case "Glob" or "Grep": return "Search files?";
        }
        return $"Use {ClaudeCodeTabViewModelToolWord(p.ToolName)}?";
    }

    private static string ToolWordFor(PendingPermission p) => p.IsQuestion ? "Question" : p.IsPlan ? "Plan" : p.ToolName.StartsWith("mcp__", StringComparison.Ordinal)
        ? $"{ClaudeCodeTabViewModelToolWord(p.ToolName)} ({p.McpServer ?? McpServerOf(p.ToolName)})" : p.ToolName;

    private static string ClaudeCodeTabViewModelToolWord(string tool) => ViewModels.ClaudeCodeTabViewModel.ToolWord(tool).Replace('_', ' ');

    private static string McpServerOf(string tool)
    {
        var parts = tool.Split("__");
        return parts.Length >= 3 ? parts[1] : "MCP";
    }

    private static string RelativePath(string? path, string? cwd)
    {
        if (string.IsNullOrEmpty(path)) return "";
        try
        {
            if (cwd != null && ClaudePermissionRisk.IsInside(path, cwd))
                return System.IO.Path.GetRelativePath(cwd, System.IO.Path.GetFullPath(path, cwd)).Replace('\\', '/');
        }
        catch { /* show it as given */ }
        return path;
    }

    // ---- Body height ---------------------------------------------------------------------------------------------

    private void ApplyBodyHeight()
    {
        _codeScroll.MaxHeight = _expanded ? ClaudeMotion.PromptBodyExpanded : ClaudeMotion.PromptCodeCompact;
        _diff.MaxViewHeight = _expanded ? ClaudeMotion.PromptBodyExpanded : ClaudeMotion.PromptDiffCompact;
        UpdateMore();
    }

    private void UpdateMore()
    {
        _codeOverflows = _code.ActualHeight > ClaudeMotion.PromptCodeCompact - 1;
        bool can = _codeBox.Visibility == Visibility.Visible ? _codeOverflows
                 : _diff.Visibility == Visibility.Visible && _diff.ContentHeight > ClaudeMotion.PromptDiffCompact;
        _more.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        _more.SetContent(_expanded ? Icons.ChevronUp : Icons.ChevronDown, _expanded ? "Show less" : "Show more");
    }

    // ---- Footer, arming ------------------------------------------------------------------------------------------

    private void ShowFooter()
    {
        var p = _current;
        bool danger = p?.Risk.Dangerous == true;
        _always.Visibility = p?.Rule != null ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(_always, p?.Rule is { } r ? $"Allow now and add {r.Text} to {r.SettingsFile}" : null);
        _allow.Visibility = danger ? Visibility.Collapsed : Visibility.Visible;
        _allowDanger.Visibility = danger ? Visibility.Visible : Visibility.Collapsed;
        _buttons.Visibility = _confirming ? Visibility.Collapsed : Visibility.Visible;
        _confirm.Visibility = _confirming ? Visibility.Visible : Visibility.Collapsed;
        if (_confirming && p?.Rule is { } rule)
            _confirmText.Text = $"Always allow adds {rule.Text} to {rule.SettingsFile}. Claude Code then won't ask for this again. You can remove it from that file at any time.";
        _hint.Visibility = _confirming ? Visibility.Collapsed : Visibility.Visible;
        // A plan: Keep planning / Approve. A question: its own row of buttons.
        bool plan = p?.IsPlan == true, question = p?.IsQuestion == true;
        _deny.SetContent(Icons.Close, plan ? "Keep planning" : "Deny");
        _allow.SetContent(Icons.Check, plan ? "Approve plan" : "Allow");
        if (question) { _buttons.Visibility = _confirm.Visibility = Visibility.Collapsed; _hint.Visibility = Visibility.Collapsed; }
        _qButtons.Visibility = question ? Visibility.Visible : Visibility.Collapsed;
        if (question) UpdateQuestionFooter();
    }

    private void OnAlways()
    {
        if (!_armed || _current?.Rule is not { } rule) return;
        if (_settings.Current.ClaudeAlwaysAllowConfirmed) { Answer(new ClaudePermissionAnswer(ClaudePermissionChoice.AlwaysAllow, rule)); return; }
        _confirming = true;
        ShowFooter();
        Rearm(); // the confirm's buttons appear where the pointer just clicked: they sleep too
    }

    private void Choose(ClaudePermissionChoice choice)
    {
        if (!_armed) return;
        Answer(new ClaudePermissionAnswer(choice));
    }

    /// <summary>A keyboard shortcut (only while the buttons are awake): Allow is a plain allow, never a rule.</summary>
    public void AnswerByKey(bool allow)
    {
        if (!_armed || _current == null) return;
        if (_current.IsQuestion)
        {
            // A question: the Allow shortcut submits once every question has an answer; Deny does nothing (no answer to deny).
            if (allow && _question.AllAnswered) SubmitQuestion();
            return;
        }
        Answer(new ClaudePermissionAnswer(allow ? ClaudePermissionChoice.Allow : ClaudePermissionChoice.Deny));
    }

    // ---- Questions -----------------------------------------------------------------------------------------------

    private void SubmitQuestion()
    {
        var answers = _question.Answers();
        if (answers.Count == 0) return;
        ReleaseFocusRequested?.Invoke();
        Answer(new ClaudePermissionAnswer(ClaudePermissionChoice.Allow, Answers: answers));
    }

    private void NextQuestion()
    {
        _question.Go(_question.Index + 1);
        Rearm(); // Submit now sits where Next was clicked: it sleeps too
    }

    /// <summary>Back shows from the second question on; the main button says Next until the last, then Submit (dimmed until every question has an answer).</summary>
    private void UpdateQuestionFooter()
    {
        if (_current?.IsQuestion != true) return;
        _qBack.Visibility = _question.Index > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool last = _question.IsLast;
        _qNext.SetContent(last ? Icons.Check : Icons.ChevronRight, last ? "Submit" : "Next");
        _qNext.Active = last ? _question.AllAnswered : _question.CurrentAnswered;
    }

    private void Answer(ClaudePermissionAnswer answer)
    {
        if (_current is not { } p) return;
        // The feedback starts from the button that matches the answer (also for a keyboard shortcut).
        bool positive = answer.Choice is ClaudePermissionChoice.Allow or ClaudePermissionChoice.AlwaysAllow;
        FrameworkElement? from = answer.Choice switch
        {
            _ when p.IsQuestion => _qNext,
            ClaudePermissionChoice.AlwaysAllow => _confirming ? _confirmYes : _always,
            ClaudePermissionChoice.Allow => p.Risk.Dangerous ? _allowDanger : _allow,
            ClaudePermissionChoice.Deny => _deny,
            _ => null,
        };
        if (from != null) PlayConfirm(positive, from);
        SetArmed(false); // nothing more until the next prompt shows
        Answered?.Invoke(p.Id, answer);
    }

    /// <summary>Puts the buttons to sleep and wakes them after the delay from Settings (away from the pointer).</summary>
    public void Rearm()
    {
        SetArmed(false);
        _flippedThisArm = false;
        _armTimer.Stop();
        if (_current == null) return;
        double delay = Math.Clamp(_settings.Current.ClaudePromptArmDelay, 0, 2);
        _armTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(16, delay * 1000));
        _armTimer.Start();
    }

    private void TryArm()
    {
        if (_current == null) return;
        if (PointerOverActiveRow())
        {
            // Under the pointer: move the row to the other side once; if the pointer is still on it, wait until it leaves.
            if (!_flippedThisArm)
            {
                _flippedThisArm = true;
                _rightAligned = !_rightAligned;
                ApplyAlignment();
            }
            _armTimer.Interval = TimeSpan.FromMilliseconds(ClaudeMotion.PromptArmRetryMs);
            _armTimer.Start();
            return;
        }
        SetArmed(true);
    }

    private void SetArmed(bool on)
    {
        bool changed = on != _armed;
        _armed = on;
        foreach (var row in new FrameworkElement[] { _buttons, _confirmButtons, _qButtons })
        {
            row.IsHitTestVisible = on;
            // Asleep: dimmed and 1 px low; waking, they brighten and rise into place (a spring, so it can turn around).
            var (o, y) = _rowWake[row];
            double to = on ? 1 : ClaudeMotion.PromptAsleepOpacity;
            if (!on || ClaudeMotion.Plain) { o.Snap(to); y.Snap(on || ClaudeMotion.Plain ? 0 : 1); continue; }
            o.SetTarget(to, Motion.FadeIn);
            y.SetTarget(0, Motion.FadeIn);
        }
        if (changed) ArmedChanged?.Invoke();
    }

    private void ApplyAlignment()
    {
        var side = _rightAligned ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _buttons.HorizontalAlignment = side;
        _confirmButtons.HorizontalAlignment = side;
        _qButtons.HorizontalAlignment = side;
        _hint.HorizontalAlignment = _rightAligned ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    /// <summary>
    /// True when the pointer is on (or within a few DIPs of) the row of buttons that is showing. The row's place is
    /// added up from layout offsets (not TransformToVisual, which would include the layer's slide-in translation).
    /// </summary>
    private bool PointerOverActiveRow()
    {
        if (CursorDip?.Invoke() is not { } pt) return false;
        FrameworkElement row = _current?.IsQuestion == true ? _qButtons : _confirming ? _confirmButtons : _buttons;
        if (row.ActualWidth <= 0) return false;
        double x = 0, y = 0;
        DependencyObject? el = row;
        while (el is UIElement u)
        {
            var o = u.ActualOffset;
            x += o.X;
            y += o.Y;
            el = VisualTreeHelper.GetParent(el);
        }
        double m = ClaudeMotion.PromptCursorMargin;
        return pt.X >= x - m && pt.X <= x + row.ActualWidth + m && pt.Y >= y - m && pt.Y <= y + row.ActualHeight + m;
    }

    private void UpdateHint()
    {
        var s = _settings.Current;
        _hint.Text = s.ClaudePromptKeysEnabled
            ? $"{KeyLabel(s.ClaudeAllowKeyModifiers, s.ClaudeAllowKey)} allow · {KeyLabel(s.ClaudeDenyKeyModifiers, s.ClaudeDenyKey)} deny"
            : "";
    }

    private static string KeyLabel(uint mods, uint key)
    {
        string label = PaletteTabView.HotkeyLabel(mods, key);
        return key == 0x08 ? label.Replace("Back", "Backspace") : label;
    }

    // ---- Countdown -----------------------------------------------------------------------------------------------

    private void UpdateClock(bool restart = false)
    {
        if (_current is not { } p) return;
        var left = p.Deadline - DateTime.UtcNow;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        bool warn = left.TotalSeconds <= ClaudeMotion.PromptCountdownWarn;
        Color colour = warn || p.Risk.Dangerous ? ClaudeMotion.Error : p.IsQuestion || p.IsPlan ? ClaudeMotion.Input : ClaudeMotion.Permission;
        if (restart)
        {
            _ring.Countdown(left, p.Total, colour);
            _warnColour = warn;
            _secondsBrush.Color = warn ? Theme.DangerBrush.Color : Theme.SecondaryText.Color;
        }
        else if (warn != _warnColour)
        {
            // The last seconds: the ring and number cross-fade to red and the edge pulses twice more.
            _ring.FadeColor(colour);
            _warnColour = warn;
            ClaudePage.AnimateBrush(_secondsBrush, warn ? Theme.DangerBrush.Color : Theme.SecondaryText.Color, true);
            if (warn) { SetEdgeColour(ClaudeMotion.Error, animate: true); PulseEdge(2); }
        }
        _seconds.SetText(((int)Math.Ceiling(left.TotalSeconds)).ToString(CultureInfo.CurrentCulture), restart ? 0 : -1, ClaudeMotion.Plain);
    }

    // ---- Layers: edge glow, answer tint, confirm ripple, entrance --------------------------------------------------

    private void BuildLayers()
    {
        foreach (var b in new[] { _edge, _tint }) b.CornerRadius = Theme.Radius;
        _edge.BorderThickness = new Thickness(1.5);
        _edge.BorderBrush = _edgeBrush;
        Anim.VisualOf(_edge).Opacity = 0;
        _shell.Children.Add(_edge);
        _tint.Background = _tintBrush;
        Anim.VisualOf(_tint).Opacity = 0;
        _shell.Children.Add(_tint);
        _shell.Children.Add(_fxHost);
        var c = Anim.VisualOf(_fxHost).Compositor;
        _fx = c.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(_fxHost, _fx);
    }

    /// <summary>The colour the edge glows in for this prompt: lavender for a question / plan, red when dangerous, else amber.</summary>
    private static Color EdgeColourFor(PendingPermission p) =>
        p.Risk.Dangerous ? ClaudeMotion.Error : p.IsQuestion || p.IsPlan ? ClaudeMotion.Input : ClaudeMotion.Permission;

    private void SetEdgeColour(Color c, bool animate)
    {
        if (c == _edgeColour) return;
        _edgeColour = c;
        ClaudePage.AnimateBrush(_edgeBrush, c, animate);
    }

    /// <summary>
    /// The edge glow pulses <paramref name="times"/> times and then rests at a low steady level (no endless loop). With
    /// the Subtle intensity (or performance mode) it just rests there.
    /// </summary>
    private void PulseEdge(int times)
    {
        var v = Anim.VisualOf(_edge);
        float rest = (float)(0.28 * ClaudeMotion.GlowScale);
        if (!ClaudeMotion.Rich) { v.StopAnimation("Opacity"); v.Opacity = rest; return; }
        var c = v.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1));
        float peak = (float)Math.Min(1, 0.85 * ClaudeMotion.GlowScale);
        int keys = times * 2 + 1;
        for (int i = 1; i <= times; i++)
        {
            a.InsertKeyFrame((2f * i - 1) / keys, peak, ease);
            a.InsertKeyFrame(2f * i / keys, i == times ? rest : 0.3f, ease);
        }
        a.InsertKeyFrame(1, rest, ease);
        a.Duration = TimeSpan.FromSeconds(ClaudeMotion.Seconds(ClaudeMotion.EdgePulsePeriod * times + 0.3));
        v.StartAnimation("Opacity", a);
    }

    /// <summary>The card came into view: a brief blur that clears (the richer intensities) and the edge's arrival pulses.</summary>
    public void PlayEntrance()
    {
        if (_current == null) return;
        if (ClaudeMotion.Rich && MotionBlur.Enabled) ClaudeEffects.ClearBlur(_frame, ClaudeMotion.CardBlur, ClaudeMotion.CardBlurMs);
        PulseEdge(3);
    }

    /// <summary>While the answer's confirm plays, the notch keeps the card on screen this little bit longer.</summary>
    public bool ConfirmHolding => DateTime.UtcNow < _confirmUntil;
    public DateTime ConfirmUntil => _confirmUntil;

    /// <summary>
    /// The answer's feedback. Allow (and Always allow, Submit): a green ripple spreads from the button and the edge flashes
    /// green. Deny: the card takes a faint red tint that fades with it. No shake either way. The answer itself has already
    /// gone; this only holds the card ~160 ms so it's seen.
    /// </summary>
    private void PlayConfirm(bool positive, FrameworkElement? from)
    {
        if (ClaudeMotion.Plain) return;
        _confirmUntil = DateTime.UtcNow.AddMilliseconds(ClaudeMotion.ConfirmHoldMs);
        var c = Anim.VisualOf(_shell).Compositor;
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.3f, 1f));
        if (positive)
        {
            SetEdgeColour(ClaudeMotion.Done, animate: false);
            var ev = Anim.VisualOf(_edge);
            var flash = c.CreateScalarKeyFrameAnimation();
            flash.InsertKeyFrame(0, 1);
            flash.InsertKeyFrame(1, 0.2f, ease);
            flash.Duration = TimeSpan.FromMilliseconds(420);
            ev.StartAnimation("Opacity", flash);
            if (ClaudeMotion.Rich && from != null && _fx != null && from.ActualWidth > 0)
            {
                try
                {
                    var pt = from.TransformToVisual(_shell).TransformPoint(new Windows.Foundation.Point(from.ActualWidth / 2, from.ActualHeight / 2));
                    ClaudeEffects.Ripple(_fx, new Vector2((float)pt.X, (float)pt.Y), Math.Max(80, from.ActualWidth * 1.6), ClaudeMotion.Done);
                }
                catch (ArgumentException) { /* not in the tree any more */ }
            }
        }
        else
        {
            var tv = Anim.VisualOf(_tint);
            var tint = c.CreateScalarKeyFrameAnimation();
            tint.InsertKeyFrame(0, 0);
            tint.InsertKeyFrame(0.3f, 0.14f, ease);
            tint.InsertKeyFrame(1, 0, ease);
            tint.Duration = TimeSpan.FromMilliseconds(460);
            tv.StartAnimation("Opacity", tint);
        }
    }
}
