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
        notch.Children.Add(SettingsUi.RowDivider());
        notch.Children.Add(SettingsUi.ToggleRow("Celebrate when a task finishes",
            "A short flash and tick at 100 % before the notch goes back to normal",
            () => vm.CompletionMoment, v => vm.CompletionMoment = v, vm, nameof(vm.CompletionMoment)));
        var style = Caption("The bar follows Customise ▸ Progress style (Ring or Pill), like the battery and usage indicators.");
        style.Margin = new Thickness(0, Theme.S1, 0, Theme.S1);
        notch.Children.Add(style);
        stack.Children.Add(SettingsUi.Card(notch));

        // ---- The Claude page ----
        stack.Children.Add(SettingsUi.SectionHeader("Claude page"));
        var page = new StackPanel();
        page.Children.Add(SettingsUi.ToggleRow("Stop button",
            "\"Stop after this step\" on the Claude page ends a session's turn before its next step (not mid-reply, and not while it waits for your permission)",
            () => vm.StopEnabled, v => vm.StopEnabled = v, vm, nameof(vm.StopEnabled)));
        var pageNote = Caption("The page lists every open session's tasks, agents and context use. Add, move or hide it in Settings ▸ Layout.");
        pageNote.Margin = new Thickness(0, Theme.S1, 0, Theme.S1);
        page.Children.Add(pageNote);
        stack.Children.Add(SettingsUi.Card(page));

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

    private static Microsoft.UI.Xaml.Media.Brush Kind(int kind) => kind switch { 1 => Theme.SuccessBrush, -1 => Theme.DangerBrush, _ => Theme.SecondaryText };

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
