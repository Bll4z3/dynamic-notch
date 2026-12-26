using System.IO;
using System.Text;
using System.Text.Json;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;

namespace DynamicNotch.Views;

/// <summary>
/// Dev: <c>DynamicNotch.exe --pages-selftest [--out report.txt]</c> checks the timed eases behind the Smooth page change
/// (curve, delay, carrying on from mid-way), the Clipboard page's two heights, and that the saved settings and an exported
/// file keep the page change and the Shelf's state. Headless, reads and writes no settings; exit code 1 if any check fails.
/// </summary>
internal static class PageMotionSelfTest
{
    public static void Run(string[] args)
    {
        int outIdx = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        string outPath = outIdx >= 0 && outIdx + 1 < args.Length ? args[outIdx + 1] : Path.Combine(Path.GetTempPath(), "pages-selftest.txt");
        var sb = new StringBuilder();
        int failed = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failed++;
            sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  (" + detail + ")" : "")}");
        }
        static bool Near(double a, double b, double by = 1e-6) => Math.Abs(a - b) < by;
        try
        {
            // ---- The curve: cubic-bezier(0.23, 1, 0.32, 1), points worked out from its parametric form ----
            foreach (double u in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 })
            {
                double x = 3 * (1 - u) * (1 - u) * u * 0.23 + 3 * (1 - u) * u * u * 0.32 + u * u * u, y = 1 - Math.Pow(1 - u, 3);
                Check($"curve at x={x:0.000}", Near(Ease.OutAt(x).value, y, 1e-4), $"{y:0.000}");
                Check($"slope at x={x:0.000}", Near(Ease.OutAt(x).slope, (Ease.OutAt(x + 1e-4).value - Ease.OutAt(x - 1e-4).value) / 2e-4, 1e-2));
            }

            // ---- A timed ease: holds through its delay, lands exactly on time ----
            var m = new SpringModel(Motion.Page, 0);
            double t0 = SpringModel.Now;
            m.EaseTo(1, 0.34, 0.08);
            Check("holds during the delay", m.ValueAt(t0 + 0.07) == 0);
            Check("moving after the delay", m.ValueAt(t0 + 0.12) > 0.1);
            Check("done at delay + duration", m.ValueAt(t0 + 0.43) == 1 && m.ValueAt(t0 + 0.40) < 1);
            Check("remaining time", Near(m.RemainingDuration, 0.42, 0.02));

            // ---- Interrupting it mid-way starts from where it is ----
            var leave = new SpringModel(Motion.Page, 1);
            leave.EaseTo(0, 0.22);
            Thread.Sleep(30);
            double before = leave.Value;
            leave.EaseTo(1, 0.34);
            double after = leave.Value;
            Check("mid-way when interrupted", before is > 0.05 and < 0.95, $"{before:0.000}");
            Check("turns round without a jump", Math.Abs(after - before) < 0.05, $"{before:0.000} then {after:0.000}");
            Thread.Sleep(20);
            double at = leave.Value;
            leave.SetTarget(0, Motion.Page);
            Check("a spring takes over from mid-way too", Math.Abs(leave.Value - at) < 0.05);
            leave.Snap(1);
            Check("snap ends an ease", leave.Value == 1 && leave.RemainingDuration == 0);

            // ---- Heights ----
            Check("Shelf closed: the page is a normal page", Theme.ExpandedHeight + ClipLayout.PageExtraHeight(false) == Theme.ExpandedHeight && Theme.ExpandedHeight == 312);
            Check("Shelf open: as before", Theme.ExpandedHeight + ClipLayout.PageExtraHeight(true) == 368);

            // ---- Settings ----
            foreach (var (json, want) in new[] { ("true", "depth"), ("false", "slide"), ("\"smooth\"", "smooth"), ("\"slide\"", "slide"), ("\"depth\"", "depth"), ("\"other\"", "depth"), ("null", "depth") })
            {
                var s = JsonSerializer.Deserialize<AppSettings>($"{{\"Custom\":{{\"PageTransition\":{json}}}}}")!;
                Check($"saved page change {json} loads as {want}", s.Custom.Sanitize().PageTransition == want);
            }
            Check("an older file: depth, Shelf open", JsonSerializer.Deserialize<AppSettings>("{}") is { ShelfOpen: true, Custom.PageTransition: "depth" });
            foreach (var style in new[] { "depth", "slide", "smooth" })
            foreach (bool open in new[] { true, false })
            {
                var from = new AppSettings { ShelfOpen = open, Custom = { PageTransition = style } };
                var kept = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(from))!;
                Check($"restart keeps {style}, Shelf {(open ? "open" : "closed")}", kept.ShelfOpen == open && kept.Custom.PageTransition == style);
                var file = JsonSerializer.Deserialize<SettingsExport>(JsonSerializer.Serialize(SettingsExport.From(from)))!;
                var to = new AppSettings { ShelfOpen = !open };
                file.ApplyTo(to);
                Check($"export and import keep {style}, Shelf {(open ? "open" : "closed")}", to.ShelfOpen == open && file.Custom.Clone().Sanitize().PageTransition == style);
            }
        }
        catch (Exception ex) { failed++; sb.AppendLine($"FAIL  crashed: {ex}"); }
        sb.Insert(0, $"Pages selftest: {failed} failed{Environment.NewLine}");
        try { File.WriteAllText(outPath, sb.ToString()); } catch { }
        Console.Out.Write(sb.ToString());
        Environment.Exit(failed > 0 ? 1 : 0);
    }
}
