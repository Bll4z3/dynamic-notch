using System.Security.Cryptography;
using System.Text;
using DynamicNotch.NotchLink.Protocol;

namespace DynamicNotch.NotchLink;

/// <summary>A live pairing code and the notchlink:// URI the QR code holds (docs/protocol.md §7).</summary>
public sealed record PairingOffer(string Code, DateTimeOffset Expires, string Uri);

/// <summary>
/// The one-time pairing code: 8 random Crockford base32 characters (shown XXXX-XXXX), single use, 2 minutes, only while
/// Settings shows the QR code. Also the failure limit: at most 5 failed pair_requests a minute in total.
/// </summary>
internal sealed class PairingCodes
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford: no I, L, O, U
    private const int MaxFailuresPerMinute = 5;

    private readonly object _gate = new();
    private readonly Queue<DateTimeOffset> _failures = new();
    private string? _code; // normalised, no dash
    private DateTimeOffset _expires;

    /// <summary>A new code, replacing any earlier one.</summary>
    public (string Code, DateTimeOffset Expires) Create()
    {
        var sb = new StringBuilder(8);
        for (int i = 0; i < 8; i++) sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        lock (_gate)
        {
            _code = sb.ToString();
            _expires = DateTimeOffset.UtcNow + Lifetime;
            return ($"{_code[..4]}-{_code[4..]}", _expires);
        }
    }

    public void Cancel()
    {
        lock (_gate) _code = null;
    }

    /// <summary>
    /// Checks a code from a pair_request. Null when it matches the live code (which is then burned), otherwise the
    /// pair_result reason: rate_limited, pair_code_expired or pair_code_invalid.
    /// </summary>
    public string? TryConsume(string? given)
    {
        string? result;
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            while (_failures.Count > 0 && now - _failures.Peek() > TimeSpan.FromMinutes(1)) _failures.Dequeue();
            if (_failures.Count >= MaxFailuresPerMinute) return PairFailReasons.RateLimited;

            string norm = Normalise(given);
            bool match = _code != null && norm.Length == _code.Length &&
                         CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(norm), Encoding.ASCII.GetBytes(_code));
            if (!match)
            {
                _failures.Enqueue(now);
                return PairFailReasons.CodeInvalid;
            }
            bool expired = now > _expires;
            if (expired) _failures.Enqueue(now);
            result = expired ? PairFailReasons.CodeExpired : null;
            _code = null; // single use: burned whatever happens next
        }
        Consumed?.Invoke();
        return result;
    }

    /// <summary>The live code was used (or tried after it expired), so the QR code in Settings is spent.</summary>
    public event Action? Consumed;

    public bool HasLiveCode
    {
        get { lock (_gate) return _code != null && DateTimeOffset.UtcNow <= _expires; }
    }

    /// <summary>notchlink://pair?v=…&amp;pcId=…&amp;name=…&amp;ips=…&amp;port=…&amp;fp=…&amp;code=…&amp;exp=… (values URL-encoded).</summary>
    public static string BuildUri(string pcId, string name, IEnumerable<string> ips, int port, string fingerprint, string code, DateTimeOffset expires)
    {
        static string E(string s) => Uri.EscapeDataString(s);
        return $"notchlink://pair?v={ProtocolInfo.Version}&pcId={E(pcId)}&name={E(name)}&ips={E(string.Join(",", ips))}" +
               $"&port={port}&fp={fingerprint}&code={E(code)}&exp={expires.ToUnixTimeMilliseconds()}";
    }

    /// <summary>Upper case, no dashes or spaces, and the Crockford look-alikes (O→0, I/L→1).</summary>
    private static string Normalise(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 32) return "";
        var sb = new StringBuilder(8);
        foreach (char c in s.ToUpperInvariant())
        {
            if (c is '-' or ' ') continue;
            sb.Append(c switch { 'O' => '0', 'I' or 'L' => '1', _ => c });
        }
        return sb.ToString();
    }
}
