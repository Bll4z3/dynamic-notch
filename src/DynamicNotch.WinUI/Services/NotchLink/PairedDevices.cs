using System.Security.Cryptography;
using System.Text;
using DynamicNotch.Services;

namespace DynamicNotch.NotchLink;

/// <summary>A paired phone, as Settings ▸ Notch Link shows it. The token itself is never kept, only its hash.</summary>
public sealed record PairedDevice(string DeviceId, string Name, string? Model, DateTimeOffset PairedAt, DateTimeOffset? LastSeen);

/// <summary>
/// The phones paired with this PC (docs/protocol.md §7, §12), kept in notch-link-devices.json: device id, name, model,
/// the SHA-256 hash of its token, paired and last-seen times. Thread-safe; sessions call it from worker threads.
/// </summary>
public sealed class PairedDevices
{
    private const string FileName = "notch-link-devices.json";
    private readonly object _gate = new();
    private readonly List<Stored> _devices;

    /// <summary>A device was paired, unpaired, or seen. Raised on whichever thread made the change.</summary>
    public event Action? Changed;

    public PairedDevices()
    {
        _devices = SettingsService.ReadJson<List<Stored>>(FileName)?
            .Where(d => !string.IsNullOrWhiteSpace(d.DeviceId) && d.TokenHash.Length == 64).ToList() ?? new();
    }

    public IReadOnlyList<PairedDevice> All
    {
        get
        {
            lock (_gate)
                return _devices.OrderByDescending(d => d.PairedAt)
                    .Select(d => new PairedDevice(d.DeviceId, d.Name, d.Model, d.PairedAt, d.LastSeen)).ToList();
        }
    }

    /// <summary>Pairs (or re-pairs) a phone and returns its new token: 32 random bytes, base64url without padding.</summary>
    public string Add(string deviceId, string name, string? model)
    {
        var raw = RandomNumberGenerator.GetBytes(32);
        string token = Convert.ToBase64String(raw).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        CryptographicOperations.ZeroMemory(raw);
        lock (_gate)
        {
            _devices.RemoveAll(d => d.DeviceId == deviceId);
            _devices.Add(new Stored
            {
                DeviceId = deviceId, Name = name, Model = model, TokenHash = Hash(token), PairedAt = DateTimeOffset.Now,
            });
            Save();
        }
        Changed?.Invoke();
        return token;
    }

    /// <summary>True if this token belongs to this device (constant-time compare of the hashes). Updates last seen.</summary>
    public bool Verify(string deviceId, string? token, string? name = null)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 256) return false;
        var given = Convert.FromHexString(Hash(token));
        bool ok;
        lock (_gate)
        {
            var d = _devices.FirstOrDefault(x => x.DeviceId == deviceId);
            ok = d != null && CryptographicOperations.FixedTimeEquals(given, Convert.FromHexString(d.TokenHash));
            if (ok)
            {
                d!.LastSeen = DateTimeOffset.Now;
                if (!string.IsNullOrWhiteSpace(name)) d.Name = name.Trim();
                Save();
            }
        }
        if (ok) Changed?.Invoke();
        return ok;
    }

    /// <summary>
    /// The device a token belongs to, or null (file requests carry only the Bearer token, protocol.md §8). Compares the
    /// hash against every paired phone in constant time; doesn't touch last seen or the file.
    /// </summary>
    public string? Resolve(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 256) return null;
        var given = Convert.FromHexString(Hash(token));
        string? found = null;
        lock (_gate)
            foreach (var d in _devices)
                if (CryptographicOperations.FixedTimeEquals(given, Convert.FromHexString(d.TokenHash))) found = d.DeviceId;
        return found;
    }

    public bool IsPaired(string deviceId)
    {
        lock (_gate) return _devices.Any(d => d.DeviceId == deviceId);
    }

    /// <summary>Forgets a phone (its token stops working). False if it wasn't paired.</summary>
    public bool Remove(string deviceId)
    {
        bool removed;
        lock (_gate)
        {
            removed = _devices.RemoveAll(d => d.DeviceId == deviceId) > 0;
            if (removed) Save();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    private void Save() => SettingsService.WriteJson(FileName, _devices);

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private sealed class Stored
    {
        public string DeviceId { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Model { get; set; }
        public string TokenHash { get; set; } = "";
        public DateTimeOffset PairedAt { get; set; }
        public DateTimeOffset? LastSeen { get; set; }
    }
}
