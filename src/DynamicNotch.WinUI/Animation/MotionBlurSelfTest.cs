using System.IO;
using System.Text;
using DynamicNotch.Design;
using DynamicNotch.Views;

namespace DynamicNotch.Animation;

/// <summary>
/// Dev: <c>DynamicNotch.exe --blur-selftest [--out report.txt]</c> checks the motion-blur rules headless (no window,
/// no compositor): the on / off gate against <see cref="ClaudeMotion.Plain"/>, the strength factors and cap, the
/// override flag, and that every blur term is sharp (0) where its animation rests. Writes PASS / FAIL per check; exit
/// code 1 if any fails. Runs before the single-instance check, so it works while the notch is running.
/// </summary>
internal static class MotionBlurSelfTest
{
    public static void Run(string[] args)
    {
        int outIdx = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        string outPath = outIdx >= 0 && outIdx + 1 < args.Length ? args[outIdx + 1] : Path.Combine(Path.GetTempPath(), "blur-selftest.txt");
        var sb = new StringBuilder();
        int failed = 0, passed = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (ok) passed++; else failed++;
            sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  (" + detail + ")" : "")}");
        }
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

        try
        {
            // ---- The gate: blur is on only when the switch is on and motion isn't plain ----
            foreach (bool pref in new[] { true, false })
            foreach (bool low in new[] { false, true })
            foreach (bool anim in new[] { true, false })
            foreach (string feel in new[] { "smooth", "snappy", "bouncy", "calm", "reduced" })
            {
                bool expected = pref && !low && anim && feel != "reduced";
                Check($"gate pref={pref} lowPower={low} animations={anim} feel={feel}", MotionBlur.Gate(pref, low, anim, feel) == expected);
            }

            // Same rule as ClaudeMotion.Plain (with this machine's Windows animation setting, which can't be changed here).
            bool savedLow = Motion.LowPower;
            string savedFeel = Motion.Feel;
            double savedSpeed = Motion.Speed;
            try
            {
                foreach (bool low in new[] { false, true })
                foreach (string feel in new[] { "smooth", "reduced" })
                {
                    Motion.LowPower = low;
                    Motion.SetFeel(feel, 1);
                    Check($"gate matches !ClaudeMotion.Plain (lowPower={low}, feel={feel}, animations={Anim.Enabled})",
                        MotionBlur.Gate(true, Motion.LowPower, Anim.Enabled, Motion.Feel) == !ClaudeMotion.Plain);
                }
            }
            finally
            {
                Motion.LowPower = savedLow;
                Motion.SetFeel(savedFeel, savedSpeed);
            }

            // ---- Strength, cap and the dev override ----
            Check("factor subtle", Near(BlurTuning.Factor("subtle"), BlurTuning.Subtle));
            Check("factor standard", Near(BlurTuning.Factor("standard"), BlurTuning.Standard));
            Check("factor strong", Near(BlurTuning.Factor("strong"), BlurTuning.Strong));
            Check("factor unknown falls back to standard", Near(BlurTuning.Factor("loud"), BlurTuning.Standard) && Near(BlurTuning.Factor(null), BlurTuning.Standard));
            Check("subtle < standard < strong", BlurTuning.Subtle < BlurTuning.Standard && BlurTuning.Standard < BlurTuning.Strong);
            double[] radii = { BlurTuning.Entrance, BlurTuning.Page, BlurTuning.Overlay, BlurTuning.Popup, BlurTuning.PopupPanel, BlurTuning.Popover,
                               BlurTuning.Pill, BlurTuning.Collapsed, BlurTuning.ClaudeStrip, BlurTuning.StripText, BlurTuning.MusicMorph,
                               BlurTuning.Item, BlurTuning.Usage, BlurTuning.AskSwap, BlurTuning.AskTurn, BlurTuning.SoftArt };
            Check("every radius > 0", radii.All(r => r > 0));
            Check("strong never exceeds the cap", radii.All(r => BlurExpr.Amount(BlurTuning.Strong, r, 1) <= BlurTuning.Cap));
            Check("amount is capped", Near(BlurExpr.Amount(10, 10, 1), BlurTuning.Cap));
            Check("off (K = 0) draws nothing", radii.All(r => BlurExpr.Amount(0, r, 1) == 0));

            string? savedOverride = MotionBlur.DevOverride;
            try
            {
                MotionBlur.DevOverride = "off";
                Check("--blur off turns the switch off", !MotionBlur.Preference);
                MotionBlur.DevOverride = "strong";
                Check("--blur strong turns it on at strong", MotionBlur.Preference && MotionBlur.Strength == "strong");
                MotionBlur.DevOverride = "subtle";
                Check("--blur subtle sets subtle", MotionBlur.Strength == "subtle");
            }
            finally { MotionBlur.DevOverride = savedOverride; }

            // ---- Terms: sharp where the animation rests, blurred in between ----
            Check("appear: sharp when shown (1)", BlurExpr.AppearValue(1) == 0);
            Check("appear: sharp past an overshoot (1.1)", BlurExpr.AppearValue(1.1) == 0);
            Check("appear: full when hidden (0)", BlurExpr.AppearValue(0) == 1);
            Check("appear: never negative / above 1", Samples().All(x => BlurExpr.AppearValue(x) is >= 0 and <= 1));
            Check("between: sharp at 0 and 1", BlurExpr.BetweenValue(0) == 0 && BlurExpr.BetweenValue(1) == 0);
            Check("between: full halfway", Near(BlurExpr.BetweenValue(0.5), 1));
            Check("between: sharp past an overshoot", BlurExpr.BetweenValue(1.08) == 0 && BlurExpr.BetweenValue(-0.05) == 0);
            Check("between: never negative / above 1", Samples().All(x => BlurExpr.BetweenValue(x) is >= 0 and <= 1));
            Check("page: sharp on every page", Enumerable.Range(0, 12).All(p => BlurExpr.PageValue(p) == 0));
            Check("page: full halfway between pages", Enumerable.Range(0, 11).All(p => Near(BlurExpr.PageValue(p + 0.5), 1)));
            Check("page: symmetric", Near(BlurExpr.PageValue(2.3), BlurExpr.PageValue(2.7)));
            Check("page: never negative / above 1", Samples().All(x => BlurExpr.PageValue(x * 6) is >= 0 and <= 1));

            // ---- Expression text: balanced and non-empty ----
            string[] texts =
            {
                BlurExpr.Appear("N.Act"), BlurExpr.Between("p.v"), BlurExpr.Page("N"),
                BlurExpr.Avg(new[] { "a.Opacity", "b.Opacity" }), BlurExpr.Max(BlurExpr.Page("N"), BlurExpr.Appear("e.Opacity")),
            };
            Check("expressions have balanced brackets", texts.All(Balanced));
            Check("avg of nothing is 1 (an appear term reads it as sharp)", BlurExpr.Avg(Array.Empty<string>()) == "1");
            Check("max of nothing is 0", BlurExpr.Max() == "0");

            // ---- Phases 2-3: the pager term (entrance of the page's blocks, or the page slide) ----
            double PagerTerm(double page, params double[] blocks) =>
                Math.Max(blocks.Length == 0 ? 0 : BlurExpr.AppearValue(blocks.Average()), BlurExpr.PageValue(page) * BlurTuning.Page / BlurTuning.Entrance);
            Check("pager: sharp on every page with the blocks shown", Enumerable.Range(0, 12).All(p => PagerTerm(p, 1, 1, 1) == 0));
            Check("pager: sharp past the blocks' overshoot", PagerTerm(2, 1.06, 1, 1.02) == 0);
            Check("pager: blurred halfway between pages", PagerTerm(1.5, 1, 1) > 0);
            Check("pager: page slide peaks at the Page radius", Near(BlurExpr.Amount(1, BlurTuning.Entrance, PagerTerm(0.5, 1)), BlurTuning.Page));
            Check("pager: fully blurred with the blocks hidden", Near(PagerTerm(3, 0, 0), 1));
            Check("pager: a page without blocks only blurs while sliding", PagerTerm(4) == 0 && PagerTerm(4.5) > 0);

            // ---- Phases 2-3: entrance timing, read from the same numbers as StaggerGroup ----
            double savedSpeed2 = Motion.Speed;
            string savedFeel2 = Motion.Feel;
            bool savedLow2 = Motion.LowPower;
            try
            {
                Motion.LowPower = false;
                Motion.SetFeel("smooth", 1);
                double settleIn = BlurTiming.Settle(Motion.StaggerIn), fadeOut = BlurTiming.Settle(Motion.FadeOut, 1, 0);
                Check("settle times are positive and finite", settleIn > 0.05 && settleIn < 3 && fadeOut > 0.02 && fadeOut < 3, $"in {settleIn:0.000}s, out {fadeOut:0.000}s");
                var b1 = new BlurTiming.Block(1);
                var b5 = new BlurTiming.Block(5);
                Check("show tail of the first block = its settle", Near(BlurTiming.ShowTail(new[] { b1 }, 1), settleIn));
                Check("show tail grows with order", BlurTiming.ShowTail(new[] { b1, b5 }, 1) > BlurTiming.ShowTail(new[] { b1 }, 1));
                Check("show tail adds the stagger delay", Near(BlurTiming.ShowTail(new[] { b5 }, 1), 4 * Motion.StaggerStepMs / 1000.0 * Motion.StaggerScale + settleIn));
                Check("show tail uses a block's own preset", Near(BlurTiming.ShowTail(new[] { new BlurTiming.Block(1, false, Motion.ArtEnter) }, 1), BlurTiming.Settle(Motion.ArtEnter)));
                Check("hide tail of a plain block = the fade out", Near(BlurTiming.HideTail(new[] { b5 }, 10), fadeOut));
                Check("hide tail: layered blocks leave in reverse", Near(BlurTiming.HideTail(new[] { new BlurTiming.Block(1, true) }, 10), 9 * Motion.StaggerHideStepMs / 1000.0 * Motion.StaggerScale + fadeOut));
                Motion.LowPower = true;
                Check("performance mode: no stagger delays", Near(BlurTiming.ShowTail(new[] { b1, b5 }, 1), BlurTiming.Settle(Motion.StaggerIn)));
            }
            finally
            {
                Motion.LowPower = savedLow2;
                Motion.SetFeel(savedFeel2, savedSpeed2);
            }
        }
        catch (Exception ex)
        {
            failed++;
            sb.AppendLine($"FAIL  crashed: {ex}");
        }

        sb.Insert(0, $"Motion blur selftest: {passed} passed, {failed} failed{Environment.NewLine}");
        try { File.WriteAllText(outPath, sb.ToString()); } catch { }
        Console.Out.Write(sb.ToString());
        Environment.Exit(failed > 0 ? 1 : 0);
    }

    private static IEnumerable<double> Samples()
    {
        for (int i = -20; i <= 140; i++) yield return i / 100.0;
    }

    private static bool Balanced(string s)
    {
        int depth = 0;
        foreach (char ch in s)
        {
            if (ch == '(') depth++;
            else if (ch == ')' && --depth < 0) return false;
        }
        return depth == 0 && s.Length > 0;
    }
}
