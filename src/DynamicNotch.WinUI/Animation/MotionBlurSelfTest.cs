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
                               BlurTuning.Pill, BlurTuning.ClaudeStrip, BlurTuning.MusicMorph,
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
            // ---- Expression text: balanced and non-empty ----
            string[] texts =
            {
                BlurExpr.Appear("N.Act"), BlurExpr.Between("p.v"), BlurExpr.Near("N", "AskIdx"),
                BlurExpr.Avg(new[] { "a.Opacity", "b.Opacity" }), BlurExpr.Max(BlurExpr.Between("p.v"), BlurExpr.Appear("e.Opacity")),
            };
            Check("expressions have balanced brackets", texts.All(Balanced));
            Check("avg of nothing is 1 (an appear term reads it as sharp)", BlurExpr.Avg(Array.Empty<string>()) == "1");
            Check("max of nothing is 0", BlurExpr.Max() == "0");

            Check("page: sharp on every page", Enumerable.Range(0, 12).All(p => BlurExpr.PageValue(p) == 0));
            Check("page: full halfway between pages", Enumerable.Range(0, 11).All(p => Near(BlurExpr.PageValue(p + 0.5), 1)));
            Check("page: symmetric", Near(BlurExpr.PageValue(2.3), BlurExpr.PageValue(2.7)));
            Check("page: never negative / above 1", Samples().All(x => BlurExpr.PageValue(x * 6) is >= 0 and <= 1));
            Check("page expression has balanced brackets", Balanced(BlurExpr.Page("N")));

            // ---- Phases 2-3: the pager term (entrance of the page's blocks, or the page slide) ----
            double PagerTerm(double page, params double[] blocks) =>
                Math.Max(blocks.Length == 0 ? 0 : BlurExpr.AppearValue(blocks.Average()), BlurExpr.PageValue(page) * BlurTuning.Page / BlurTuning.Entrance);
            Check("pager: sharp on every page with the blocks shown", Enumerable.Range(0, 12).All(p => PagerTerm(p, 1, 1, 1) == 0));
            Check("pager: sharp past the blocks' overshoot", PagerTerm(2, 1.06, 1, 1.02) == 0);
            Check("pager: page slide peaks at the Page radius", Near(BlurExpr.Amount(1, BlurTuning.Entrance, PagerTerm(0.5, 1)), BlurTuning.Page));
            Check("pager: fully blurred with the blocks hidden", Near(PagerTerm(3, 0, 0), 1));
            Check("pager: a page without blocks only blurs while sliding", PagerTerm(4) == 0 && PagerTerm(4.5) > 0);
            Check("pager slide: the floor is under the subtle peak", BlurTuning.SlideFloor < BlurTuning.Page * BlurTuning.Subtle);

            // ---- Phase A: the overlay layer (Ask / palette) ----
            // OverlayValue(page, askIdx, palIdx, askOv, palOv, frameOpen); -100 = not a page.
            double Ov(double page, double askIdx = -100, double palIdx = -100, double askOv = 0, double palOv = 0, double open = 1) =>
                BlurTerms.OverlayValue(page, askIdx, palIdx, askOv, palOv, open);
            Check("overlay: sharp with Ask closed or fully open", Ov(0) == 0 && Ov(0, askOv: 1) == 0 && Ov(0, palOv: 1) == 0);
            Check("overlay: sharp past an overshoot", Ov(0, askOv: 1.06) == 0);
            Check("overlay: blurred mid slide-in", Near(Ov(0, askOv: 0.5), 1) && Near(Ov(0, palOv: 0.5), 1));
            Check("overlay: sharp on every page (Ask and palette as pages)", Enumerable.Range(0, 8).All(p => Ov(p, 2, 5) == 0));
            Check("overlay: a slide next to Ask peaks at the Page radius", Near(BlurExpr.Amount(1, BlurTuning.Overlay, Ov(2.5, 2, 5)), BlurTuning.Page)
                                                                          && Near(BlurExpr.Amount(1, BlurTuning.Overlay, Ov(1.5, 2, 5)), BlurTuning.Page));
            Check("overlay: a slide away from Ask / palette stays sharp", Ov(0.5, 2, 5) == 0 && Ov(6.5, 2, 5) == 0 && Ov(3.5, 2, -100) == 0);
            Check("overlay: no step at the mask's edges", Ov(1, 2, 5) == 0 && Ov(1.0001, 2, 5) < 0.01 && Ov(3, 2, 5) == 0);
            Check("overlay: sharp closed on the Ask page (the layer sits over the closed notch)", Ov(2, 2, 5, open: 0) == 0);
            Check("overlay: sharp closed with Ask up", Ov(0, askOv: 1, open: 0) == 0);
            Check("overlay: blurred mid close with Ask up / on the Ask page", Ov(0, askOv: 1, open: 0.5) > 0.9 && Ov(2, 2, 5, open: 0.5) > 0.9);
            Check("overlay: no close blur without an overlay", Ov(0, 2, 5, open: 0.5) == 0);
            Check("pager slide: unchanged away from Ask / palette", Near(BlurTerms.PagerSlideValue(0.5, 2, 5), BlurExpr.PageValue(0.5) * BlurTuning.Page / BlurTuning.Entrance));
            Check("pager slide: left to the overlay next to Ask / palette", BlurTerms.PagerSlideValue(1.5, 2, 5) == 0 && BlurTerms.PagerSlideValue(4.5, 2, 5) == 0);
            Check("pager slide: no pages for Ask / palette = as before", Enumerable.Range(0, 40).All(i => Near(BlurTerms.PagerSlideValue(i / 4.0, -100, -100), BlurExpr.PageValue(i / 4.0) * BlurTuning.Page / BlurTuning.Entrance)));
            Check("overlay expressions have balanced brackets", Balanced(BlurTerms.Overlay("N")) && Balanced(BlurTerms.PagerSlide("N")) && Balanced(BlurExpr.Near("N", "AskIdx")));

            // ---- Phase B: the activity pill (reveal / hide, and the three-block view's kind swap while it shows) ----
            // ActivityValue(act, blocksAverage, gate)
            Check("activity: sharp with the pill and its blocks up", BlurTerms.ActivityValue(1, 1, 1) == 0 && BlurTerms.ActivityValue(1, 1, 0) == 0);
            Check("activity: sharp past the pill's overshoot", BlurTerms.ActivityValue(1.1, 1.04, 1) == 0);
            Check("activity: full when hidden", Near(BlurTerms.ActivityValue(0, 1, 1), 1) && Near(BlurTerms.ActivityValue(0, 1, 0), 1));
            Check("activity: other views ignore the block view's blocks", BlurTerms.ActivityValue(1, 0, 0) == 0);
            Check("activity: blurred mid kind swap", Near(BlurTerms.ActivityValue(1, 0.5, 1), 0.5));
            Check("activity: never negative / above 1", Samples().All(x => BlurTerms.ActivityValue(x, 1 - x, 1) is >= 0 and <= 1));
            Check("activity expression has balanced brackets", Balanced(BlurTerms.Activity("N", new[] { "b0.Opacity", "b1.Opacity", "b2.Opacity" }, "G.Blk")));

            // ---- Phase C: the music layer (lyrics morph, Spotify panel) and the track change ----
            int musicInputs = BlurTerms.MusicInputs("M", "P", "S").Length;
            bool AllRests(int i, double[] xs) => i == xs.Length ? BlurTerms.MusicValue(xs) == 0
                : new[] { 0.0, 1.0 }.All(v => { xs[i] = v; return AllRests(i + 1, xs); });
            Check("music: sharp at every rest combination", AllRests(0, new double[musicInputs]));
            Check("music: sharp past an overshoot", BlurTerms.MusicValue(1.06, -0.04, 0, 1, 1.02, 0, 0, 0, 0, 0, 0) == 0);
            Check("music: full halfway on any one input", Enumerable.Range(0, musicInputs).All(i =>
                Near(BlurTerms.MusicValue(Enumerable.Range(0, musicInputs).Select(j => j == i ? 0.5 : 0.0).ToArray()), 1)));
            // Opening lyrics: py leads while px waits at 1 (its delay); the blocks are moving, so it must blur.
            Check("music: blurred while the lead axis moves and the other waits", BlurTerms.MusicValue(1, 0.5, 0.5, 0) > 0.9);
            Check("music: never negative / above 1", Samples().All(x => BlurTerms.MusicValue(x, 1 - x, x) is >= 0 and <= 1));
            Check("music expression has balanced brackets", Balanced(BlurTerms.Music("M", "P", "S")));
            Check("music expression reads every input", BlurTerms.MusicInputs("M", "P", "S").All(BlurTerms.Music("M", "P", "S").Contains));
            Check("track: sharp once landed (and past its overshoot)", BlurTerms.TrackValue(1) == 0 && BlurTerms.TrackValue(1.05) == 0);
            Check("track: soft on the new song's first frame", BlurTerms.TrackValue(0) == 1);
            Check("track expression has balanced brackets", Balanced(BlurTerms.Track("p")));
            Check("soft text: the dimmer is 1 at rest", Near(1 - BlurTuning.SoftTextDim * BlurTerms.TrackValue(1), 1));
            Check("soft text: radius stays under the cap at strong", BlurExpr.Amount(BlurTuning.Strong, BlurTuning.SoftTextBase + BlurTuning.SoftTextPerPt * 40, 1) <= BlurTuning.Cap);
            // ---- Phase D: item and body terms ----
            Check("item: sharp once in (and past its overshoot)", BlurTerms.ItemValue(1) == 0 && BlurTerms.ItemValue(1.08) == 0);
            Check("item: full while hidden", BlurTerms.ItemValue(0) == 1);
            Check("item: never negative / above 1", Samples().All(x => BlurTerms.ItemValue(x) is >= 0 and <= 1));
            Check("row: sharp shown and gone", BlurTerms.RowValue(1) == 0 && BlurTerms.RowValue(0) == 0);
            Check("row: peaks mid-fade", Near(BlurTerms.RowValue(0.5), 1));
            Check("row: never negative / above 1", Samples().All(x => BlurTerms.RowValue(x) is >= 0 and <= 1));
            Check("crossfade: sharp in every resting state",
                new[] { (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (0.0, 0.0, 0.0) }.All(s => BlurTerms.CrossfadeValue(s.Item1, s.Item2, s.Item3) == 0));
            Check("crossfade: blurred mid-swap", Near(BlurTerms.CrossfadeValue(0.5, 0.5, 0), 1));
            Check("crossfade: never negative / above 1", Samples().All(x => BlurTerms.CrossfadeValue(x, 1 - x) is >= 0 and <= 1));
            Check("crossfade expression has balanced brackets and reads each state",
                Balanced(BlurTerms.Crossfade(new[] { "s0.Opacity", "s1.Opacity", "s2.Opacity" }))
                && new[] { "s0.Opacity", "s1.Opacity", "s2.Opacity" }.All(BlurTerms.Crossfade(new[] { "s0.Opacity", "s1.Opacity", "s2.Opacity" }).Contains));
            Check("item / row expressions have balanced brackets", Balanced(BlurTerms.Item("e.Opacity")) && Balanced(BlurTerms.Row("e.Opacity")));
            Check("pool size is small and positive", BlurTuning.PoolSize is >= 1 and <= 8);

            var r1 = new Windows.Foundation.Rect(0, 0, 100, 50);
            var r2 = new Windows.Foundation.Rect(80, 40, 60, 100);
            var u = BlurArea.Union(r1, r2);
            Check("area: union holds both", u.Left == 0 && u.Top == 0 && u.Right == 140 && u.Bottom == 140);
            Check("area: union with nothing is the new area", BlurArea.Union(null, r2) == r2 && BlurArea.Union(new Windows.Foundation.Rect(0, 0, 0, 0), r2) == r2);
            Check("area: an empty add keeps the area", BlurArea.Union(r1, new Windows.Foundation.Rect(5, 5, 0, 0)) == r1);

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
                // iOS-style slides: the pager is up only while the slide's blur is at least SlideFloor.
                foreach (double k in new[] { BlurTuning.Subtle, BlurTuning.Standard, BlurTuning.Strong })
                {
                    var slide = new SpringModel(Motion.Page, 0);
                    slide.SetTarget(1);
                    double whole = slide.RemainingDuration, t0 = SpringModel.Now;
                    double Amount(double p) => k * BlurTuning.Entrance * BlurTerms.PagerSlideValue(p, -100, -100);
                    var w = BlurTiming.Window(slide, Amount, BlurTuning.SlideFloor);
                    Check($"slide window exists (k={k})", w != null);
                    if (w is not { } win) continue;
                    // Sampled at the absolute times the window was worked out for (the clock keeps running here).
                    bool outsideUnder = Enumerable.Range(0, 2000).Select(i => i / 1000.0)
                        .Where(s => (s < win.Start - 0.01 || s > win.End + 0.01) && s <= whole)
                        .All(s => Amount(slide.ValueAt(t0 + s)) < BlurTuning.SlideFloor + 1e-6);
                    Check($"slide window: no visible blur outside it (k={k})", outsideUnder);
                    Check($"slide window: well short of the settle tail (k={k})", win.End < whole * 0.75,
                          $"{win.Start * 1000:0}-{win.End * 1000:0} of {whole * 1000:0} ms");
                }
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
