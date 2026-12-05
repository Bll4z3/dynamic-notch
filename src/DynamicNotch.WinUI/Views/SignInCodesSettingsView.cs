using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.System;

namespace DynamicNotch.Views;

/// <summary>
/// Settings ▸ Pills ▸ Sign-in codes: a card with the notification switch and the privacy switches, and a Gmail card
/// (address, app password with show / hide, "Get an app password" link, Connect / Disconnect / Test connection and the
/// live status). Same look as the Claude API key section: the password box is cleared once it's saved.
/// </summary>
internal static class SignInCodesSettingsView
{
    public static void AddTo(Panel stack, SignInCodesViewModel vm, Func<string, TextBlock> section)
    {
        stack.Children.Add(section("Sign-in codes"));
        var rows = new StackPanel();
        rows.Children.Add(SettingsUi.ToggleRow("Detect codes from notifications", "Shows one-time codes from new notifications with a Copy button (Setup install)",
            () => vm.FromNotifications, v => vm.FromNotifications = v, vm, nameof(vm.FromNotifications)));
        rows.Children.Add(SettingsUi.RowDivider());
        rows.Children.Add(SettingsUi.ToggleRow("Blur code until hover", "The digits stay blurred until the pointer is over the pill",
            () => vm.BlurUntilHover, v => vm.BlurUntilHover = v, vm, nameof(vm.BlurUntilHover)));
        rows.Children.Add(SettingsUi.RowDivider());
        rows.Children.Add(SettingsUi.ToggleRow("Clear clipboard after 2 minutes", "Only if the copied code is still on the clipboard",
            () => vm.ClearClipboard, v => vm.ClearClipboard = v, vm, nameof(vm.ClearClipboard)));
        rows.Children.Add(SettingsUi.RowDivider());
        rows.Children.Add(SettingsUi.ToggleRow("Hide codes in full screen", "Held back during presentations and games, shown after if still fresh",
            () => vm.HideInFullscreen, v => vm.HideInFullscreen = v, vm, nameof(vm.HideInFullscreen)));
        stack.Children.Add(SettingsUi.Card(rows));

        var gmail = SettingsUi.Card(new GmailCard(vm));
        gmail.Margin = Theme.GapTopS2;
        stack.Children.Add(gmail);
    }

    private sealed class GmailCard : StackPanel
    {
        private readonly SignInCodesViewModel _vm;
        private readonly TextBox _address = new();
        private readonly PasswordBox _password = new();
        private readonly IconButton _eye;
        private readonly PillButton _connect, _disconnect;
        private readonly TextBlock _status = new(), _test = new(), _error = new();

        public GmailCard(SignInCodesViewModel vm)
        {
            _vm = vm;
            Children.Add(new TextBlock { Text = "Gmail", Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold });
            Children.Add(new TextBlock
            {
                Text = "Also spot codes in new Gmail messages. The inbox is opened read-only: nothing is marked read, moved or changed. " +
                       "The app password is encrypted on this PC.",
                Style = SettingsUi.StyleOf("CaptionText"), Foreground = Theme.SecondaryText, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Margin = Theme.GapTopS1,
            });

            var linkText = new TextBlock { FontFamily = Theme.Font, FontSize = Theme.FontBody, Margin = Theme.GapTopS2, TextWrapping = TextWrapping.Wrap };
            var link = new Hyperlink { Foreground = Theme.AccentBrush, UnderlineStyle = UnderlineStyle.None };
            link.Inlines.Add(new Run { Text = "Get an app password" });
            link.Click += (_, _) => SignInCodesViewModel.OpenAppPasswordPage(); // opens the browser only when clicked
            linkText.Inlines.Add(link);
            linkText.Inlines.Add(new Run { Text = "  ·  needs 2-Step Verification on your Google account", Foreground = Theme.TertiaryText });
            Children.Add(linkText);

            _address.PlaceholderText = "you@gmail.com";
            _address.Text = vm.SavedAddress;
            _address.Margin = Theme.GapTopS3;
            Field(_address);
            _address.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { _password.Focus(FocusState.Programmatic); e.Handled = true; } };
            Children.Add(_address);

            var passwordRow = new Grid { Margin = Theme.GapTopS2 };
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _password.PlaceholderText = "App password (16 letters)";
            _password.PasswordRevealMode = PasswordRevealMode.Hidden;
            Field(_password);
            _password.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { Connect(); e.Handled = true; } };
            passwordRow.Children.Add(_password);
            _eye = new IconButton(26, Theme.IconSmall) { Icon = Icons.Eye, Foreground = Theme.SecondaryText, Tooltip = "Show / hide", Margin = Theme.GapLeftS1, VerticalAlignment = VerticalAlignment.Center };
            _eye.Click += ToggleReveal;
            Grid.SetColumn(_eye, 1);
            passwordRow.Children.Add(_eye);
            Children.Add(passwordRow);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = Theme.GapTopS3 };
            _connect = new PillButton(Icons.Check, "Connect");
            _connect.Click += Connect;
            actions.Children.Add(_connect);
            _disconnect = new PillButton(Icons.Delete, "Disconnect", quiet: true) { Margin = Theme.GapLeftS2 };
            _disconnect.Click += () => { _vm.Disconnect(); _password.Password = ""; };
            actions.Children.Add(_disconnect);
            var test = new PillButton(Icons.Sparkle, "Test connection", quiet: true) { Margin = Theme.GapLeftS2 };
            test.Click += async () => await _vm.TestAsync(_address.Text, _password.Password);
            actions.Children.Add(test);
            Children.Add(actions);

            foreach (var t in new[] { _error, _status, _test })
            {
                t.FontSize = Theme.FontBody;
                t.TextWrapping = TextWrapping.Wrap;
                t.Margin = Theme.GapTopS2;
            }
            _error.Foreground = Theme.DangerBrush;
            _status.Margin = Theme.GapTopS3;
            _test.FontFamily = Theme.FontSemiBold;
            _test.FontWeight = FontWeights.SemiBold;
            Children.Add(_error);
            Children.Add(_status);
            Children.Add(_test);

            vm.PropertyChanged += (_, _) => Refresh();
            Refresh();
        }

        private static void Field(Control box)
        {
            box.FontFamily = Theme.MonoFont;
            box.FontSize = Theme.FontBody;
            box.Height = Theme.SettingsFieldHeight;
            box.Padding = Theme.SettingsFieldPadding;
            box.VerticalContentAlignment = VerticalAlignment.Center;
            InputStyle.Apply(box);
            // The resource alone didn't dim a TextBox's placeholder here (it looked like a typed address).
            if (box is TextBox text) text.PlaceholderForeground = Theme.TertiaryText;
        }

        private void Refresh()
        {
            _error.Text = _vm.ConnectError;
            _error.Visibility = _vm.ConnectError.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _status.Text = _vm.GmailStatusText;
            _status.Foreground = _vm.GmailStatusKind switch { 1 => Theme.SuccessBrush, -1 => Theme.DangerBrush, _ => Theme.SecondaryText };
            _test.Text = _vm.TestText;
            _test.Visibility = _vm.TestText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _test.Foreground = _vm.TestState switch
            {
                GmailTestState.Works => Theme.SuccessBrush,
                GmailTestState.Rejected or GmailTestState.Unreachable or GmailTestState.Missing => Theme.DangerBrush,
                _ => Theme.SecondaryText,
            };
            _disconnect.Active = _vm.IsConnected;
            _connect.SetContent(Icons.Check, _vm.IsConnected ? "Save" : "Connect");
        }

        private void ToggleReveal()
        {
            bool reveal = _password.PasswordRevealMode != PasswordRevealMode.Visible;
            _password.PasswordRevealMode = reveal ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
            _eye.Icon = reveal ? Icons.EyeOff : Icons.Eye;
            _password.Focus(FocusState.Programmatic);
        }

        private void Connect()
        {
            if (!_vm.Connect(_address.Text, _password.Password)) return;
            _password.Password = ""; // never show the app password after saving
            _address.Text = _vm.SavedAddress;
        }
    }
}
