using System.IO;
using System.Text;

namespace DynamicNotch.Services;

/// <summary>
/// Dev: <c>DynamicNotch.exe --otp-selftest [--out report.txt]</c> runs <see cref="OtpExtractor"/> over a fixed table of
/// sample notifications and mails (all made up) and writes PASS / FAIL per case. Exit code 1 if any case fails. Runs
/// headless before the single-instance check, so it works while the notch is running.
/// </summary>
internal static class OtpSelfTest
{
    // (subject / toast title, body, expected code or null)
    private static readonly (string Subject, string Body, string? Expected)[] Cases =
    {
        // ---- codes ----
        ("Google", "G-482913 is your Google verification code.", "482913"),
        ("Your code", "Your code is 482 913", "482913"),
        ("Example", "Use 7391 to sign in to Example.", "7391"),
        ("Microsoft account security code", "Please use the following security code for the Microsoft account ab***@example.com.\nSecurity code: 4829137", "4829137"),
        ("Verify your email", "Your verification code: 12345678\nThis code expires in 10 minutes.", "12345678"),
        ("Your verification code", "Hi there,\n\n482913\n\nIf you didn't ask for this, ignore this email.", "482913"),
        ("Messages", "Your Example OTP is 553201. Do not share it with anyone. It is valid for 5 minutes.", "553201"),
        ("Sign-in attempt", "Enter 482-913 to finish signing in. © 2026 Example Inc.", "482913"),
        ("2FA", "Your 2FA passcode is 0042 1337", "00421337"),
        ("Login code", "Here is your login code: 902114\nRequested at 10:42 from 192.168.1.10", "902114"),
        ("", "123456 is your one-time code for Example. Call +1 (555) 123-4567 if this wasn't you.", "123456"),
        ("Code", "Your code is 2024", "2024"),
        ("Phone Link", "<#> 778899 is your Example verification code. abc123XYZ", "778899"),
        ("Example", OtpExtractor.HtmlToText("<html><head><style>.x{color:#123456}</style></head><body><p>Your sign-in code</p><div style=\"font-size:32px\">615 204</div><p>&copy; 2026 Example</p></body></html>"), "615204"),
        ("Welcome back", "Your verification code is 482913. Order #48291344 shipped on 12/04/2026.", "482913"),

        // ---- no code ----
        ("Order shipped", "Your order #48291344 is on its way. Total $1234.00.", null),
        ("Meeting", "Stand-up at 10:30 tomorrow in room 4021.", null),
        ("Missed call", "Call me back on 555-123-4567 when you can.", null),
        ("Newsletter", "© 2026 Example LLC. All rights reserved. Unsubscribe.", null),
        ("New sign-in", "New sign-in to your account from Windows on 04.12.2026 from IP 192.168.1.1.", null),
        ("Receipt", "You paid £1499 to Example. Verify the payment in the app.", null),
        ("Promo", "Use promo code SAVE20 to get 2500 points!", null),
        ("Steps", "You walked 8421 steps today.", null),
        ("Parcel", "Tracking number 48291344 — your verification is complete.", null),
        ("Weather", "Sunny, 21°C. Sunrise at 0712 hrs.", null),
        ("Link", "Verify your email: https://example.com/verify?code=482913&u=1", null),
        ("Login alert", "Someone tried to log in at 9:41 pm. Was this you?", null),
        ("Call", "Verify by calling +44 7700 900123.", null),
        ("Zip", "Enter your zip code 90210 to continue.", null),
        ("Bank", "Card ending in 4821 was used. Not you? Sign in to check.", null),
        ("Chat", "Let's meet in 2025 to code together.", null),
    };

    public static void Run(string[] args)
    {
        int outIdx = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        string outPath = outIdx >= 0 && outIdx + 1 < args.Length ? args[outIdx + 1] : Path.Combine(Path.GetTempPath(), "otp-selftest.txt");
        var sb = new StringBuilder();
        int failed = 0;
        foreach (var (subject, body, expected) in Cases)
        {
            var match = OtpExtractor.Extract("Example", subject, body);
            bool ok = match?.Code == expected;
            if (!ok) failed++;
            string sample = (subject + " | " + body).Replace('\n', ' ');
            if (sample.Length > 90) sample = sample[..90] + "…";
            sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  expected {expected ?? "none",-9} got {match?.Code ?? "none",-9} {sample}");
        }
        sb.AppendLine();
        sb.AppendLine($"{Cases.Length - failed}/{Cases.Length} passed");
        File.WriteAllText(outPath, sb.ToString());
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }
}
