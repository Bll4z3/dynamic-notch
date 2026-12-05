using DynamicNotch.Services;

namespace DynamicNotch.NotchLink;

/// <summary>
/// This PC's Notch Link identity: a stable pcId (UUID made on first run, kept in notch-link.json) and the display name
/// (the Windows computer name). Both go into the mDNS TXT records and hello_ok.
/// </summary>
public sealed class NotchLinkIdentity
{
    private const string FileName = "notch-link.json";

    public string PcId { get; }
    public string PcName { get; } = Environment.MachineName;

    private NotchLinkIdentity(string pcId) => PcId = pcId;

    public static NotchLinkIdentity LoadOrCreate()
    {
        var stored = SettingsService.ReadJson<Stored>(FileName);
        if (stored != null && Guid.TryParse(stored.PcId, out var id)) return new NotchLinkIdentity(id.ToString());
        var fresh = new Stored { PcId = Guid.NewGuid().ToString() };
        SettingsService.WriteJson(FileName, fresh);
        NotchLinkLog.Info($"Created pcId {fresh.PcId}");
        return new NotchLinkIdentity(fresh.PcId);
    }

    private sealed class Stored
    {
        public string PcId { get; set; } = "";
    }
}
