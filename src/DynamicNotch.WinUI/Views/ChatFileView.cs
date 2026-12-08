using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.NotchLink;
using DynamicNotch.Services;
using DynamicNotch.Services.Palette;
using DynamicNotch.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;

namespace DynamicNotch.Views;

/// <summary>
/// The inside of a file bubble on the Phone page (Phase 7): a picture for images and videos (the preview that came
/// with the offer, or the shell thumbnail of the saved file), with a play mark and the length on videos; then the
/// name, a status line ("Preparingâ€¦", "12 MB of 1.1 GB", "Failed Â· â€¦") and, while the file moves, a progress track
/// and a cancel button. A finished file opens on click; a failed or cancelled one of mine offers "Send again".
/// Updated in place as the transfer moves (<see cref="Update"/>), so a recycled bubble never flickers.
/// </summary>
internal sealed class ChatFileView : StackPanel
{
    private const double MediaMaxWidth = 232, MediaMaxHeight = 200, MediaMinSide = 72;
    private readonly ChatThreadView _thread;
    private readonly ChatItem _item;
    private readonly bool _mine;
    private readonly Brush _fg;
    private readonly Grid _media = new(), _row = new();
    private readonly Border _picture = new();
    private readonly ImageBrush _pictureFill = new() { Stretch = Stretch.UniformToFill };
    private readonly Border _duration = new();
    private readonly TextBlock _durationText = new(), _name = new(), _status = new();
    private readonly VectorIcon _icon = new();
    private readonly IconButton _cancel;
    private readonly LevelTrack _track = new(Theme.ActivityTrackHeight - 2);
    private readonly PillButton _again;
    private string? _pictureKey;
    private readonly Border _cancelSlot = new(), _againSlot = new();
    private string? _shownState;
    private bool _wasActive;

    public ChatFileView(ChatThreadView thread, ChatItem item)
    {
        _thread = thread;
        _item = item;
        _mine = item.Outgoing;
        _fg = _mine ? Theme.OnAccentBrush : Theme.PrimaryText;
        var m = item.Message;

        // Picture (images, videos): fitted to the original's shape, round small corners.
        _picture.Background = _pictureFill;
        _picture.CornerRadius = new CornerRadius(PhoneMotion.CornerRound - 4);
        _media.Children.Add(_picture);
        var play = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x90, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            Child = new VectorIcon { Data = Icons.Play, Size = Theme.IconMedium, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), Margin = new Thickness(3, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        _durationText.FontFamily = Theme.FontMedium;
        _durationText.FontSize = Theme.FontCaption - 1;
        _durationText.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
        _duration.Child = _durationText;
        _duration.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0));
        _duration.CornerRadius = new CornerRadius(6);
        _duration.Padding = new Thickness(5, 1, 5, 2);
        _duration.Margin = new Thickness(6);
        _duration.HorizontalAlignment = HorizontalAlignment.Left;
        _duration.VerticalAlignment = VerticalAlignment.Bottom;
        _duration.IsHitTestVisible = false;
        bool video = m.Mime?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true;
        if (video) { _media.Children.Add(play); _media.Children.Add(_duration); }
        _media.Margin = new Thickness(0, 0, 0, Theme.S2);
        _media.Visibility = Visibility.Collapsed;
        _media.HorizontalAlignment = HorizontalAlignment.Left;
        Children.Add(_media);

        // Icon Â· name + status Â· cancel.
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _icon.Data = Icons.File;
        _icon.Size = Theme.IconMedium;
        _icon.Foreground = _fg;
        _icon.VerticalAlignment = VerticalAlignment.Center;
        _icon.Margin = Theme.GapRightS2;
        _row.Children.Add(_icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _name.Text = m.FileName ?? "File";
        _name.Foreground = _fg;
        _name.FontFamily = Theme.FontMedium;
        _name.FontSize = Theme.FontBody;
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _name.MaxLines = 1;
        text.Children.Add(_name);
        _status.Foreground = _fg;
        _status.Opacity = 0.75;
        _status.FontFamily = Theme.Font;
        _status.FontSize = Theme.FontCaption;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(_status);
        Grid.SetColumn(text, 1);
        _row.Children.Add(text);
        _cancel = new IconButton(26, Theme.IconSmall - 2)
        {
            Icon = Icons.Close, Foreground = _fg, Tooltip = "Cancel", Margin = Theme.GapLeftS2, VerticalAlignment = VerticalAlignment.Center,
            Backing = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0, 0, 0)),
        };
        _cancel.Click += () => _thread.CancelTransfer(_item);
        _cancelSlot.Child = _cancel; // its own slot: popping in doesn't fight the button's press squash
        _cancelSlot.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_cancelSlot, 2);
        _row.Children.Add(_cancelSlot);
        Children.Add(_row);

        // Progress, under the row. On my (accent) bubble the fill is the text colour, so it shows against the accent.
        _track.FillBrush = _mine ? Theme.OnAccentBrush : Theme.AccentBrush;
        _track.Margin = new Thickness(0, 2, 0, -4);
        Children.Add(_track);

        _again = new PillButton(Icons.Retry, "Send again", quiet: true) { Compact = true, Margin = Theme.GapTopS2, HorizontalAlignment = HorizontalAlignment.Left };
        _again.Click += () => _thread.SendAgain(_item);
        _againSlot.Child = _again;
        _againSlot.HorizontalAlignment = HorizontalAlignment.Left;
        Children.Add(_againSlot);

        Tapped += (_, e) =>
        {
            if (OpenablePath() is not { } path) return;
            e.Handled = true;
            _thread.OpenFile(path);
        };
        Update();
    }

    /// <summary>Where the finished file is on this PC (mine: the file I sent; the phone's: the saved copy), if it's still there.</summary>
    public string? OpenablePath()
    {
        var t = _item.Transfer;
        string? path = _mine ? _item.Message.FilePath ?? t?.Path : t?.State == TransferStates.Done ? t.Path : null;
        if (_mine && t?.State is TransferStates.Failed or TransferStates.Cancelled && path != null && !File.Exists(path)) return null;
        return path != null && File.Exists(path) ? path : null;
    }

    /// <summary>Shows the transfer's current state (called on every change: state, progress, a new preview).</summary>
    public void Update()
    {
        var m = _item.Message;
        var t = _item.Transfer;
        string state = t?.State ?? "";
        bool active = t?.IsActive == true;
        long size = t?.Size ?? m.FileSize ?? 0;

        _status.Text = t == null ? FileSize(m.FileSize) : state switch
        {
            TransferStates.Preparing => "Preparingâ€¦",
            TransferStates.Offered => _item.State == ChatStates.Queued ? "Waiting for the phone" : "Waiting for the phone to accept",
            TransferStates.Transferring => t.Bytes > 0 ? $"{FileSize(t.Bytes)} of {FileSize(size)}" : (_mine ? "Startingâ€¦" : "Receivingâ€¦"),
            TransferStates.Done => FileSize(size),
            TransferStates.Failed => "Failed Â· " + Reason(t.Reason),
            TransferStates.Cancelled => "Cancelled",
            _ => FileSize(size),
        };
        // A new state (not every progress tick) eases in: the status line fades up, buttons pop, the track appears.
        bool first = _shownState == null;
        bool changed = !first && state != _shownState;
        _shownState = state;
        bool animate = changed && !PhoneMotion.Plain;
        _cancelSlot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (animate && active && !_wasActive) { Motions.PopIn(_cancelSlot); FadeIn(_track, 220); }
        if (animate) FadeIn(_status, 200, to: 0.75f);
        _wasActive = active;
        _track.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active)
        {
            bool unknown = state is TransferStates.Preparing || state == TransferStates.Offered || (state == TransferStates.Transferring && t!.Bytes == 0);
            _track.Indeterminate = unknown;
            if (!unknown) _track.SetValue(t!.Fraction, animate: !PhoneMotion.Plain);
        }
        bool ended = state is TransferStates.Failed or TransferStates.Cancelled;
        bool again = _mine && ended && m.FilePath != null && File.Exists(m.FilePath);
        if (again && animate && _againSlot.Visibility != Visibility.Visible) Motions.PopIn(_againSlot, 0.06);
        _againSlot.Visibility = again ? Visibility.Visible : Visibility.Collapsed;
        _name.Opacity = ended ? 0.7 : 1;

        bool openable = OpenablePath() != null;
        ToolTipService.SetToolTip(this, openable ? "Open" : null);

        if (t?.DurationMs is > 0) _durationText.Text = Duration(t.DurationMs.Value);
        _duration.Visibility = t?.DurationMs is > 0 ? Visibility.Visible : Visibility.Collapsed;
        _ = UpdatePictureAsync(t);
    }

    /// <summary>Shows the preview: from the offer if there is one, else the saved file's shell thumbnail. Kept across updates.</summary>
    private async Task UpdatePictureAsync(TransferInfo? t)
    {
        var m = _item.Message;
        if (!FilePreviews.IsMedia(m.Mime)) return;
        string? local = OpenablePath();
        string key = t?.Thumb is { Length: > 0 } ? "offer" : local != null ? "file:" + local : "";
        if (key == _pictureKey) return;
        _pictureKey = key;
        if (key.Length == 0) return;
        SoftwareBitmap? bitmap = key == "offer"
            ? await ThumbCache.GetAsync(m.DeviceId + "|" + m.FileId, () => FilePreviews.DecodeAsync(t!.Thumb))
            : await ShellImage.LoadAsync(local!, FilePreviews.MaxSide, thumbnail: true);
        if (key != _pictureKey || bitmap is not { PixelWidth: > 0 }) return;
        var source = await ImageLoader.ToSourceAsync(bitmap);
        if (key != _pictureKey || source == null) return;
        // The original's shape if known (the preview may be letterboxed by the shell), within the bubble's max box.
        double w = t?.Width ?? bitmap.PixelWidth, h = t?.Height ?? bitmap.PixelHeight;
        double k = Math.Min(MediaMaxWidth / w, MediaMaxHeight / h);
        _media.Width = Math.Max(MediaMinSide, Math.Round(w * k));
        _media.Height = Math.Max(MediaMinSide, Math.Round(h * k));
        _pictureFill.ImageSource = source;
        bool appearing = _media.Visibility != Visibility.Visible;
        _media.Visibility = Visibility.Visible;
        _icon.Visibility = Visibility.Collapsed; // the picture says what it is
        if (appearing && !PhoneMotion.Plain)
        {
            // The picture develops in: a quick fade with a slight settle in size.
            Motions.CentreOrigin(_media);
            var v = Anim.VisualOf(_media);
            var c = v.Compositor;
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.2f, 0.8f), new System.Numerics.Vector2(0.3f, 1)));
            fade.Duration = PhoneMotion.Ms(260);
            v.StartAnimation("Opacity", fade);
            var grow = c.CreateVector3KeyFrameAnimation();
            grow.InsertKeyFrame(0, new System.Numerics.Vector3(0.96f, 0.96f, 1));
            grow.InsertKeyFrame(1, System.Numerics.Vector3.One, c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.2f, 0.9f), new System.Numerics.Vector2(0.3f, 1)));
            grow.Duration = PhoneMotion.Ms(320);
            v.StartAnimation("Scale", grow);
        }
    }

    /// <summary>Fades an element up from nothing to <paramref name="to"/> (its normal opacity) over <paramref name="ms"/> (at 1x).</summary>
    private static void FadeIn(UIElement el, double ms, float to = 1)
    {
        var v = Anim.VisualOf(el);
        var c = v.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, 0);
        a.InsertKeyFrame(1, to, c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.2f, 0.8f), new System.Numerics.Vector2(0.3f, 1)));
        a.Duration = PhoneMotion.Ms(ms);
        v.StartAnimation("Opacity", a); // ends at the element's usual opacity (the status line is 0.75)
    }

    private static string Reason(string? reason) => reason switch
    {
        NotchLink.Protocol.FileFailReasons.HashMismatch => "damaged on the way",
        NotchLink.Protocol.FileFailReasons.NoSpace => "not enough space",
        NotchLink.Protocol.FileFailReasons.Expired => "expired",
        _ => "couldn't read or save it",
    };

    private static string Duration(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    public static string FileSize(long? bytes) => bytes switch
    {
        null => "",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };

    /// <summary>Decoded previews by file, so scrolling back past a picture doesn't decode it again (last 64).</summary>
    private static class ThumbCache
    {
        private static readonly Dictionary<string, Task<SoftwareBitmap?>> Map = new();
        private static readonly LinkedList<string> Order = new();

        public static Task<SoftwareBitmap?> GetAsync(string key, Func<Task<SoftwareBitmap?>> load)
        {
            if (Map.TryGetValue(key, out var hit)) { Order.Remove(key); Order.AddFirst(key); return hit; }
            var task = load();
            Map[key] = task;
            Order.AddFirst(key);
            while (Order.Count > 64) { Map.Remove(Order.Last!.Value); Order.RemoveLast(); }
            return task;
        }
    }
}
