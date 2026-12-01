using System.Collections.ObjectModel;
using DynamicNotch.Services;
using Microsoft.UI.Dispatching;

namespace DynamicNotch.ViewModels;

/// <summary>Where the media player's Spotify panel is: closed, the playlist panel, or one playlist's songs.</summary>
public enum SpotifyPanelView { Closed, Panel, Playlist, Queue }

/// <summary>One group of playlists in the panel (a header only when both groups show).</summary>
public sealed record PlaylistSection(string? Header, IReadOnlyList<SpotifyPlaylist> Items);

/// <summary>
/// The media player's Spotify panel (Views/SpotifyPanel.cs, Views/PlaylistView.cs): shown while Spotify is the
/// player. The arrow under the controls opens the panel (the notch grows downwards): a search bar, then your recently
/// played playlists and / or the ones picked in Settings. A playlist opens its songs (paged); a song plays from there
/// with the playlist carrying on after it. Typing searches songs (debounced, at most 10 results); a result plays, or
/// "+" queues it. Every Spotify call goes through <see cref="SpotifyService"/>; problems become a short notice
/// ("Open Spotify to play", offline, rate limited…), never an exception.
/// </summary>
public sealed class SpotifyLibraryViewModel : ObservableObject
{
    private readonly MusicViewModel _music;
    private readonly SpotifyService _spotify;
    private readonly SettingsService _settings;
    private readonly DispatcherQueueTimer _debounce;
    private CancellationTokenSource? _searchCts, _playlistCts;
    private int _searchVersion, _sectionsVersion;
    private DateTimeOffset _sectionsLoaded;
    private List<SpotifyPlaylist>? _recent, _mine;
    private const int SearchDebounceMs = 300;
    /// <summary>With fewer recent playlists than this, your own playlists fill the panel up.</summary>
    private const int FillUpTo = 6;

    public SpotifyLibraryViewModel(MusicViewModel music, SpotifyService spotify, SettingsService settings)
    {
        _music = music;
        _spotify = spotify;
        _settings = settings;
        _debounce = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _debounce.IsRepeating = false;
        _debounce.Interval = TimeSpan.FromMilliseconds(SearchDebounceMs);
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = SearchAsync(); };
        bool wasSpotify = IsSpotifySource;
        music.PropertyChanged += (_, _) =>
        {
            bool now = IsSpotifySource;
            if (now == wasSpotify) return;
            wasSpotify = now;
            OnPropertyChanged(nameof(IsSpotifySource));
            OnPropertyChanged(nameof(CanShowQueue));
            if (!now) Close(); // something else is playing: the panel goes with the arrow
        };
        music.TrackChanged += OnTrackChanged;
        spotify.QueueUpdated += OnQueueFetched;
        spotify.Changed += () => { OnPropertyChanged(nameof(CanShowQueue)); if (!spotify.HasLibraryScopes) SetQueue(null); };
        spotify.Changed += () => { _recent = null; _mine = null; _sectionsLoaded = default; if (IsOpen) _ = LoadSectionsAsync(force: true); };
        settings.Changed += () =>
        {
            string key = PinnedKey();
            if (key == _pinnedKey) return;
            _pinnedKey = key;
            if (IsOpen) BuildSections();
        };
        _pinnedKey = PinnedKey();
    }

    /// <summary>Spotify is the media player's source (the arrow shows).</summary>
    public bool IsSpotifySource => _music.HasMedia && _music.SourceApp.Contains("Spotify", StringComparison.OrdinalIgnoreCase);

    private SpotifyPanelView _view;
    public SpotifyPanelView View { get => _view; private set { if (Set(ref _view, value)) OnPropertyChanged(nameof(IsOpen)); } }
    /// <summary>The notch is tall for the panel (the playlist panel or a playlist's songs).</summary>
    public bool IsOpen => _view != SpotifyPanelView.Closed;

    /// <summary>A short message for the panel's notice pill (true = a problem). Raised on the UI thread.</summary>
    public event Action<string, bool>? Notice;
    /// <summary>"Open Settings" in the panel (connect / reconnect / pick playlists).</summary>
    public event Action? SettingsRequested;
    public void RequestSettings() => SettingsRequested?.Invoke();

    public void TogglePanel()
    {
        if (IsOpen) Close();
        else Open();
    }

    public void Open()
    {
        if (!IsSpotifySource) return;
        View = SpotifyPanelView.Panel;
        _ = LoadSectionsAsync();
    }

    public void Close()
    {
        _playlistCts?.Cancel();
        ClearSearch();
        View = SpotifyPanelView.Closed;
    }

    // =========================================================================================================
    // The queue
    // =========================================================================================================
    private SpotifyPanelView _queueReturn;

    /// <summary>The queue button shows: Spotify plays and the account allows playback reading.</summary>
    public bool CanShowQueue => IsSpotifySource && _spotify.HasLibraryScopes;

    private SpotifyQueue? _queue;
    /// <summary>The queue on screen (null until loaded). Each change is raised with <see cref="QueueChanged"/> for the view to animate.</summary>
    public SpotifyQueue? Queue => _queue;
    public event Action? QueueChanged;

    private bool _queueLoading;
    public bool QueueLoading { get => _queueLoading; private set => Set(ref _queueLoading, value); }

    private string? _queueMessage;
    /// <summary>A problem loading the queue (offline, no device…), shown inline in the queue view.</summary>
    public string? QueueMessage { get => _queueMessage; private set => Set(ref _queueMessage, value); }

    /// <summary>Opens the queue view (from the player, or from the panel: Back returns there).</summary>
    public void OpenQueue()
    {
        if (!CanShowQueue) return;
        if (View != SpotifyPanelView.Queue) _queueReturn = View == SpotifyPanelView.Playlist ? SpotifyPanelView.Panel : View;
        ClearSearch();
        View = SpotifyPanelView.Queue;
        // Fresh unless a fetch just happened (the Next prediction fetches the queue a moment after every song).
        if (_spotify.LastQueue is { } last && _queue == null) SetQueue(last);
        if (DateTimeOffset.Now - _spotify.LastQueueAt > TimeSpan.FromSeconds(4)) _ = RefreshQueueAsync();
    }

    /// <summary>Dev (--spotify-panel queue-demo): shows songs from a read-only search as the queue, then moves it up every few seconds.</summary>
    internal async void DevQueueDemo(bool playThird = false)
    {
        var r = await _spotify.SearchTracksAsync("nines");
        if (!r.Ok || r.Value!.Count < 3) return;
        var all = r.Value;
        SetQueue(new SpotifyQueue(all[0], all.Skip(1).Take(6).ToList()));
        OpenQueue();
        if (playThird) { await Task.Delay(3500); await PlayQueuedAsync(_queue!.Items[2], dryRun: true); return; } // a click on the 3rd song
        for (int i = 1; i < 4; i++)
        {
            await Task.Delay(3500);
            SetQueue(new SpotifyQueue(all[i], all.Skip(i + 1).Take(6).ToList())); // the next song moves up; one joins at the end
        }
    }

    /// <summary>Shows a song in the player at once (set by the app: Spotify reports changes late). Args: song, songs skipped past.</summary>
    public Func<SpotifyTrack, IEnumerable<string>, Task>? ExpectTrack { get; set; }

    private bool _playingQueued;

    /// <summary>
    /// Plays a song from the queue: the queue moves up to it at once (the songs before it leave), the player shows it,
    /// then Spotify is asked (jump within the playlist, else skip forward to it). A problem shows as a notice and the
    /// next fetch puts the real queue back.
    /// </summary>
    public async Task PlayQueuedAsync(SpotifyTrack t) => await PlayQueuedAsync(t, dryRun: false);

    /// <param name="dryRun">Dev: only the on-screen part (no request to Spotify).</param>
    private async Task PlayQueuedAsync(SpotifyTrack t, bool dryRun)
    {
        if (_playingQueued || _queue is not { } q) return;
        int position = -1;
        for (int i = 0; i < q.Items.Count; i++) if (ReferenceEquals(q.Items[i], t)) { position = i; break; }
        if (position < 0) position = q.Items.ToList().FindIndex(x => x.Uri == t.Uri);
        if (position < 0) return;
        _playingQueued = true;
        try
        {
            var passing = q.Items.Take(position).Select(x => x.Name).Append(q.Current?.Name ?? _music.Snapshot.Title).ToList();
            SetQueue(new SpotifyQueue(q.Items[position], q.Items.Skip(position + 1).ToList())); // optimistic
            if (ExpectTrack != null) await ExpectTrack(q.Items[position], passing);
            if (dryRun) return;
            var e = await _spotify.PlayQueuedAsync(q.Items[position], position);
            if (e != SpotifyError.None) { Notice?.Invoke(_spotify.Describe(e), true); _ = RefreshQueueAsync(); return; }
            await Task.Delay(1500); // then confirm with Spotify's own queue (stale answers are retried)
            if (View == SpotifyPanelView.Queue) _ = RefreshQueueAsync();
        }
        finally { _playingQueued = false; }
    }

    public void CloseQueue()
    {
        if (View == SpotifyPanelView.Queue) View = _queueReturn;
    }

    public async Task RefreshQueueAsync()
    {
        QueueLoading = _queue == null;
        SpotifyResult<SpotifyQueue> r;
        try { r = await _spotify.GetQueueAsync(); }
        catch (Exception ex) { App.LogError(ex); r = SpotifyResult<SpotifyQueue>.Fail(SpotifyError.Failed); }
        QueueLoading = false;
        if (r.Ok) return; // the queue itself arrives through QueueUpdated
        if (_queue is { Items.Count: > 0 }) Notice?.Invoke(_spotify.Describe(r.Error), true); // keep the songs on screen
        else QueueMessage = _spotify.Describe(r.Error);
    }

    private int _staleRetries;

    /// <summary>
    /// A fetched queue. Spotify's queue lags a song change by a moment: one whose "currently playing" isn't the song on
    /// screen is stale, so it's ignored (and fetched again shortly while the queue is open) instead of flipping the list back.
    /// </summary>
    private async void OnQueueFetched(SpotifyQueue q)
    {
        var title = _music.Snapshot.Title.Trim();
        bool stale = q.Current != null && title.Length > 0 && !string.Equals(q.Current.Name.Trim(), title, StringComparison.OrdinalIgnoreCase);
        if (!stale) { _staleRetries = 0; SetQueue(q); return; }
        if (View != SpotifyPanelView.Queue || _staleRetries >= 3) { if (_queue == null) SetQueue(q); return; }
        _staleRetries++;
        await Task.Delay(1800);
        if (View == SpotifyPanelView.Queue) _ = RefreshQueueAsync();
    }

    private void SetQueue(SpotifyQueue? q)
    {
        _queue = q;
        if (q != null) QueueMessage = null;
        OnPropertyChanged(nameof(Queue));
        QueueChanged?.Invoke();
    }

    /// <summary>
    /// A new song: if it's the first one queued, the queue moves up at once (the fetch a moment later confirms it), so
    /// the open queue view animates the change instead of waiting for Spotify.
    /// </summary>
    private void OnTrackChanged()
    {
        if (_queue is not { } q || q.Items.Count == 0) return;
        var title = _music.Snapshot.Title.Trim();
        if (title.Length == 0 || q.Current != null && string.Equals(q.Current.Name.Trim(), title, StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(q.Items[0].Name.Trim(), title, StringComparison.OrdinalIgnoreCase))
            SetQueue(new SpotifyQueue(q.Items[0], q.Items.Skip(1).ToList()));
    }

    // =========================================================================================================
    // The playlist panel
    // =========================================================================================================
    private IReadOnlyList<PlaylistSection> _sections = Array.Empty<PlaylistSection>();
    public IReadOnlyList<PlaylistSection> Sections { get => _sections; private set => Set(ref _sections, value); }

    private bool _loading;
    public bool IsLoading { get => _loading; private set => Set(ref _loading, value); }

    private string? _panelMessage;
    /// <summary>Shown instead of the playlists (not connected, offline, nothing to show…).</summary>
    public string? PanelMessage { get => _panelMessage; private set => Set(ref _panelMessage, value); }

    private bool _panelNeedsSettings;
    /// <summary>The message comes with an "Open Settings" button.</summary>
    public bool PanelNeedsSettings { get => _panelNeedsSettings; private set => Set(ref _panelNeedsSettings, value); }

    private bool _panelCanRetry;
    /// <summary>The message is a problem loading (offline, busy…): the panel offers "Try again".</summary>
    public bool PanelCanRetry { get => _panelCanRetry; private set => Set(ref _panelCanRetry, value); }

    /// <summary>"Try again" after the playlists failed to load.</summary>
    public void RetrySections()
    {
        PanelMessage = null;
        PanelCanRetry = false;
        _ = LoadSectionsAsync(force: true);
    }

    private string _pinnedKey;
    private string Source => _settings.Current.SpotifyPlaylistSource;
    private string PinnedKey() => Source + "|" + string.Join(",", _settings.Current.SpotifyPinnedPlaylists.Select(p => p.Id));

    /// <summary>Loads the recently played playlists (if the panel lists them) and rebuilds the sections.</summary>
    public async Task LoadSectionsAsync(bool force = false)
    {
        if (!_spotify.IsConnected) { ShowPanelMessage("Connect your Spotify account to see your playlists here.", settings: true); return; }
        if (!_spotify.HasLibraryScopes) { ShowPanelMessage("Reconnect Spotify in Settings to allow playlists and playback.", settings: true); return; }
        BuildSections(); // pinned ones (and the last recent list) show at once
        if (Source == "selected") return;
        if (!force && _recent != null && DateTimeOffset.Now - _sectionsLoaded < TimeSpan.FromMinutes(2)) return;
        int v = ++_sectionsVersion;
        IsLoading = _recent == null;
        SpotifyResult<List<SpotifyPlaylist>> r;
        try { r = await _spotify.RecentPlaylistsAsync(); }
        catch (Exception ex) { App.LogError(ex); r = SpotifyResult<List<SpotifyPlaylist>>.Fail(SpotifyError.Failed); } // never stuck on "Loading…"
        if (v != _sectionsVersion) return;
        if (r.Ok)
        {
            _recent = r.Value;
            // Spotify often reports no playlist for recent songs (empty contexts): your own playlists fill the panel up.
            if (_recent!.Count < FillUpTo)
            {
                try { if (await _spotify.MyPlaylistsAsync() is { Ok: true } mine && v == _sectionsVersion) _mine = mine.Value; }
                catch (Exception ex) { App.LogError(ex); } // the recent ones still show
            }
            if (v != _sectionsVersion) return;
            IsLoading = false;
            _sectionsLoaded = DateTimeOffset.Now;
            BuildSections();
        }
        else
        {
            IsLoading = false;
            if (_recent != null) Notice?.Invoke(_spotify.Describe(r.Error), true); // the last list stays on screen
            else if (_settings.Current.SpotifyPinnedPlaylists.Count > 0 && Source == "both") { BuildSections(); Notice?.Invoke(_spotify.Describe(r.Error), true); }
            else
            {
                bool settings = r.Error is SpotifyError.NotConnected or SpotifyError.MissingScopes or SpotifyError.NotRegistered;
                ShowPanelMessage(_spotify.Describe(r.Error), settings, retry: !settings);
            }
        }
    }

    private void BuildSections()
    {
        var pinned = _settings.Current.SpotifyPinnedPlaylists
            .Select(p => new SpotifyPlaylist(p.Id, string.IsNullOrEmpty(p.Uri) ? $"spotify:playlist:{p.Id}" : p.Uri, p.Name, p.ImageUrl, null)).ToList();
        var recent = _recent ?? new List<SpotifyPlaylist>();
        // Liked Songs picked: Spotify's own "Liked Songs" context (when it shows up as a recent playlist) would repeat it.
        if (pinned.Any(p => p.Id == SpotifyService.LikedSongsId)) recent = recent.Where(r => r.Name != "Liked Songs").ToList();
        string recentHeader = "Recently played";
        // Few or no recent playlists: the rest of the panel shows your own (not already shown).
        List<SpotifyPlaylist> fill = recent.Count < FillUpTo && _recent != null && _mine is { Count: > 0 } mine
            ? mine.Where(m => recent.All(r => r.Id != m.Id) && pinned.All(p => p.Id != m.Id)).Take(12 - recent.Count).ToList()
            : new List<SpotifyPlaylist>();
        if (recent.Count == 0 && fill.Count > 0) { recent = fill; fill = new List<SpotifyPlaylist>(); recentHeader = "Your playlists"; }
        var sections = new List<PlaylistSection>();
        switch (Source)
        {
            case "selected":
                if (pinned.Count > 0) sections.Add(new PlaylistSection(null, pinned));
                break;
            case "both":
                if (pinned.Count > 0) sections.Add(new PlaylistSection("Pinned", pinned));
                var rest = recent.Where(r => pinned.All(p => p.Id != r.Id)).ToList();
                if (rest.Count > 0) sections.Add(new PlaylistSection(pinned.Count > 0 || recentHeader != "Recently played" || fill.Count > 0 ? recentHeader : null, rest));
                if (fill.Count > 0) sections.Add(new PlaylistSection("Your playlists", fill));
                break;
            default:
                if (recent.Count > 0) sections.Add(new PlaylistSection(recentHeader == "Recently played" && fill.Count == 0 ? null : recentHeader, recent));
                if (fill.Count > 0) sections.Add(new PlaylistSection("Your playlists", fill));
                break;
        }
        Sections = sections;
        if (sections.Count > 0) { PanelMessage = null; PanelNeedsSettings = false; PanelCanRetry = false; return; }
        if (Source == "selected") ShowPanelMessage("Pick playlists for the notch in Settings ▸ General ▸ Notch playlists.", settings: true);
        else if (_recent != null) ShowPanelMessage(Source == "both" ? "No playlists yet. Pick some in Settings, or play one in Spotify." : "No recently played playlists yet. Play one in Spotify and it shows up here.", settings: Source == "both");
        else { PanelMessage = null; PanelNeedsSettings = false; PanelCanRetry = false; } // still loading
    }

    private void ShowPanelMessage(string text, bool settings, bool retry = false)
    {
        Sections = Array.Empty<PlaylistSection>();
        IsLoading = false;
        PanelCanRetry = retry;
        PanelNeedsSettings = settings;
        PanelMessage = text;
    }

    // =========================================================================================================
    // A playlist's songs
    // =========================================================================================================
    private SpotifyPlaylist? _playlist;
    public SpotifyPlaylist? Playlist { get => _playlist; private set => Set(ref _playlist, value); }

    /// <summary>The songs loaded so far (more load as the list scrolls).</summary>
    public ObservableCollection<SpotifyTrack> Tracks { get; } = new();

    private bool _tracksLoading;
    public bool TracksLoading { get => _tracksLoading; private set => Set(ref _tracksLoading, value); }

    private bool _forbidden;
    /// <summary>Not your playlist (403): only "Play playlist" is offered.</summary>
    public bool PlaylistForbidden { get => _forbidden; private set => Set(ref _forbidden, value); }

    private string? _playlistMessage;
    public string? PlaylistMessage { get => _playlistMessage; private set => Set(ref _playlistMessage, value); }

    private int _trackTotal;
    /// <summary>How many songs Spotify says the playlist has (0 until the first page is in).</summary>
    public int TrackTotal { get => _trackTotal; private set => Set(ref _trackTotal, value); }

    private int? _nextOffset;
    /// <summary>
    /// The playlist whose page is loading right now (its token), or null. Per playlist rather than a plain flag: a page
    /// still loading for the playlist you just left must not stop the new one from loading (it used to: the new list
    /// stayed blank, since nothing asked again).
    /// </summary>
    private CancellationTokenSource? _loadingFor;

    private bool _playlistCanRetry;
    /// <summary>The songs failed to load (offline, busy…): the view offers "Try again".</summary>
    public bool PlaylistCanRetry { get => _playlistCanRetry; private set => Set(ref _playlistCanRetry, value); }

    public void OpenPlaylist(SpotifyPlaylist p)
    {
        ClearSearch();
        _playlistCts?.Cancel();
        _playlistCts = new CancellationTokenSource();
        Playlist = p;
        Tracks.Clear();
        PlaylistForbidden = false;
        PlaylistMessage = null;
        PlaylistCanRetry = false;
        TrackTotal = 0;
        _nextOffset = 0;
        View = SpotifyPanelView.Playlist;
        _ = LoadMoreAsync();
    }

    /// <summary>"Try again" after the songs failed to load.</summary>
    public void RetryPlaylist()
    {
        if (Playlist is not { } p) return;
        if (Tracks.Count == 0) { OpenPlaylist(p); return; }
        PlaylistMessage = null;
        PlaylistCanRetry = false;
        _ = LoadMoreAsync();
    }

    public void BackToPanel()
    {
        _playlistCts?.Cancel();
        if (View == SpotifyPanelView.Playlist) View = SpotifyPanelView.Panel;
        else if (View == SpotifyPanelView.Queue) CloseQueue();
    }

    /// <summary>The next page of songs (the list asks as you scroll near its end).</summary>
    public async Task LoadMoreAsync()
    {
        if (_nextOffset is not { } offset || Playlist is not { } p || _playlistCts is not { } cts || ReferenceEquals(_loadingFor, cts)) return;
        _loadingFor = cts;
        TracksLoading = Tracks.Count == 0;
        try
        {
            var r = await _spotify.PlaylistTracksAsync(p.Id, offset, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(p, Playlist)) return;
            if (r.Ok)
            {
                foreach (var t in r.Value!.Tracks) Tracks.Add(t);
                _nextOffset = r.Value.NextOffset;
                TrackTotal = r.Value.Total;
                if (Tracks.Count == 0 && _nextOffset == null) PlaylistMessage = "This playlist has no songs that can be played here.";
            }
            else if (r.Error == SpotifyError.Forbidden || r.Error == SpotifyError.NotFound)
            {
                _nextOffset = null;
                if (Tracks.Count == 0) PlaylistForbidden = true; // someone else's playlist (Development Mode)
            }
            else if (Tracks.Count == 0) { PlaylistCanRetry = true; PlaylistMessage = _spotify.Describe(r.Error); }
            else Notice?.Invoke(_spotify.Describe(r.Error), true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Never a blank list: anything unexpected becomes a message with "Try again".
            App.LogError(ex);
            if (!cts.IsCancellationRequested && ReferenceEquals(p, Playlist) && Tracks.Count == 0)
            {
                PlaylistCanRetry = true;
                PlaylistMessage = _spotify.Describe(SpotifyError.Failed);
            }
        }
        finally
        {
            // Only the load that's current clears the state (a cancelled one finishing late must not hide the new one's spinner).
            if (ReferenceEquals(_loadingFor, cts)) { _loadingFor = null; TracksLoading = false; }
        }
    }

    /// <summary>Plays the song inside the playlist (offset = its URI), so the playlist carries on after it.</summary>
    public async Task PlayInPlaylistAsync(SpotifyTrack t)
    {
        if (Playlist is not { } p) return;
        Report(await _spotify.PlayInContextAsync(p.Uri, t.Uri), $"Playing {t.Name}");
    }

    /// <summary>Plays the playlist from the start (the only option for someone else's playlist).</summary>
    public async Task PlayPlaylistAsync(SpotifyPlaylist? p = null)
    {
        p ??= Playlist;
        if (p == null) return;
        Report(await _spotify.PlayInContextAsync(p.Uri, null), $"Playing {p.Name}");
    }

    // =========================================================================================================
    // Search
    // =========================================================================================================
    private string _query = "";
    /// <summary>The search box's text. Songs are searched ~300 ms after the last key press.</summary>
    public string Query
    {
        get => _query;
        set
        {
            value ??= "";
            if (value == _query) return;
            bool wasSearching = IsSearching;
            _query = value;
            OnPropertyChanged();
            if (IsSearching != wasSearching) OnPropertyChanged(nameof(IsSearching));
            _debounce.Stop();
            _searchCts?.Cancel();
            // Any answer still on its way is for older text now: it must never land over what this text finds.
            _searchVersion++;
            if (!IsSearching) { ReplaceResults(Array.Empty<SpotifyTrack>()); SearchLoading = false; SearchError = false; SearchMessage = null; return; }
            SearchLoading = true;
            _debounce.Start();
        }
    }

    private bool _searchError;
    /// <summary>The last search failed (offline, busy…): the panel shows the message with "Try again".</summary>
    public bool SearchError { get => _searchError; private set => Set(ref _searchError, value); }

    /// <summary>Raised once per finished search (or when the box is cleared), after <see cref="Results"/> holds the new list.</summary>
    public event Action? ResultsReplaced;

    /// <summary>Swaps the whole result list in one go (the panel rebuilds once, not once per song).</summary>
    private void ReplaceResults(IReadOnlyList<SpotifyTrack> tracks)
    {
        if (Results.Count == 0 && tracks.Count == 0) { ResultsReplaced?.Invoke(); return; }
        Results.Clear();
        foreach (var t in tracks) Results.Add(t);
        ResultsReplaced?.Invoke();
    }

    /// <summary>"Try again" after a failed search.</summary>
    public void RetrySearch()
    {
        if (!IsSearching) return;
        _debounce.Stop();
        _ = SearchAsync();
    }

    /// <summary>There's text in the box: results replace the playlists.</summary>
    public bool IsSearching => _query.Trim().Length > 0;

    public ObservableCollection<SpotifyTrack> Results { get; } = new();

    private bool _searchLoading;
    public bool SearchLoading { get => _searchLoading; private set => Set(ref _searchLoading, value); }

    private string? _searchMessage;
    public string? SearchMessage { get => _searchMessage; private set => Set(ref _searchMessage, value); }

    public void ClearSearch() => Query = "";

    /// <summary>
    /// Searches the box's text. Every change of the text bumps <see cref="_searchVersion"/>, so an answer is used only if
    /// the text hasn't changed since it was asked for (a slow answer for "ab" can't replace the results for "abc", and a
    /// cancelled request can't clear them). Always ends in results, "no songs", or an error with "Try again": never blank.
    /// </summary>
    private async Task SearchAsync()
    {
        string q = _query.Trim();
        if (q.Length == 0) return;
        int v = ++_searchVersion;
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        SearchLoading = true;
        SearchError = false;
        SpotifyResult<List<SpotifyTrack>> r;
        try { r = await _spotify.SearchTracksAsync(q, cts.Token); }
        catch (OperationCanceledException) { return; } // newer text took over (it has its own search)
        catch (Exception ex) { App.LogError(ex); r = SpotifyResult<List<SpotifyTrack>>.Fail(SpotifyError.Failed); }
        if (v != _searchVersion || cts.IsCancellationRequested) return;
        SearchLoading = false;
        if (r.Ok)
        {
            SearchError = false;
            SearchMessage = r.Value!.Count == 0 ? $"No songs found for “{q}”" : null;
            ReplaceResults(r.Value);
        }
        else
        {
            // Results for older text would pose as answers to this one: clear them and show the problem instead.
            SearchError = true;
            SearchMessage = _spotify.Describe(r.Error);
            ReplaceResults(Array.Empty<SpotifyTrack>());
        }
    }

    /// <summary>Plays a search result on its own.</summary>
    public async Task PlayTrackAsync(SpotifyTrack t) => Report(await _spotify.PlayTrackAsync(t.Uri), $"Playing {t.Name}");

    /// <summary>Enter in the search box: plays the top result (once results are in).</summary>
    public async Task PlayTopResultAsync()
    {
        if (_debounce.IsRunning) { _debounce.Stop(); await SearchAsync(); }
        if (Results.FirstOrDefault() is { } top) await PlayTrackAsync(top);
    }

    /// <summary>"+": adds the song to the end of the queue.</summary>
    public async Task QueueAsync(SpotifyTrack t) => Report(await _spotify.QueueAsync(t.Uri), $"Added to queue: {t.Name}", always: true);

    private void Report(SpotifyError e, string success, bool always = false)
    {
        if (e != SpotifyError.None) Notice?.Invoke(_spotify.Describe(e), true);
        else if (always) Notice?.Invoke(success, false);
    }
}
