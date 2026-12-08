using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DynamicNotch.Views;

/// <summary>
/// Dev (`DynamicNotch.exe --progress-debug`): a small window of buttons that put the notch's progress indicators into
/// every state, with fake data only. Nothing is read from or changed on the PC, nothing is written to settings.json and
/// nothing is fetched: the battery and Claude usage overrides replace the real values until "Real data" is pressed.
/// </summary>
internal sealed class ProgressDebugWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly NotchWindow _notch;
    private double _five = 30, _week = 20;
    private bool _charging;

    public ProgressDebugWindow(MainViewModel vm, NotchWindow notch)
    {
        _vm = vm;
        _notch = notch;
        Title = "Progress indicators (debug)";
        var stack = new StackPanel { Spacing = 6, Padding = new Thickness(16) };

        Section(stack, "Style");
        Row(stack, ("Ring", () => ProgressIndicator.SetGlobalStyle(ProgressStyle.Ring, true)),
                   ("Pill", () => ProgressIndicator.SetGlobalStyle(ProgressStyle.Pill, true)));
        Row(stack, ("Colour-blind glyphs on", () => ProgressIndicator.SetColorBlindGlyphs(true, true)),
                   ("off", () => ProgressIndicator.SetColorBlindGlyphs(false, true)));
        Row(stack, ("Open notch", () => _notch.DevSetOpen(true)), ("Close notch", () => _notch.DevSetOpen(false)),
                   ("Dump state", () => File.AppendAllText(Path.Combine(SettingsService.DataFolder, "progress-debug.log"),
                       $"[{DateTime.Now:HH:mm:ss}] {_notch.DevDescribe()}{Environment.NewLine}")));

        Section(stack, "Battery");
        Row(stack, ("High 82%", () => Battery(82)), ("Mid 35%", () => Battery(35)), ("Low 15%", () => Battery(15)), ("Critical 6%", () => Battery(6)));
        Row(stack, ("Charging on", () => { _charging = true; Battery(_vm.Status.BatteryPercent < 0 ? 44 : _vm.Status.BatteryPercent); }),
                   ("Charging off", () => { _charging = false; Battery(_vm.Status.BatteryPercent < 0 ? 44 : _vm.Status.BatteryPercent); }),
                   ("100% plugged in", () => { _charging = true; Battery(100); }));
        Row(stack, ("Step +1%", () => Battery(Math.Min(100, _vm.Status.BatteryPercent + 1))), ("Step −1%", () => Battery(Math.Max(0, _vm.Status.BatteryPercent - 1))),
                   ("Real battery", () => _vm.Status.DevSetBattery(-1, false)));

        Section(stack, "Show battery (overrides the setting, not saved)");
        Row(stack, ("Always", () => _notch.DevBatteryShow = "always"), ("Below 50%", () => _notch.DevBatteryShow = "below50"),
                   ("Below 20%", () => _notch.DevBatteryShow = "below20"), ("Charging or low", () => _notch.DevBatteryShow = "charginglow"));
        Row(stack, ("Use the setting", () => _notch.DevBatteryShow = null));

        Section(stack, "Claude usage (5-hour / weekly)");
        Row(stack, ("Low 20 / 10", () => Usage(20, 10)), ("Mid 62 / 40", () => Usage(62, 40)), ("High 86 / 55", () => Usage(86, 55)), ("95%+ 97 / 70", () => Usage(97, 70)));
        Row(stack, ("Auto → 5h (70 / 40)", () => Usage(70, 40)), ("Auto → wk (30 / 75)", () => Usage(30, 75)), ("5h +5", () => Usage(Math.Min(100, _five + 5), _week)));
        Row(stack, ("Reset 5-hour", () => _notch.DevUsageReset(true)), ("Reset weekly", () => _notch.DevUsageReset(false)),
                   ("Real usage", () => _vm.Usage.DevSetSnapshot(null)));

        Section(stack, "Hover expansion");
        Row(stack, ("Closed battery", () => _notch.DevHover(true, "battery", true)), ("Closed usage", () => _notch.DevHover(true, "usage", true)),
                   ("Release closed", () => _notch.DevHover(true, "battery", false)));
        Row(stack, ("Open battery", () => Hover("battery")), ("Open 5h", () => Hover("fivehour")), ("Open wk", () => Hover("weekly")),
                   ("Release open", () => { foreach (var w in new[] { "battery", "fivehour", "weekly" }) _notch.DevHover(false, w, false); }));

        Section(stack, "Notes");
        stack.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12,
            Text = "Closed hover needs the notch closed; open hover needs it open (Open notch). Breathing and the bolt pulse stop in " +
                   "performance mode and while the notch is hidden. Time estimates are faked while the battery is overridden.",
        });

        Content = new ScrollViewer { Content = stack };
        try { AppWindow.Resize(new Windows.Graphics.SizeInt32(560, 900)); } catch { }
    }

    private void Battery(double pct) => _vm.Status.DevSetBattery(pct, _charging);

    private void Usage(double five, double week)
    {
        _five = five; _week = week;
        var now = DateTimeOffset.Now;
        _vm.Usage.DevSetSnapshot(new UsageSnapshot(
            new UsageWindow("five_hour", "5-hour", five, now.AddMinutes(80)),
            new UsageWindow("seven_day", "Weekly", week, now.AddDays(3).AddHours(5)),
            Array.Empty<UsageWindow>(), now));
    }

    private void Hover(string which)
    {
        foreach (var w in new[] { "battery", "fivehour", "weekly" }) _notch.DevHover(false, w, w == which);
    }

    private static void Section(StackPanel stack, string title) =>
        stack.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });

    private static void Row(StackPanel stack, params (string label, Action click)[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (label, click) in buttons)
        {
            var b = new Button { Content = label, Padding = new Thickness(10, 4, 10, 4) };
            b.Click += (_, _) => click();
            row.Children.Add(b);
        }
        stack.Children.Add(row);
    }
}
