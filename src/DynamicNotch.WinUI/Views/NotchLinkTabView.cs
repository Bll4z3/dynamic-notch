using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// "Notch Link" tab: the on/off switch with the live status (and Retry after a failure), this PC's addresses for
/// connecting by hand, the Windows Firewall card (Allow through firewall) and Open log folder.
/// Pairing and the paired devices list join this tab in Phase 4.
/// </summary>
internal sealed class NotchLinkTabView : Grid
{
    public NotchLinkTabView(NotchLinkTabViewModel vm)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, Theme.S3, Theme.S2) };
        stack.Children.Add(SettingsUi.Title("Notch Link"));
        stack.Children.Add(SettingsUi.Subtitle("Link your Android phone to the notch over your home Wi-Fi."));

        // ---- Connection ----
        stack.Children.Add(Section("Connection"));
        var rows = new StackPanel();
        rows.Children.Add(SettingsUi.ToggleRow("Notch Link", $"Lets the Notch Link phone app find and connect to this PC (port 52525)",
            () => vm.Enabled, v => vm.Enabled = v, vm, nameof(vm.Enabled)));
        rows.Children.Add(SettingsUi.RowDivider());
        var status = Line(semiBold: true);
        var address = Line();
        address.FontFamily = Theme.MonoFont;
        address.Foreground = Theme.SecondaryText;
        address.IsTextSelectionEnabled = true;
        ToolTipService.SetToolTip(address, "Type one of these into the phone app if it doesn't find the PC by itself");
        var retry = new PillButton(Icons.Retry, "Retry", quiet: true) { Margin = Theme.GapTopS2, HorizontalAlignment = HorizontalAlignment.Left };
        retry.Click += vm.Retry;
        rows.Children.Add(status);
        rows.Children.Add(address);
        rows.Children.Add(retry);
        stack.Children.Add(SettingsUi.Card(rows));

        // ---- Firewall ----
        stack.Children.Add(Section("Windows Firewall"));
        var fw = new StackPanel();
        var fwText = Line();
        fwText.Margin = new Thickness(0);
        var fwActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = Theme.GapTopS3 };
        var allow = new PillButton(Icons.Check, "Allow through firewall");
        allow.Click += async () => await vm.AllowFirewallAsync();
        var check = new PillButton(Icons.Retry, "Check again", quiet: true) { Margin = Theme.GapLeftS2 };
        check.Click += async () => await vm.RefreshFirewallAsync();
        fwActions.Children.Add(allow);
        fwActions.Children.Add(check);
        fw.Children.Add(fwText);
        fw.Children.Add(fwActions);
        stack.Children.Add(SettingsUi.Card(fw));

        // ---- Log ----
        var log = new PillButton(Icons.Folder, "Open log folder", quiet: true) { Margin = Theme.GapTopS3, HorizontalAlignment = HorizontalAlignment.Left };
        log.Click += vm.OpenLogFolder;
        stack.Children.Add(log);
        stack.Children.Add(new TextBlock
        {
            Text = "Notch Link is in development: the phone app can connect and send test messages. Pairing and encryption come next, " +
                   "so only turn this on at home.",
            Style = SettingsUi.StyleOf("CaptionText"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Margin = Theme.GapTopS3,
        });

        Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        void Refresh()
        {
            status.Text = vm.StatusText;
            status.Foreground = vm.StatusKind switch { 1 => Theme.SuccessBrush, -1 => Theme.DangerBrush, _ => Theme.SecondaryText };
            address.Text = vm.AddressText;
            address.Visibility = vm.AddressText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            retry.Visibility = vm.CanRetry ? Visibility.Visible : Visibility.Collapsed;
            fwText.Text = vm.FirewallText;
            fwText.Foreground = vm.FirewallKind switch { 1 => Theme.SuccessBrush, -1 => Theme.DangerBrush, _ => Theme.SecondaryText };
            allow.Visibility = vm.CanAllowFirewall ? Visibility.Visible : Visibility.Collapsed;
        }
        vm.PropertyChanged += (_, _) => Refresh();
        Refresh();
        _ = vm.RefreshFirewallAsync();
    }

    private static TextBlock Section(string text) =>
        new() { Text = text, Style = SettingsUi.StyleOf("SectionText"), Margin = new Thickness(Theme.S1, Theme.S4, 0, Theme.S2) };

    private static TextBlock Line(bool semiBold = false)
    {
        var t = new TextBlock { FontSize = Theme.FontBody, TextWrapping = TextWrapping.Wrap, Margin = Theme.GapTopS2 };
        if (semiBold) { t.FontFamily = Theme.FontSemiBold; t.FontWeight = FontWeights.SemiBold; }
        else t.FontFamily = Theme.Font;
        return t;
    }
}
