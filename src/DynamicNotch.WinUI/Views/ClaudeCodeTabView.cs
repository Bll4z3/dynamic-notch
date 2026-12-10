using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// "Claude Code" tab: the on/off switch with the receiver's status (and Retry after a failure), the hooks card
/// (what they do, where they go, Install / Update / Remove with an inline confirm, the backups folder) and the live
/// sessions, then Open log folder.
/// </summary>
internal sealed class ClaudeCodeTabView : Grid
{
    public ClaudeCodeTabView(ClaudeCodeTabViewModel vm)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, Theme.S3, Theme.S2) };
        stack.Children.Add(SettingsUi.Title("Claude Code"));
        stack.Children.Add(SettingsUi.Subtitle("See what Claude Code is up to from the notch."));

        // ---- Connection ----
        stack.Children.Add(SettingsUi.SectionHeader("Connection"));
        var rows = new StackPanel();
        rows.Children.Add(SettingsUi.ToggleRow("Claude Code in the notch", "Receive events from your Claude Code sessions on this PC",
            () => vm.Enabled, v => vm.Enabled = v, vm, nameof(vm.Enabled)));
        rows.Children.Add(SettingsUi.RowDivider());
        var status = Line(semiBold: true);
        var retry = new PillButton(Icons.Retry, "Retry", quiet: true) { Margin = Theme.GapTopS2, HorizontalAlignment = HorizontalAlignment.Left };
        retry.Click += vm.Retry;
        rows.Children.Add(status);
        rows.Children.Add(retry);
        stack.Children.Add(SettingsUi.Card(rows));

        // ---- In the closed notch ----
        stack.Children.Add(SettingsUi.SectionHeader("In the closed notch"));
        var notch = new StackPanel();
        notch.Children.Add(SettingsUi.ToggleRow("Show progress while Claude works",
            "Stage, tasks done and percentage (or time so far) on the closed notch",
            () => vm.ProgressEnabled, v => vm.ProgressEnabled = v, vm, nameof(vm.ProgressEnabled)));
        notch.Children.Add(SettingsUi.RowDivider());
        var priorityTitle = new TextBlock
        {
            Text = "Priority", Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, Theme.S1, 0, 0),
        };
        var priorityText = Caption(ClaudeCodeTabViewModel.PriorityText(vm.Priority));
        priorityText.Margin = Theme.GapTopS1;
        var priority = new Segmented(("claude", "Claude first"), ("balanced", "Balanced"), ("content", "My content first"))
        {
            Margin = new Thickness(0, Theme.S2, 0, Theme.S1),
            Value = vm.Priority,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(priority, "Priority");
        priority.Selected += v => { vm.Priority = v; priorityText.Text = ClaudeCodeTabViewModel.PriorityText(v); };
        notch.Children.Add(priorityTitle);
        notch.Children.Add(priorityText);
        notch.Children.Add(priority);
        var style = Caption("The bar follows Customise ▸ Progress style (Ring or Pill), like the battery and usage indicators.");
        style.Margin = new Thickness(0, Theme.S1, 0, Theme.S1);
        notch.Children.Add(style);
        stack.Children.Add(SettingsUi.Card(notch));

        // ---- Animation ----
        stack.Children.Add(SettingsUi.SectionHeader("Animation"));
        var motion = new StackPanel();
        var intensityTitle = new TextBlock
        {
            Text = "Intensity", Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, Theme.S1, 0, 0),
        };
        var intensityText = Caption(ClaudeCodeTabViewModel.IntensityText(vm.Intensity));
        intensityText.Margin = Theme.GapTopS1;
        var intensity = new Segmented(("subtle", "Subtle"), ("standard", "Standard"), ("expressive", "Expressive"))
        {
            Margin = new Thickness(0, Theme.S2, 0, Theme.S1),
            Value = vm.Intensity,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(intensity, "Animation intensity");
        intensity.Selected += v => { vm.Intensity = v; intensityText.Text = ClaudeCodeTabViewModel.IntensityText(v); };
        motion.Children.Add(intensityTitle);
        motion.Children.Add(intensityText);
        motion.Children.Add(intensity);
        motion.Children.Add(SettingsUi.RowDivider());
        motion.Children.Add(SettingsUi.ToggleRow("Celebrate when a task finishes",
            "A short flash, glow and tick at 100 % before the notch goes back to normal",
            () => vm.CompletionMoment, v => vm.CompletionMoment = v, vm, nameof(vm.CompletionMoment)));
        motion.Children.Add(SettingsUi.RowDivider());
        motion.Children.Add(SettingsUi.ToggleRow("Shimmer",
            "A soft highlight sweeping along the progress bar while Claude works (a little quicker near the end)",
            () => vm.ShimmerEnabled, v => vm.ShimmerEnabled = v, vm, nameof(vm.ShimmerEnabled)));
        var motionNote = Caption("Follows Customise ▸ Motion (style and speed). Performance mode and Windows' animation effects setting switch to simpler motion.");
        motionNote.Margin = new Thickness(0, Theme.S1, 0, Theme.S1);
        motion.Children.Add(motionNote);
        stack.Children.Add(SettingsUi.Card(motion));

        // ---- The Claude page ----
        stack.Children.Add(SettingsUi.SectionHeader("Claude page"));
        var page = new StackPanel();
        page.Children.Add(SettingsUi.ToggleRow("Stop button",
            "\"Stop after this step\" on the Claude page ends a session's turn before its next step (not mid-reply, and not while it waits for your permission)",
            () => vm.StopEnabled, v => vm.StopEnabled = v, vm, nameof(vm.StopEnabled)));
        page.Children.Add(SettingsUi.RowDivider());
        page.Children.Add(SettingsUi.ToggleRow("Show mascots",
            "A pixel ghost for the session and one for each subagent, orbiting it in the Agents panel. Off shows the plain list of agents",
            () => vm.MascotsEnabled, v => vm.MascotsEnabled = v, vm, nameof(vm.MascotsEnabled)));
        page.Children.Add(SettingsUi.RowDivider());
        page.Children.Add(SegmentRow("Mascot size", "How big the ghosts are drawn (they stay pixel-sharp)",
            new[] { ("small", "Small"), ("normal", "Normal"), ("large", "Large") }, vm.MascotSize, v => vm.MascotSize = v));
        page.Children.Add(SettingsUi.RowDivider());
        page.Children.Add(SegmentRow("Orbit speed", "How fast subagents travel round the session's ghost",
            new[] { ("slow", "Slow"), ("normal", "Normal"), ("fast", "Fast") }, vm.OrbitSpeed, v => vm.OrbitSpeed = v));
        page.Children.Add(SettingsUi.RowDivider());
        page.Children.Add(SettingsUi.ToggleRow("Orbit motion",
            "Subagents travel round the orbit. Off keeps them still, evenly spaced (they still arrive and leave)",
            () => vm.OrbitMotion, v => vm.OrbitMotion = v, vm, nameof(vm.OrbitMotion)));
        page.Children.Add(SettingsUi.RowDivider());
        page.Children.Add(SettingsUi.ToggleRow("Scrolling tags",
            "A long action under a subagent scrolls to its end and back. Off cuts it with \"…\"",
            () => vm.ScrollingTags, v => vm.ScrollingTags = v, vm, nameof(vm.ScrollingTags)));
        page.Children.Add(SettingsUi.RowDivider());
        var sleep = new ValueSlider("Falls asleep after", 1, 60, 1, v => $"{v:0} min",
            "The session's ghost dozes off when nothing has happened for this long") { Margin = new Thickness(0, Theme.S1, 0, Theme.S1) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sleep, "Falls asleep after");
        sleep.SetValue(vm.SleepMinutes, animate: false);
        sleep.Changed += (v, _) => vm.SleepMinutes = (int)Math.Round(v);
        page.Children.Add(sleep);
        page.Children.Add(SettingsUi.RowDivider());
        page.Children.Add(RoleOverrides(vm));
        var pageNote = Caption("The page lists every open session's tasks, agents and context use. Add, move or hide it in Settings ▸ Layout.");
        pageNote.Margin = new Thickness(0, Theme.S1, 0, Theme.S1);
        page.Children.Add(pageNote);
        stack.Children.Add(SettingsUi.Card(page));

        // ---- Permission prompts ----
        stack.Children.Add(SettingsUi.SectionHeader("Permission prompts"));
        var prompts = new StackPanel();
        prompts.Children.Add(SettingsUi.ToggleRow("Answer permission prompts in the notch",
            "When Claude Code asks to run a command or edit a file, the notch opens with Allow, Deny and Always allow. Claude Code's own prompt still shows too, and whichever you answer first counts",
            () => vm.PromptsEnabled, v => vm.PromptsEnabled = v, vm, nameof(vm.PromptsEnabled)));
        prompts.Children.Add(SettingsUi.RowDivider());
        prompts.Children.Add(SettingsUi.ToggleRow("Answer Claude's questions in the notch",
            "When Claude asks a multiple-choice question, its options show as buttons, with a box to type your own answer. A question waits up to two minutes",
            () => vm.QuestionsEnabled, v => vm.QuestionsEnabled = v, vm, nameof(vm.QuestionsEnabled)));
        prompts.Children.Add(SettingsUi.RowDivider());
        var timeout = new ValueSlider("Countdown", 15, 120, 5, v => $"{v:0} s",
            "How long the notch keeps a prompt before it leaves it to Claude Code's own prompt") { Margin = new Thickness(0, Theme.S1, 0, Theme.S1) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(timeout, "Countdown");
        timeout.SetValue(vm.PromptTimeout, animate: false);
        timeout.Changed += (v, _) => vm.PromptTimeout = (int)Math.Round(v);
        prompts.Children.Add(timeout);
        prompts.Children.Add(SettingsUi.RowDivider());
        var arm = new ValueSlider("Button delay", 0, 2, 0.1, v => v == 0 ? "Off" : $"{v:0.0} s",
            "The buttons wake up after this long, so a click meant for something else can't answer a prompt that just appeared") { Margin = new Thickness(0, Theme.S1, 0, Theme.S1) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(arm, "Button delay");
        arm.SetValue(vm.ArmDelay, animate: false);
        arm.Changed += (v, _) => vm.ArmDelay = v;
        prompts.Children.Add(arm);
        prompts.Children.Add(SettingsUi.RowDivider());
        var destTitle = new TextBlock
        {
            Text = "\"Always allow\" rules go to", Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, Theme.S1, 0, 0),
        };
        var destText = Caption(ClaudeCodeTabViewModel.DestinationText(vm.RuleDestination));
        destText.Margin = Theme.GapTopS1;
        var dest = new Segmented(("local", "This project, just me"), ("project", "This project, shared"), ("user", "All my projects"))
        {
            Margin = new Thickness(0, Theme.S2, 0, Theme.S1),
            Value = vm.RuleDestination,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dest, "Always allow rules go to");
        dest.Selected += v => { vm.RuleDestination = v; destText.Text = ClaudeCodeTabViewModel.DestinationText(v); };
        prompts.Children.Add(destTitle);
        prompts.Children.Add(destText);
        prompts.Children.Add(dest);
        prompts.Children.Add(SettingsUi.RowDivider());
        prompts.Children.Add(SettingsUi.ToggleRow("Confirm the next \"Always allow\"",
            "Show the exact rule and the file it goes in, and ask once more, before the first rule is added. Turns itself off after you confirm",
            () => !vm.AlwaysAllowConfirmed, v => vm.AlwaysAllowConfirmed = !v, vm, nameof(vm.AlwaysAllowConfirmed)));
        prompts.Children.Add(SettingsUi.RowDivider());
        prompts.Children.Add(SettingsUi.ToggleRow("Keyboard shortcuts",
            "Allow or deny the prompt on screen from anywhere, without clicking. Only while a prompt shows and its buttons are awake",
            () => vm.PromptKeysEnabled, v => vm.PromptKeysEnabled = v, vm, nameof(vm.PromptKeysEnabled)));
        bool? recording = null; // true = the Allow shortcut, false = Deny
        var keyWarn = Caption("");
        keyWarn.Foreground = Theme.DangerBrush;
        keyWarn.Visibility = Visibility.Collapsed;
        var (allowRow, allowChip, allowChange) = KeyRow("Allow");
        var (denyRow, denyChip, denyChange) = KeyRow("Deny");
        void ShowKeys()
        {
            allowChip.Text = recording == true ? "Press keys…" : PaletteTabView.HotkeyLabel(vm.AllowKey.Mods, vm.AllowKey.Key);
            denyChip.Text = recording == false ? "Press keys…" : PaletteTabView.HotkeyLabel(vm.DenyKey.Mods, vm.DenyKey.Key);
            allowChange.SetContent(null!, recording == true ? "Cancel" : "Change");
            denyChange.SetContent(null!, recording == false ? "Cancel" : "Change");
            allowRow.Visibility = denyRow.Visibility = vm.PromptKeysEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (!vm.PromptKeysEnabled) keyWarn.Visibility = Visibility.Collapsed;
        }
        void Record(bool allow)
        {
            recording = recording == allow ? null : allow;
            keyWarn.Visibility = Visibility.Collapsed;
            ShowKeys();
            if (recording != null) Focus(FocusState.Programmatic);
        }
        allowChange.Click += () => Record(true);
        denyChange.Click += () => Record(false);
        IsTabStop = false;
        KeyDown += (_, e) =>
        {
            if (recording is not { } allow) return;
            e.Handled = true;
            var key = e.Key;
            if (key == Windows.System.VirtualKey.Escape) { recording = null; ShowKeys(); return; }
            if (key is Windows.System.VirtualKey.Control or Windows.System.VirtualKey.Menu or Windows.System.VirtualKey.Shift
                or Windows.System.VirtualKey.LeftWindows or Windows.System.VirtualKey.RightWindows or Windows.System.VirtualKey.LeftControl
                or Windows.System.VirtualKey.RightControl or Windows.System.VirtualKey.LeftMenu or Windows.System.VirtualKey.RightMenu
                or Windows.System.VirtualKey.LeftShift or Windows.System.VirtualKey.RightShift) return;
            bool Down(Windows.System.VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            uint mods = (Down(Windows.System.VirtualKey.Menu) ? 0x1u : 0) | (Down(Windows.System.VirtualKey.Control) ? 0x2u : 0) | (Down(Windows.System.VirtualKey.Shift) ? 0x4u : 0);
            string? problem = (mods & 0x3) == 0 ? "Use Ctrl or Alt with a key (for example Ctrl+Alt+Enter), so typing in the terminal can't answer a prompt." : vm.SetPromptKey(allow, mods, (uint)key);
            keyWarn.Text = problem ?? "";
            keyWarn.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
            if (problem == null) recording = null;
            ShowKeys();
        };
        prompts.Children.Add(allowRow);
        prompts.Children.Add(denyRow);
        prompts.Children.Add(keyWarn);
        var promptNote = Caption("Prompts need the latest hooks: if the Hooks card below says Update hooks, update them, then restart open Claude Code sessions.");
        promptNote.Margin = new Thickness(0, Theme.S2, 0, Theme.S1);
        prompts.Children.Add(promptNote);
        stack.Children.Add(SettingsUi.Card(prompts));
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.PromptKeysEnabled)) ShowKeys(); };
        ShowKeys();

        // ---- Hooks ----
        stack.Children.Add(SettingsUi.SectionHeader("Hooks"));
        var hooks = new StackPanel();
        hooks.Children.Add(Caption(
            "Claude Code tells the notch what it's doing through hooks in your Claude Code settings. Each hook runs Dynamic Notch " +
            "for a moment and does nothing when the notch isn't running. Your other settings and hooks stay as they are, and a " +
            "copy of the file is saved before every change."));
        var path = Caption(vm.SettingsPath);
        path.FontFamily = Theme.MonoFont;
        path.IsTextSelectionEnabled = true;
        path.Margin = Theme.GapTopS2;
        hooks.Children.Add(path);
        var hookStatus = Line(semiBold: true);
        hooks.Children.Add(hookStatus);
        var message = Line(); // the last Install / Remove outcome, under the buttons
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = Theme.GapTopS3 };
        var install = new PillButton(Icons.Download, "Install hooks");
        install.Click += async () => await vm.InstallAsync();
        // Remove asks once, inline: "Remove hooks" swaps to Remove / Cancel.
        var remove = new PillButton(null, "Remove hooks", quiet: true) { Margin = Theme.GapLeftS2 };
        var confirm = new PillButton(Icons.Check, "Remove") { Visibility = Visibility.Collapsed, Margin = Theme.GapLeftS2 };
        var cancel = new PillButton(null, "Cancel", quiet: true) { Visibility = Visibility.Collapsed, Margin = Theme.GapLeftS2 };
        ToolTipService.SetToolTip(confirm, "Takes the notch's hooks out of Claude Code's settings");
        bool asking = false;
        string shownLabel = "Install hooks";
        remove.Click += () => { asking = true; Refresh(); };
        cancel.Click += () => { asking = false; Refresh(); };
        confirm.Click += async () => { asking = false; await vm.RemoveAsync(); };
        var backups = new PillButton(Icons.Folder, "Backups", quiet: true) { Margin = Theme.GapLeftS2 };
        ToolTipService.SetToolTip(backups, "Copies of Claude Code's settings saved before each change");
        backups.Click += vm.OpenBackups;
        actions.Children.Add(install);
        actions.Children.Add(remove);
        actions.Children.Add(confirm);
        actions.Children.Add(cancel);
        actions.Children.Add(backups);
        hooks.Children.Add(actions);
        hooks.Children.Add(message);
        stack.Children.Add(SettingsUi.Card(hooks));

        // ---- Sessions ----
        stack.Children.Add(SettingsUi.SectionHeader("Sessions"));
        var sessions = new StackPanel();
        stack.Children.Add(SettingsUi.Card(sessions));

        var log = new PillButton(Icons.Folder, "Open log folder", quiet: true) { Margin = Theme.GapTopS3, HorizontalAlignment = HorizontalAlignment.Left };
        log.Click += vm.OpenLogFolder;
        stack.Children.Add(log);

        Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        void Refresh()
        {
            status.Text = vm.StatusText;
            status.Foreground = Kind(vm.StatusKind);
            retry.Visibility = vm.CanRetry ? Visibility.Visible : Visibility.Collapsed;
            hookStatus.Text = vm.HookText;
            hookStatus.Foreground = Kind(vm.HookKind);
            if (!ReferenceEquals(shownLabel, vm.InstallLabel)) { shownLabel = vm.InstallLabel; install.SetContent(Icons.Download, shownLabel); }
            install.Visibility = vm.CanInstall && !asking ? Visibility.Visible : Visibility.Collapsed;
            remove.Visibility = vm.CanRemove && !asking ? Visibility.Visible : Visibility.Collapsed;
            remove.Margin = install.Visibility == Visibility.Visible ? Theme.GapLeftS2 : new Thickness(0);
            confirm.Visibility = cancel.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
            confirm.Margin = new Thickness(0);
            message.Text = vm.Message;
            message.Visibility = vm.Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            message.Foreground = Kind(vm.MessageKind);
        }

        void RefreshSessions()
        {
            sessions.Children.Clear();
            var list = vm.Sessions;
            if (list.Count == 0)
            {
                var none = Line();
                none.Margin = new Thickness(0);
                none.Text = vm.HookState == HookInstallState.Installed
                    ? "No Claude Code sessions right now. Start one and it shows up here."
                    : "Install the hooks, then start a Claude Code session.";
                none.Foreground = Theme.SecondaryText;
                sessions.Children.Add(none);
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sessions.Children.Add(SettingsUi.RowDivider());
                sessions.Children.Add(SessionRow(list[i]));
            }
        }

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Sessions)) RefreshSessions();
            else
            {
                Refresh();
                if (e.PropertyName == nameof(vm.HookState)) RefreshSessions();
            }
        };
        // The hooks can change behind our back (another copy, an edit by hand): read them again each time the tab shows.
        Loaded += (_, _) => vm.RefreshHooks();
        Refresh();
        RefreshSessions();
    }

    private static FrameworkElement SessionRow(ClaudeSessionInfo s)
    {
        var text = new StackPanel { MinHeight = 40, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = s.Title is { Length: > 0 } t ? $"{s.ProjectName} · {t}" : s.ProjectName,
            Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold,
        };
        ToolTipService.SetToolTip(title, s.Cwd ?? s.Id);
        text.Children.Add(title);
        string detail = ClaudeCodeTabViewModel.StateText(s) + " · " + ClaudeCodeTabViewModel.Ago(s.LastEventAt);
        text.Children.Add(new TextBlock
        {
            Text = detail, Style = SettingsUi.StyleOf("CaptionText"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
            Foreground = Kind(ClaudeCodeTabViewModel.StateKind(s)),
        });
        return text;
    }

    /// <summary>A shortcut row: its name, the keys in a chip, and Change (which records the next key press).</summary>
    private static (Grid Row, TextBlock Chip, PillButton Change) KeyRow(string name)
    {
        var row = new Grid { MinHeight = 40, Margin = Theme.GapTopS1 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = name, Style = SettingsUi.StyleOf("BaseText"), VerticalAlignment = VerticalAlignment.Center });
        var text = new TextBlock { FontFamily = Theme.MonoFont, FontSize = Theme.FontCaption + 1, Foreground = Theme.PrimaryText };
        var chip = new Border
        {
            Background = Theme.InputBrush, BorderBrush = Theme.CardBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 3, 10, 4), VerticalAlignment = VerticalAlignment.Center, Margin = Theme.GapLeftS3, Child = text,
        };
        Grid.SetColumn(chip, 1);
        row.Children.Add(chip);
        var change = new PillButton(null, "Change", quiet: true) { VerticalAlignment = VerticalAlignment.Center, Margin = Theme.GapLeftS2 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(change, $"Change the {name} shortcut");
        Grid.SetColumn(change, 2);
        row.Children.Add(change);
        return (row, text, change);
    }

    private static Microsoft.UI.Xaml.Media.Brush Kind(int kind) => kind switch { 1 => Theme.SuccessBrush, -1 => Theme.DangerBrush, _ => Theme.SecondaryText };

    /// <summary>A title, a caption and a segmented choice.</summary>
    private static FrameworkElement SegmentRow(string title, string caption, (string id, string label)[] options, string value, Action<string> set)
    {
        var box = new StackPanel();
        box.Children.Add(new TextBlock
        {
            Text = title, Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, Theme.S1, 0, 0),
        });
        var text = Caption(caption);
        text.Margin = Theme.GapTopS1;
        box.Children.Add(text);
        var seg = new Segmented(options) { Margin = new Thickness(0, Theme.S2, 0, Theme.S1), Value = value };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(seg, title);
        seg.Selected += v => set(v);
        box.Children.Add(seg);
        return box;
    }

    /// <summary>The role overrides: one row per agent name (name box, role list, remove), and Add.</summary>
    private static FrameworkElement RoleOverrides(ClaudeCodeTabViewModel vm)
    {
        var box = new StackPanel();
        box.Children.Add(new TextBlock
        {
            Text = "Agent roles", Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, Theme.S1, 0, 0),
        });
        var note = Caption("Each subagent's outfit is picked from its name and task (Explore → Explorer, Plan → Planner, \"test\" → Tester…). " +
            "Give an agent's name (its type, e.g. db-migrator) a fixed role here.");
        note.Margin = Theme.GapTopS1;
        box.Children.Add(note);
        var rows = new StackPanel { Spacing = Theme.S1, Margin = new Thickness(0, Theme.S2, 0, 0) };
        box.Children.Add(rows);
        var roleNames = Enum.GetNames<DynamicNotch.Mascots.MascotRole>();
        var entries = new List<(TextBox Name, ComboBox Role)>();
        void Save() => vm.SetRoleOverrides(entries.Select(e => (e.Name.Text, (e.Role.SelectedItem as string) ?? "")));
        void AddRow(string name, string role)
        {
            var g = new Grid { ColumnSpacing = Theme.S2 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var nameBox = new TextBox
            {
                PlaceholderText = "Agent name", Text = name, FontSize = Theme.FontBody, Height = Theme.SettingsFieldHeight,
                Padding = Theme.SettingsFieldPadding, VerticalContentAlignment = VerticalAlignment.Center,
            };
            var roleBox = new ComboBox { ItemsSource = roleNames, SelectedItem = roleNames.FirstOrDefault(r => r.Equals(role, StringComparison.OrdinalIgnoreCase)) ?? roleNames[^1], HorizontalAlignment = HorizontalAlignment.Stretch, Height = Theme.SettingsFieldHeight };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(roleBox, "Role");
            var remove = new PillButton(Icons.Close, "", quiet: true) { Compact = true, VerticalAlignment = VerticalAlignment.Center, Tooltip = "Remove" };
            Grid.SetColumn(roleBox, 1);
            Grid.SetColumn(remove, 2);
            g.Children.Add(nameBox);
            g.Children.Add(roleBox);
            g.Children.Add(remove);
            var entry = (nameBox, roleBox);
            entries.Add(entry);
            rows.Children.Add(g);
            nameBox.LostFocus += (_, _) => Save();
            roleBox.SelectionChanged += (_, _) => Save();
            remove.Click += () => { entries.Remove(entry); rows.Children.Remove(g); Save(); };
        }
        foreach (var (name, role) in vm.RoleOverrides) AddRow(name, role);
        var add = new PillButton(Icons.Plus, "Add a role", quiet: true) { Compact = true, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, Theme.S2, 0, Theme.S1) };
        add.Click += () => AddRow("", "General");
        box.Children.Add(add);
        return box;
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text, Style = SettingsUi.StyleOf("CaptionText"), Foreground = Theme.SecondaryText,
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
    };

    private static TextBlock Line(bool semiBold = false)
    {
        var t = new TextBlock { FontSize = Theme.FontBody, TextWrapping = TextWrapping.Wrap, Margin = Theme.GapTopS2 };
        if (semiBold) { t.FontFamily = Theme.FontSemiBold; t.FontWeight = FontWeights.SemiBold; }
        else t.FontFamily = Theme.Font;
        return t;
    }
}
