using Microsoft.UI.Dispatching;

namespace DynamicNotch.Services;

/// <summary>
/// "Something new" dots on the page navigator's icons. Any page or service calls <see cref="SetPageBadge"/>; every
/// navigator (the footer's, and Ask's / the palette's own when they are pages) shows a small dot at that page's icon,
/// popping in with a spring. Opening the page clears it. Safe to call from any thread (it hops to the UI thread).
/// </summary>
public static class PageBadges
{
    private static readonly HashSet<PageId> _on = new();
    private static DispatcherQueue? _ui;

    /// <summary>Raised on the UI thread when a page's badge turns on or off.</summary>
    public static event Action<PageId, bool>? Changed;

    /// <summary>Called once on the UI thread (the open notch's frame) so later calls can hop back to it.</summary>
    public static void Attach(DispatcherQueue ui) => _ui ??= ui;

    public static bool Has(PageId page) => _on.Contains(page);

    /// <summary>Shows (true) or clears (false) the dot on <paramref name="page"/>'s navigator icon.</summary>
    public static void SetPageBadge(PageId page, bool on)
    {
        if (_ui != null && !_ui.HasThreadAccess) { _ui.TryEnqueue(() => SetPageBadge(page, on)); return; }
        if (on ? !_on.Add(page) : !_on.Remove(page)) return;
        Changed?.Invoke(page, on);
    }
}
