using System.Net;
using System.Text.RegularExpressions;

namespace DynamicNotch.Services;

/// <summary>A one-time sign-in code found in a message: the digits only (copy-ready) and who sent it.</summary>
public sealed record OtpMatch(string Code, string Sender);

/// <summary>
/// Finds a one-time sign-in code (4–8 digits, also "482 913", "482-913" and "G-482913") in a notification or an email.
/// Pure: no I/O, no state, no logging. A number only counts when a sign-in keyword (code, verification, verify, sign in,
/// login, OTP, passcode, 2FA, security code…) is close by, and years, phone numbers, prices, times, dates, amounts and
/// numbers inside links are ignored. Checked by <see cref="OtpSelfTest"/> (<c>--otp-selftest</c>).
/// </summary>
public static class OtpExtractor
{
    /// <summary>A keyword further away than this (characters) doesn't support a number.</summary>
    private const int Window = 80;
    /// <summary>The best candidate must score at least this, or there's no code.</summary>
    private const int Threshold = 30;
    /// <summary>Score for a body number when only the subject has a keyword ("Your verification code" / "482913").</summary>
    private const int SubjectSupport = 35;

    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static readonly Regex Keyword = new(
        @"\b(?:verification|verify|verifying|passcode|pass\s?code|one[- ]time|otp|2fa|two[- ](?:factor|step)|security\s+code|sign(?:ing)?[- ]?in|log(?:ging)?[- ]?in|code)\b", Opt);

    /// <summary>"…code" that isn't a sign-in code (promo code, zip code, error code…).</summary>
    private static readonly Regex NotSignInCode = new(
        @"\b(?:promo|promotional|discount|coupon|voucher|gift|referral|zip|postal|post|area|country|qr|bar|source|dress|tracking|reference|ref|error|status|tax|product|sort)\s*$", Opt);

    /// <summary>
    /// 4–8 digits, or two groups of 3–4 split by a space or hyphen, with an optional short capital prefix ("G-").
    /// Not glued to letters, digits or symbols that make it part of something else ($, #, /, :, ., @, +, =, -).
    /// </summary>
    private static readonly Regex Candidate = new(
        @"(?<![A-Za-z0-9_@./:#$€£¥₹+=&?\-])(?<pre>[A-Z]{1,3}-)?(?<num>[0-9]{3,4}[ \-][0-9]{3,4}|[0-9]{4,8})(?![A-Za-z0-9_@%]|[.,:/\-][0-9])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex StrongBefore = new(@"\b(?:code|otp|passcode|pin)(?:\s+is)?\s*[:\-]?\s*$", Opt);
    private static readonly Regex StrongAfter = new(@"^\s*is\s+(?:your|the)\b", Opt);
    private static readonly Regex CurrencyBefore = new(@"(?:[$€£¥₹]|\b(?:usd|eur|gbp|inr|aud|cad|rs\.?))\s*$", Opt);
    private static readonly Regex CurrencyAfter = new(@"^\s*(?:usd|eur|gbp|inr|aud|cad|dollars?|euros?|pounds?|rupees?)\b", Opt);
    private static readonly Regex TimeAfter = new(@"^\s*(?:a\.?m\b\.?|p\.?m\b\.?|hrs?\b|h\b|utc\b|gmt\b)", Opt);
    private static readonly Regex UnitAfter = new(
        @"^\s*(?:minutes?|mins?|hours?|seconds?|secs?|days?|weeks?|months?|years?|points?|pts|kb|mb|gb|km|mi|miles|items?|people|times|steps|calories|kcal|followers|likes|views)\b", Opt);
    private static readonly Regex LabelBefore = new(
        @"\b(?:order|invoice|account|acct|card|ending(?:\s+in)?|ref|reference|ticket|tracking|zip|postal|box|suite|apt|flat|room|unit|flight|booking|confirmation|case|id|no\.?|number|nr|extension|ext\.?)\s*[:.]?\s*$", Opt);

    private static readonly Regex HorizontalSpace = new(@"[ \t\f\v   ]+", RegexOptions.Compiled);
    private static readonly Regex LineBreaks = new(@"\s*\n\s*", RegexOptions.Compiled);

    public static OtpMatch? Extract(string? sender, string? subject, string? body)
    {
        string s = Normalize(subject), b = Normalize(body);
        if (s.Length == 0 && b.Length == 0) return null;
        var subjectKeywords = Keywords(s);
        var bodyKeywords = Keywords(b);
        if (subjectKeywords.Count == 0 && bodyKeywords.Count == 0) return null;

        (string code, int score)? best = null;
        foreach (var c in Candidates(s, subjectKeywords, inSubject: true, subjectHasKeyword: false)
                     .Concat(Candidates(b, bodyKeywords, inSubject: false, subjectHasKeyword: subjectKeywords.Count > 0)))
        {
            if (best == null || c.score > best.Value.score) best = c; // ties keep the earlier one
        }
        if (best == null || best.Value.score < Threshold) return null;

        string who = string.IsNullOrWhiteSpace(sender) ? "Sign-in code" : sender.Trim();
        return new OtpMatch(best.Value.code, who);
    }

    /// <summary>"482913" → "482 913", "48291374" → "4829 1374" (display only; the copy is the plain digits).</summary>
    public static string Group(string code) => code.Length switch
    {
        6 => code[..3] + " " + code[3..],
        8 => code[..4] + " " + code[4..],
        7 => code[..3] + " " + code[3..],
        _ => code,
    };

    /// <summary>An HTML mail body as plain text: no scripts, styles or tags, entities decoded.</summary>
    public static string HtmlToText(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var t = Regex.Replace(html, @"<(script|style|head)[^>]*>.*?</\1\s*>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        t = Regex.Replace(t, @"<!--.*?-->", " ", RegexOptions.Singleline);
        t = Regex.Replace(t, @"<\s*(br|/p|/div|/tr|/li|/h[1-6]|/td|/table)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"<[^>]+>", " ");
        return WebUtility.HtmlDecode(t);
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = text.Replace("\r\n", "\n").Replace('\r', '\n');
        t = HorizontalSpace.Replace(t, " ");
        t = LineBreaks.Replace(t, "\n");
        return t.Trim();
    }

    private static List<(int start, int end)> Keywords(string text)
    {
        var list = new List<(int, int)>();
        foreach (Match m in Keyword.Matches(text))
        {
            if (m.Value.Equals("code", StringComparison.OrdinalIgnoreCase) && NotSignInCode.IsMatch(text[Math.Max(0, m.Index - 30)..m.Index])) continue;
            list.Add((m.Index, m.Index + m.Length));
        }
        return list;
    }

    private static IEnumerable<(string code, int score)> Candidates(string text, List<(int start, int end)> keywords, bool inSubject, bool subjectHasKeyword)
    {
        foreach (Match m in Candidate.Matches(text))
        {
            int start = m.Index, end = m.Index + m.Length;
            string digits = new(m.Groups["num"].Value.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length is < 4 or > 8) continue;

            string left = text[Math.Max(0, start - 32)..start];
            string right = text[end..Math.Min(text.Length, end + 32)];
            bool strongBefore = StrongBefore.IsMatch(left), strongAfter = StrongAfter.IsMatch(right);

            if (IsPartOfLongerNumber(text, start, end)) continue;
            if (InsideLinkOrAddress(text, start, end)) continue;
            if (CurrencyBefore.IsMatch(left) || CurrencyAfter.IsMatch(right)) continue;
            if (TimeAfter.IsMatch(right) || UnitAfter.IsMatch(right)) continue;
            if (!strongBefore && LabelBefore.IsMatch(left)) continue;
            if (digits.Length == 4 && !strongBefore && int.TryParse(digits, out int year) && year is >= 1900 and <= 2099) continue;

            int score = int.MinValue;
            foreach (var (ks, ke) in keywords)
            {
                int s;
                if (ke <= start)
                {
                    int d = start - ke;
                    if (d > Window) continue;
                    s = 100 - d;
                }
                else if (ks >= end)
                {
                    int d = ks - end;
                    if (d > Window) continue;
                    s = 90 - (int)(d * 1.5);
                }
                else continue;
                score = Math.Max(score, s);
            }
            if (score == int.MinValue)
            {
                if (!subjectHasKeyword) continue;
                score = SubjectSupport;
            }

            if (digits.Length == 6) score += 15;
            else if (digits.Length == 4) score -= 5;
            if (inSubject) score += 10;
            if (m.Groups["pre"].Success) score += 10;
            if (strongBefore || strongAfter) score += 25;
            yield return (digits, score);
        }
    }

    /// <summary>
    /// A phone number or a longer figure: another digit (or a +) right next to it, across at most two separators
    /// ("+44 7700 900123", "555-123-4567", "(020) 7946 0958"). Line breaks always end a number.
    /// </summary>
    private static bool IsPartOfLongerNumber(string text, int start, int end)
    {
        int i = start - 1, skipped = 0;
        while (i >= 0 && skipped < 2 && text[i] is ' ' or '-' or '(' or ')') { i--; skipped++; }
        if (i >= 0 && (char.IsAsciiDigit(text[i]) || text[i] == '+')) return true;

        int j = end, skippedR = 0;
        while (j < text.Length && skippedR < 2 && text[j] is ' ' or '-' or '(' or ')') { j++; skippedR++; }
        return j < text.Length && skippedR > 0 && char.IsAsciiDigit(text[j]);
    }

    /// <summary>Digits inside a link, email address or query string (tokens are split on whitespace).</summary>
    private static bool InsideLinkOrAddress(string text, int start, int end)
    {
        int a = start, z = end;
        while (a > 0 && !char.IsWhiteSpace(text[a - 1])) a--;
        while (z < text.Length && !char.IsWhiteSpace(text[z])) z++;
        var token = text.AsSpan(a, z - a);
        return token.Contains("://", StringComparison.Ordinal) || token.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
               token.Contains('@') || token.Contains('/') || token.Contains('=');
    }
}
