using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;

namespace DynamicNotch.Views;

/// <summary>
/// The one Win2D graphics device the whole app draws with. Win2D only remembers its shared device weakly: between uses the
/// collector could drop it, and the next notch resize then built a new one on the UI thread, in the middle of the animation
/// (up to 350 ms), often next to older devices still alive. Holding it here keeps exactly one.
/// </summary>
internal static class SharedCanvas
{
    private static CanvasDevice? _held;
    private static DispatcherQueueTimer? _trim;

    /// <summary>The shared device. Still asks Win2D every time: it hands out a fresh one if the graphics driver was reset.</summary>
    public static CanvasDevice Device
    {
        get
        {
            var device = CanvasDevice.GetSharedDevice();
            if (!ReferenceEquals(device, _held)) _held = device;
            return device;
        }
    }

    /// <summary>
    /// UI thread, after drawing textures: Direct2D keeps the scratch surfaces it drew with for next time. Our textures are drawn
    /// once, so the scratch goes back to the system a moment after the last one.
    /// </summary>
    public static void TrimSoon()
    {
        if (_trim == null)
        {
            if (DispatcherQueue.GetForCurrentThread() is not { } queue) return;
            _trim = queue.CreateTimer();
            _trim.IsRepeating = false;
            _trim.Interval = TimeSpan.FromSeconds(2);
            _trim.Tick += (_, _) => { try { Device.Trim(); } catch { /* device lost: nothing to give back */ } };
        }
        _trim.Stop();
        _trim.Start();
    }
}
