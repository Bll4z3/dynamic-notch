using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// "Notch Link" tab: the on/off switch with the live status (and Retry after a failure), this PC's addresses for
/// connecting by hand, Pair a phone (QR code, code, countdown, copy link), the paired phones with Unpair, the Windows
/// Firewall card (Allow through firewall) and Open log folder.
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

        // ---- Pairing ----
        stack.Children.Add(Section("Pair a phone"));
        var pair = new StackPanel();
        var pairIntro = new TextBlock
        {
            Text = "Scan the QR code with the Notch Link app on your phone. Only paired phones can connect, and the connection is encrypted.",
            Style = SettingsUi.StyleOf("CaptionText"), Foreground = Theme.SecondaryText, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
        };
        var pairButton = new PillButton(Icons.Phone, "Pair a phone") { Margin = Theme.GapTopS3, HorizontalAlignment = HorizontalAlignment.Left };
        pairButton.Click += vm.StartPairing;
        var pairOff = Line();
        pairOff.Text = "Turn on Notch Link to pair a phone.";
        pairOff.Foreground = Theme.SecondaryText;
        // QR code (white quiet zone so phone cameras lock on) with the code, countdown and actions beside it.
        var qrPanel = new Grid { Margin = Theme.GapTopS3 };
        qrPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        qrPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Theme.S4) });
        qrPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var qrImage = new Image { Width = 184, Height = 184, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        var qrFrame = new Border
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = Theme.Radius,
            Padding = new Thickness(Theme.S2), Child = qrImage, VerticalAlignment = VerticalAlignment.Top,
        };
        qrPanel.Children.Add(qrFrame);
        var qrSide = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(qrSide, 2);
        qrSide.Children.Add(new TextBlock { Text = "Pairing code", Style = SettingsUi.StyleOf("CaptionText"), Foreground = Theme.SecondaryText });
        var code = new TextBlock { FontFamily = Theme.MonoFont, FontSize = Theme.FontTitle + 6, IsTextSelectionEnabled = true, Margin = Theme.GapTopS1 };
        qrSide.Children.Add(code);
        var countdown = Line();
        countdown.Foreground = Theme.SecondaryText;
        qrSide.Children.Add(countdown);
        qrSide.Children.Add(new TextBlock
        {
            Text = "On your phone: Notch Link ▸ Pair with PC, then point the camera at the code. Then allow the phone in the notch.",
            Style = SettingsUi.StyleOf("CaptionText"), Foreground = Theme.SecondaryText, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None, Margin = Theme.GapTopS2,
        });
        var qrActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = Theme.GapTopS3 };
        var copyLink = new PillButton(Icons.Copy, "Copy pairing link", quiet: true);
        ToolTipService.SetToolTip(copyLink, "For a debug build of the phone app or the Android emulator, which can't scan");
        copyLink.Click += vm.CopyPairingLink;
        var cancelPair = new PillButton(null, "Cancel", quiet: true) { Margin = Theme.GapLeftS2 };
        cancelPair.Click += vm.CancelPairing;
        qrActions.Children.Add(copyLink);
        qrActions.Children.Add(cancelPair);
        qrSide.Children.Add(qrActions);
        qrPanel.Children.Add(qrSide);
        var pairStatus = Line();
        pair.Children.Add(pairIntro);
        pair.Children.Add(pairButton);
        pair.Children.Add(pairOff);
        pair.Children.Add(qrPanel);
        pair.Children.Add(pairStatus);
        stack.Children.Add(SettingsUi.Card(pair));

        // ---- Paired phones ----
        stack.Children.Add(Section("Paired phones"));
        var devices = new StackPanel();
        stack.Children.Add(SettingsUi.Card(devices));
        byte[]? shownQr = null;

        void RefreshDevices()
        {
            devices.Children.Clear();
            var list = vm.Devices;
            if (list.Count == 0)
            {
                var none = Line();
                none.Margin = new Thickness(0);
                none.Text = "No phones paired yet.";
                none.Foreground = Theme.SecondaryText;
                devices.Children.Add(none);
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) devices.Children.Add(SettingsUi.RowDivider());
                devices.Children.Add(DeviceRow(list[i]));
            }
        }

        FrameworkElement DeviceRow(NotchLinkTabViewModel.DeviceRow d)
        {
            var g = new Grid { MinHeight = 40 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = d.Name, Style = SettingsUi.StyleOf("BaseText"), FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock
            {
                Text = d.Detail, Style = SettingsUi.StyleOf("CaptionText"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
                Foreground = d.Connected ? Theme.SuccessBrush : Theme.SecondaryText,
            });
            g.Children.Add(text);
            // Unpair asks once, inline: "Unpair" swaps to "Unpair <phone>?" with Unpair / Cancel.
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = Theme.GapLeftS2 };
            var unpair = new PillButton(null, "Unpair", quiet: true);
            var confirm = new PillButton(Icons.Check, "Unpair") { Visibility = Visibility.Collapsed };
            var cancel = new PillButton(null, "Cancel", quiet: true) { Visibility = Visibility.Collapsed, Margin = Theme.GapLeftS2 };
            ToolTipService.SetToolTip(confirm, $"{d.Name} won't be able to connect until you pair it again");
            void Asking(bool on)
            {
                unpair.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
                confirm.Visibility = cancel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
            unpair.Click += () => Asking(true);
            cancel.Click += () => Asking(false);
            confirm.Click += async () => await vm.UnpairAsync(d.DeviceId);
            actions.Children.Add(unpair);
            actions.Children.Add(confirm);
            actions.Children.Add(cancel);
            Grid.SetColumn(actions, 1);
            g.Children.Add(actions);
            return g;
        }

        async void RefreshPairing()
        {
            bool showing = vm.Pairing != null;
            pairButton.Visibility = vm.CanPair && !showing ? Visibility.Visible : Visibility.Collapsed;
            pairOff.Visibility = vm.CanPair ? Visibility.Collapsed : Visibility.Visible;
            qrPanel.Visibility = showing ? Visibility.Visible : Visibility.Collapsed;
            code.Text = vm.Pairing?.Code ?? "";
            countdown.Text = vm.PairingCountdown;
            pairStatus.Text = vm.PairingStatus;
            pairStatus.Visibility = vm.PairingStatus.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            pairStatus.Foreground = vm.PairingStatusKind switch { 1 => Theme.SuccessBrush, -1 => Theme.DangerBrush, _ => Theme.SecondaryText };
            var png = vm.QrPng;
            if (png == null) { qrImage.Source = null; shownQr = null; return; }
            if (ReferenceEquals(shownQr, png)) return;
            shownQr = png;
            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var w = new Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0)))
            {
                w.WriteBytes(png);
                await w.StoreAsync();
                await w.FlushAsync();
            }
            ms.Seek(0);
            await bmp.SetSourceAsync(ms);
            if (ReferenceEquals(shownQr, png)) qrImage.Source = bmp;
        }

        // ---- Test message (temporary, until the Phone page in Phase 5) ----
        var testHeader = Section("Test message");
        var test = new StackPanel();
        test.Children.Add(new TextBlock
        {
            Text = "Send a message to the connected phone. A stand-in until the Phone page arrives.",
            Style = SettingsUi.StyleOf("CaptionText"), Foreground = Theme.SecondaryText, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
        });
        var testRow = new Grid { Margin = Theme.GapTopS2 };
        testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var testBox = new TextBox
        {
            PlaceholderText = "Hello from the PC", FontFamily = Theme.Font, FontSize = Theme.FontBody,
            Height = Theme.SettingsFieldHeight, Padding = Theme.SettingsFieldPadding, VerticalContentAlignment = VerticalAlignment.Center,
        };
        InputStyle.Apply(testBox);
        testBox.PlaceholderForeground = Theme.TertiaryText;
        var testSend = new PillButton(Icons.ArrowUp, "Send") { Margin = Theme.GapLeftS2, VerticalAlignment = VerticalAlignment.Center };
        async void SendTest()
        {
            if (await vm.SendTestAsync(testBox.Text)) testBox.Text = "";
        }
        testSend.Click += SendTest;
        testBox.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { SendTest(); e.Handled = true; } };
        Grid.SetColumn(testSend, 1);
        testRow.Children.Add(testBox);
        testRow.Children.Add(testSend);
        test.Children.Add(testRow);
        var testResult = Line();
        testResult.Foreground = Theme.SecondaryText;
        test.Children.Add(testResult);
        var testCard = SettingsUi.Card(test);
        stack.Children.Add(testHeader);
        stack.Children.Add(testCard);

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
            Text = "Notch Link is in development: paired phones can connect over an encrypted link and send test messages. " +
                   "The chat page comes next.",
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
            testHeader.Visibility = testCard.Visibility = vm.CanSendTest ? Visibility.Visible : Visibility.Collapsed;
            testResult.Text = vm.TestResult;
            testResult.Visibility = vm.TestResult.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Devices)) RefreshDevices();
            else if (e.PropertyName is nameof(vm.PairingCountdown)) countdown.Text = vm.PairingCountdown;
            else { Refresh(); RefreshPairing(); }
        };
        Refresh();
        RefreshPairing();
        RefreshDevices();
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
