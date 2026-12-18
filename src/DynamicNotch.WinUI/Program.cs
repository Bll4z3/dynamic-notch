using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DynamicNotch;

public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // A Claude Code hook (see ClaudeHookRelay): first and alone, since Claude Code waits for it. Main itself touches
        // no WinUI type, so the hook path never loads WinUI: the app's start-up is in Start.
        if (args.Length > 0 && args[0].Equals("--claude-hook", StringComparison.Ordinal)) { ClaudeCode.ClaudeHookRelay.Run(args); return; }
        Start(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Start(string[] args)
    {
        // Dev: headless Claude Code hook server, and the hook install / uninstall / status commands (see ClaudeCodeDevHost).
        if (args.Any(a => a.StartsWith("--claude-hooks-", StringComparison.OrdinalIgnoreCase))) { ClaudeCode.ClaudeCodeDevHost.Run(args); return; }
        // Dev: headless lyrics lookup / parsing check (runs alongside a running notch; see LyricsSelfTest).
        if (args.Contains("--lyrics-selftest", StringComparer.OrdinalIgnoreCase)) { Services.Lyrics.LyricsSelfTest.Run(args); return; }
        // Dev: headless sign-in code parser check (see OtpSelfTest).
        if (args.Contains("--otp-selftest", StringComparer.OrdinalIgnoreCase)) { Services.OtpSelfTest.Run(args); return; }
        // Dev: headless check that copied images come back from the history unchanged (see ClipImageSelfTest).
        if (args.Contains("--clip-selftest", StringComparer.OrdinalIgnoreCase)) { Services.ClipImageSelfTest.Run(args); return; }
        // Dev: headless check of the timed page change, the Clipboard page's heights and their settings (see PageMotionSelfTest).
        if (args.Contains("--pages-selftest", StringComparer.OrdinalIgnoreCase)) { Views.PageMotionSelfTest.Run(args); return; }
        // Dev: headless motion-blur rules check (see MotionBlurSelfTest).
        if (args.Contains("--blur-selftest", StringComparer.OrdinalIgnoreCase)) { Animation.MotionBlurSelfTest.Run(args); return; }
        // Dev: headless Notch Link server + mDNS (see NotchLinkDevHost, scripts/notchlink-test.ps1).
        if (args.Contains("--notchlink-server", StringComparer.OrdinalIgnoreCase)) { NotchLink.NotchLinkDevHost.Run(args); return; }

        // One notch per user session (the same lock the WPF app used, so the two never run together).
        // Checked before XAML starts so a second launch costs nothing.
        // Dev: headless mascot frame hashes and contact sheet, for the pixel check against the spec (see MascotDump).
        if (args.Contains("--mascot-dump", StringComparer.OrdinalIgnoreCase)) { Mascots.MascotDump.Run(args); return; }
        // Dev: the mascot lab runs beside the notch, so it skips the single-instance lock.
        bool lab = args.Contains("--mascot-lab", StringComparer.OrdinalIgnoreCase);
        using var singleInstance = new Mutex(true, lab ? @"Local\DynamicNotch.MascotLab" : @"Local\DynamicNotch.SingleInstance", out bool first);
        if (!first) return;

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(args);
        });
        GC.KeepAlive(singleInstance);
    }
}
