using System.Collections.ObjectModel;
using DynamicNotch.NotchLink;
using DynamicNotch.NotchLink.Protocol;

namespace DynamicNotch.ViewModels;

public enum PhoneLinkStatus { Off, Reconnecting, Connected }

/// <summary>How a bubble appears: not at all (history), arriving live, or growing out of the typing indicator.</summary>
public enum ChatEntrance { None, Arrive, FromTyping }

/// <summary>One bubble on the Phone page: a stored message plus how it sits in the thread (grouping, day header).</summary>
public sealed class ChatItem : ObservableObject
{
    public ChatItem(ChatMessage message, ChatEntrance entrance = ChatEntrance.None)
    {
        Message = message;
        Entrance = entrance;
    }

    /// <summary>The entrance still to play; the view takes it once (<see cref="TakeEntrance"/>), so a bubble scrolled out and back never replays it.</summary>
    public ChatEntrance Entrance { get; private set; }

    public ChatEntrance TakeEntrance()
    {
        var e = Entrance;
        Entrance = ChatEntrance.None;
        return e;
    }

    public ChatMessage Message { get; }
    public bool Outgoing => Message.Outgoing;
    public DateTimeOffset Time => DateTimeOffset.FromUnixTimeMilliseconds(Message.Ts).ToLocalTime();

    private string _state = "";
    /// <summary>Delivery state (see <see cref="ChatStates"/>); drives the ticks under my bubbles.</summary>
    public string State
    {
        get => string.IsNullOrEmpty(_state) ? Message.State : _state;
        set { if (Set(ref _state, value)) Message.State = value; }
    }

    private bool _groupStart = true, _groupEnd = true;
    /// <summary>First of a run of bubbles from the same side within 2 minutes (more space above it).</summary>
    public bool GroupStart { get => _groupStart; set => Set(ref _groupStart, value); }
    /// <summary>Last of a run: the time and ticks show under it.</summary>
    public bool GroupEnd { get => _groupEnd; set => Set(ref _groupEnd, value); }

    private string? _dayHeader;
    /// <summary>"Today", "Yesterday", "Mon 3 Dec"… above the first bubble of a day; null otherwise.</summary>
    public string? DayHeader { get => _dayHeader; set => Set(ref _dayHeader, value); }

    /// <summary>A file's transfer: state, progress, saved path, preview. Null for other kinds (and old file messages).</summary>
    public TransferInfo? Transfer
    {
        get => Message.Transfer;
        set { if (!Equals(Message.Transfer, value)) { Message.Transfer = value; OnPropertyChanged(); } }
    }
}

/// <summary>
/// The notch's Phone page (Notch Link chat): which paired phone it shows, the connection status, the thread (newest 50,
/// older ones on scroll-back), unread count and sending. All on the UI thread; storage and the network run in
/// <see cref="NotchLinkService"/>.
/// </summary>
public sealed class PhoneViewModel : ObservableObject
{
    private const int PageSize = 50;
    private static readonly TimeSpan GroupGap = TimeSpan.FromMinutes(2);
    private readonly NotchLinkService _link;
    private readonly Dictionary<string, ChatItem> _outgoing = new(); // id → my bubble, for acks
    private readonly Dictionary<(string FileId, bool Outgoing), ChatItem> _files = new(); // file bubbles, for transfer progress
    private string? _pickedDevice; // chosen in the header's switcher (only when several phones are paired)
    private int _loadGeneration;

    public PhoneViewModel(NotchLinkService link)
    {
        _link = link;
        _link.Changed += Refresh;
        _link.ChatMessageAdded += OnMessageAdded;
        _link.ChatStateChanged += OnStateChanged;
        _link.TypingChanged += OnTyping;
        _link.TransferChanged += OnTransferChanged;
        _link.FileReceived += (t, name) => FileReceived?.Invoke(t, name, IsVisible && t.DeviceId == DeviceId);
        _typingTimeout = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _typingTimeout.IsRepeating = false;
        _typingTimeout.Interval = TimeSpan.FromSeconds(6); // protocol.md typing: gone after 6 s without a repeat
        _typingTimeout.Tick += (_, _) => { _typingTimeout.Stop(); IsPhoneTyping = false; };
        Refresh();
    }

    public ObservableCollection<ChatItem> Items { get; } = new();

    /// <summary>No history (the database couldn't be opened): the page says so instead of a thread.</summary>
    public bool HistoryUnavailable => _link.Chat == null;

    private string? _deviceId;
    public string? DeviceId { get => _deviceId; private set => Set(ref _deviceId, value); }

    private string _deviceName = "";
    public string DeviceName { get => _deviceName; private set => Set(ref _deviceName, value); }

    public bool HasDevice => DeviceId != null;

    /// <summary>The paired phones (id, name), for the header's switcher when there's more than one.</summary>
    public IReadOnlyList<PairedDevice> PairedDevices { get; private set; } = Array.Empty<PairedDevice>();

    private string _deviceModel = "";
    /// <summary>The phone's model as it reported it (e.g. SM-S921B), or empty.</summary>
    public string DeviceModel { get => _deviceModel; private set => Set(ref _deviceModel, value); }

    private PhoneLinkStatus _status;
    public PhoneLinkStatus Status { get => _status; private set { if (Set(ref _status, value)) OnPropertyChanged(nameof(StatusText)); } }

    /// <summary>The status chip: a word or two.</summary>
    public string StatusText => Status switch
    {
        PhoneLinkStatus.Connected => "Connected",
        PhoneLinkStatus.Reconnecting => "Not connected",
        _ => _link.State == NotchLinkState.Failed ? "Couldn't start" : "Notch Link off",
    };

    private string _detailText = "";
    /// <summary>Under the chip: when the phone was last seen (messages wait for it), or since when it's paired.</summary>
    public string DetailText { get => _detailText; private set => Set(ref _detailText, value); }

    private static string When(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        if (local.Date == today) return local.ToString("t");
        if (local.Date == today.AddDays(-1)) return "yesterday";
        return local.Year == today.Year ? local.ToString("d MMM") : local.ToString("d MMM yyyy");
    }

    private int _unread;
    /// <summary>Messages from the shown phone not seen yet (the navigator badge).</summary>
    public int UnreadCount { get => _unread; private set => Set(ref _unread, Math.Max(0, value)); }

    private bool _hasMore;
    /// <summary>Older messages are waiting in the database (scroll up to load them).</summary>
    public bool HasMore { get => _hasMore; private set => Set(ref _hasMore, value); }

    private bool _isVisible;
    /// <summary>The page is on screen (notch open and settled on it). Turning true marks the thread read.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (!Set(ref _isVisible, value) || !value) return;
            MarkRead();
        }
    }

    /// <summary>A message arrived from a phone while its thread wasn't on screen: (message, phone name). For the pill.</summary>
    public event Action<ChatMessage, string>? MessageArrived;

    /// <summary>A file from a phone was saved: (transfer, phone name, its thread is on screen). For the Shelf and the pill.</summary>
    public event Action<FileTransfer, string, bool>? FileReceived;

    /// <summary>Settings ▸ Notch Link, from the "pair a phone" empty state.</summary>
    public event Action? OpenSettingsRequested;
    public void OpenSettings() => OpenSettingsRequested?.Invoke();

    // ── Device and status ─────────────────────────────────────────────────────────────────────────────────────────

    private void Refresh()
    {
        PairedDevices = _link.Devices.All;
        var connected = _link.ConnectedDeviceIds;
        string? pick =
            PairedDevices.FirstOrDefault(d => d.DeviceId == _pickedDevice)?.DeviceId
            ?? PairedDevices.FirstOrDefault(d => connected.Contains(d.DeviceId))?.DeviceId
            ?? PairedDevices.FirstOrDefault(d => d.DeviceId == DeviceId)?.DeviceId
            ?? PairedDevices.OrderByDescending(d => d.LastSeen ?? d.PairedAt).FirstOrDefault()?.DeviceId;
        OnPropertyChanged(nameof(PairedDevices));
        SetDevice(pick);
        Status = DeviceId == null || _link.State != NotchLinkState.Running ? PhoneLinkStatus.Off
            : _link.IsConnected(DeviceId) ? PhoneLinkStatus.Connected : PhoneLinkStatus.Reconnecting;
        var device = PairedDevices.FirstOrDefault(d => d.DeviceId == DeviceId);
        DeviceModel = device?.Model?.Trim() ?? "";
        DetailText = device == null ? ""
            : Status == PhoneLinkStatus.Connected ? $"Paired {When(device.PairedAt)}"
            : device.LastSeen is { } seen ? $"Last seen {When(seen)}"
            : $"Paired {When(device.PairedAt)}";
    }

    /// <summary>Shows another paired phone's thread (the header switcher).</summary>
    public void SelectDevice(string deviceId)
    {
        _pickedDevice = deviceId;
        Refresh();
    }

    private void SetDevice(string? id)
    {
        var name = PairedDevices.FirstOrDefault(d => d.DeviceId == id)?.Name ?? "";
        DeviceName = name;
        if (id == DeviceId) return;
        DeviceId = id;
        OnPropertyChanged(nameof(HasDevice));
        _ = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        int gen = ++_loadGeneration;
        Items.Clear();
        _outgoing.Clear();
        _files.Clear();
        IsPhoneTyping = false;
        HasMore = false;
        UnreadCount = 0;
        var id = DeviceId;
        if (id == null) return;
        var page = await _link.LoadPageAsync(id, null, PageSize);
        int unread = await _link.UnreadCountAsync(id);
        if (gen != _loadGeneration) return; // switched again meanwhile
        foreach (var m in page) Add(new ChatItem(m), Items.Count);
        HasMore = page.Count == PageSize;
        RegroupAll();
        UnreadCount = unread;
        if (IsVisible) MarkRead();
    }

    /// <summary>Loads the next older page (scroll-back). Returns how many bubbles were added at the top.</summary>
    public async Task<int> LoadOlderAsync()
    {
        if (!HasMore || DeviceId is not { } id || Items.Count == 0) return 0;
        int gen = _loadGeneration;
        HasMore = false; // no second load while this one runs
        var page = await _link.LoadPageAsync(id, Items[0].Message.Seq, PageSize);
        if (gen != _loadGeneration) return 0;
        for (int i = 0; i < page.Count; i++) Add(new ChatItem(page[i]), i);
        HasMore = page.Count == PageSize;
        RegroupAll();
        return page.Count;
    }

    // ── Typing ────────────────────────────────────────────────────────────────────────────────────────────────────

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _typingTimeout;
    private bool _isPhoneTyping;
    /// <summary>The shown phone is typing (protocol.md typing): the thread shows the three-dot bubble.</summary>
    public bool IsPhoneTyping
    {
        get => _isPhoneTyping;
        private set { if (Set(ref _isPhoneTyping, value) && !value) _typingTimeout.Stop(); }
    }

    private void OnTyping(string deviceId, bool active)
    {
        if (deviceId != DeviceId) return;
        IsPhoneTyping = active;
        if (active) { _typingTimeout.Stop(); _typingTimeout.Start(); }
    }

    /// <summary>Dev (`--phone-demo`): shows the typing bubble as if the phone were typing.</summary>
    public void DemoTyping(bool active) { if (DeviceId != null) OnTyping(DeviceId, active); }

    private long _demoSeq;

    /// <summary>
    /// Dev (`--phone-demo`): a message "from the phone" straight into the shown thread, as if it had just arrived.
    /// Not stored and not acked: it's gone after a restart.
    /// </summary>
    public void DemoIncoming(string text)
    {
        if (DeviceId is not { } id) return;
        OnMessageAdded(new ChatMessage
        {
            Seq = -(++_demoSeq), Id = Guid.NewGuid().ToString(), DeviceId = id, Outgoing = false, Kind = MessageKinds.Text,
            Text = text, Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), State = ChatStates.Received,
        });
    }

    // ── Incoming and outgoing ─────────────────────────────────────────────────────────────────────────────────────

    private void OnMessageAdded(ChatMessage m)
    {
        if (!m.Outgoing)
        {
            bool onScreen = IsVisible && m.DeviceId == DeviceId;
            if (!onScreen)
            {
                string name = _link.Devices.All.FirstOrDefault(d => d.DeviceId == m.DeviceId)?.Name ?? "Phone";
                // A phone that isn't shown writes: switch to it (unless the user picked one), so the badge and pill lead there.
                if (m.DeviceId != DeviceId && _pickedDevice == null) { SetDevice(m.DeviceId); MessageArrived?.Invoke(m, name); return; }
                MessageArrived?.Invoke(m, name);
            }
        }
        if (m.DeviceId != DeviceId) return;
        if (Items.Any(i => i.Message.Seq == m.Seq)) return;
        // A message from the phone replaces its typing bubble: it grows out of it instead of sliding in.
        var entrance = !m.Outgoing && IsPhoneTyping ? ChatEntrance.FromTyping : ChatEntrance.Arrive;
        var item = new ChatItem(m, entrance);
        // Its grouping is settled before it's shown (no shape change as it arrives); only the bubble before it
        // changes shape, which the view cross-fades.
        var prev = Items.Count > 0 ? Items[^1] : null;
        item.DayHeader = prev == null || prev.Time.Date != item.Time.Date ? DayLabel(item.Time) : null;
        item.GroupStart = prev == null || !SameGroup(prev, item);
        item.GroupEnd = true;
        Add(item, Items.Count);
        Regroup(Items.Count - 2);
        if (!m.Outgoing) IsPhoneTyping = false; // after the add: the thread sees the message took the typing bubble's place
        if (!m.Outgoing)
        {
            if (IsVisible) MarkRead();
            else UnreadCount++;
        }
    }

    private void OnStateChanged(string deviceId, IReadOnlyList<string> ids, string state)
    {
        if (deviceId != DeviceId) return;
        foreach (var id in ids)
            if (_outgoing.TryGetValue(id, out var item) && ChatStates.Rank(state) > ChatStates.Rank(item.State))
                item.State = state;
    }

    /// <summary>Sends what was typed (queued if the phone isn't connected). False if nothing was sent.</summary>
    public async Task<bool> SendAsync(string text)
    {
        if (DeviceId is not { } id || string.IsNullOrWhiteSpace(text)) return false;
        return await _link.SendTextAsync(id, text) != null;
    }

    /// <summary>Sends a file to the shown phone (dropped, picked or from the Shelf). False if there's no phone or the file is gone.</summary>
    public async Task<bool> QueueFileAsync(string path, string mime)
    {
        if (DeviceId is not { } id) return false;
        return await _link.QueueFileAsync(id, path, mime) != null;
    }

    private void OnTransferChanged(TransferUpdate u)
    {
        if (u.DeviceId != DeviceId) return;
        if (_files.TryGetValue((u.FileId, u.Outgoing), out var item)) item.Transfer = u.Info;
    }

    /// <summary>Stops a file moving, on both sides.</summary>
    public void CancelTransfer(ChatItem item)
    {
        if (item.Message.FileId is { } fileId) _ = _link.CancelTransferAsync(item.Message.DeviceId, fileId, item.Outgoing);
    }

    /// <summary>Offers a failed or cancelled file of mine again (a new transfer, a new bubble).</summary>
    public async Task<bool> SendAgainAsync(ChatItem item)
    {
        var m = item.Message;
        if (!item.Outgoing || m.FilePath == null || !File.Exists(m.FilePath)) return false;
        return await QueueFileAsync(m.FilePath, m.Mime ?? "application/octet-stream");
    }

    public async Task DeleteAsync(ChatItem item)
    {
        int i = Items.IndexOf(item);
        if (i < 0) return;
        Items.RemoveAt(i);
        _outgoing.Remove(item.Message.Id);
        if (item.Message.FileId is { } fid) _files.Remove((fid, item.Outgoing));
        Regroup(i - 1);
        Regroup(i);
        await _link.DeleteMessageAsync(item.Message);
    }

    private void MarkRead()
    {
        if (DeviceId is not { } id) return;
        UnreadCount = 0;
        _ = _link.MarkReadAsync(id);
    }

    // ── Thread layout ─────────────────────────────────────────────────────────────────────────────────────────────

    private void Add(ChatItem item, int index)
    {
        Items.Insert(index, item);
        if (item.Outgoing) _outgoing[item.Message.Id] = item;
        if (item.Message.Kind == MessageKinds.File && item.Message.FileId is { } fid) _files[(fid, item.Outgoing)] = item;
    }

    private void RegroupAll()
    {
        for (int i = 0; i < Items.Count; i++) Regroup(i);
    }

    private void Regroup(int i)
    {
        if (i < 0 || i >= Items.Count) return;
        var item = Items[i];
        var prev = i > 0 ? Items[i - 1] : null;
        var next = i + 1 < Items.Count ? Items[i + 1] : null;
        item.DayHeader = prev == null || prev.Time.Date != item.Time.Date ? DayLabel(item.Time) : null;
        item.GroupStart = prev == null || !SameGroup(prev, item);
        item.GroupEnd = next == null || !SameGroup(item, next);
    }

    private static bool SameGroup(ChatItem a, ChatItem b) =>
        a.Outgoing == b.Outgoing && a.Time.Date == b.Time.Date && (b.Time - a.Time).Duration() < GroupGap;

    private static string DayLabel(DateTimeOffset t)
    {
        var today = DateTimeOffset.Now.Date;
        if (t.Date == today) return "Today";
        if (t.Date == today.AddDays(-1)) return "Yesterday";
        return t.Year == today.Year ? t.ToString("ddd d MMM") : t.ToString("d MMM yyyy");
    }

    /// <summary>One line for the pill and copy: text, link title or URL, or the file name.</summary>
    public static string Preview(ChatMessage m) => m.Kind switch
    {
        MessageKinds.Text => FirstLine(m.Text),
        MessageKinds.Link => !string.IsNullOrWhiteSpace(m.Title) ? m.Title! : m.Url ?? "Link",
        MessageKinds.File => "📎 " + (m.FileName ?? "File"),
        _ => "Unsupported message, update the app",
    };

    private static string FirstLine(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        int n = s.IndexOf('\n');
        return n < 0 ? s : s[..n] + " …";
    }
}
