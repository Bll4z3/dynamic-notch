using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DynamicNotch;

/// <summary>
/// The Phone page's window-level rules (Notch Link chat): a click into its message box takes keyboard focus (like Ask),
/// the page counts as "seen" (read acks, badge cleared) only while it's really on screen, and files dragged onto the
/// open notch while it shows the Phone page go to the phone instead of the Shelf.
/// </summary>
public sealed partial class NotchWindow
{
    /// <summary>The current drag over the notch started while the Phone page was showing: drops go to the phone.</summary>
    private bool _dragToPhone;

    private void BuildPhone()
    {
        _frame.Phone.FocusRequested += () => { TakeFocus(); Ui.Post(UpdateKeyCapture); };
        _frame.Phone.AttachRequested += () => _ = PickFilesAsync();
        _frame.Popup.Changed += _ => UpdatePhoneVisible();
        Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.PageIndex) or nameof(MainViewModel.Overlay)) UpdatePhoneVisible();
        };
    }

    /// <summary>On screen: the notch is open and settled on the Phone page (or its header pop-up), nothing over it.</summary>
    private void UpdatePhoneVisible()
    {
        bool onPage = Vm.CurrentPage == PageId.Phone && Vm.Overlay == NotchOverlay.None && !_frame.Popup.IsOpen;
        bool visible = OpenAndSettled && (onPage || _frame.Popup.Current == PageId.Phone);
        if (Vm.Phone.IsVisible && !visible) _frame.Phone.OnHidden();
        Vm.Phone.IsVisible = visible;
    }

    /// <summary>A drag entering the open notch on the Phone page (with a phone to send to) targets the phone.</summary>
    private bool PhoneTakesDrop() =>
        _state == NotchState.Expanded && Vm.Phone.HasDevice && !Vm.Phone.HistoryUnavailable
        && (Vm.CurrentPage == PageId.Phone && Vm.Overlay == NotchOverlay.None && !_frame.Popup.IsOpen || _frame.Popup.Current == PageId.Phone);

    private void SetPhoneDrop(bool on)
    {
        if (_dragToPhone == on) return;
        _dragToPhone = on;
        _frame.Phone.SetDropActive(on);
    }

    /// <summary>The notch stays open while the file picker is up (the pointer leaves it to use the picker).</summary>
    private bool _pickingFiles;

    /// <summary>
    /// The + in the Phone page's message bar: the Windows file picker (several files at once), each queued like a
    /// dropped file (pending until Phase 7 sends it).
    /// </summary>
    private async Task PickFilesAsync()
    {
        if (_pickingFiles || _hwnd == IntPtr.Zero) return;
        _pickingFiles = true;
        UpdateState();
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            var files = await picker.PickMultipleFilesAsync();
            foreach (var file in files)
            {
                if (string.IsNullOrEmpty(file.Path)) continue;
                var props = await file.GetBasicPropertiesAsync();
                string mime = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType;
                await Vm.Phone.QueueFileAsync(file.Path, (long)props.Size, mime);
            }
        }
        catch (Exception ex) { App.LogError(ex); }
        finally
        {
            _pickingFiles = false;
            _hover = true; // back on the page after picking, like after a drop
            UpdateState();
            ScheduleCollapseCheck();
        }
    }

    /// <summary>Queues the dropped files on the Phone page as pending file messages (Phase 7 sends them). Folders are skipped.</summary>
    private async Task DropOnPhoneAsync(DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            foreach (var file in items.OfType<StorageFile>())
            {
                if (string.IsNullOrEmpty(file.Path)) continue;
                var props = await file.GetBasicPropertiesAsync();
                string mime = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType;
                await Vm.Phone.QueueFileAsync(file.Path, (long)props.Size, mime);
            }
        }
        catch (Exception ex) { App.LogError(ex); }
        finally { deferral.Complete(); }
    }
}
