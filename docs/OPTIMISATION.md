# Memory and smoothness

What was measured, what changed and why (branch `notch-optimisation`, December 2026). Rule for all of it: nothing may look or
feel different. `scripts/blur-motion-guard.ps1` (baseline re-recorded at 2.14.0) proves no animation line changed.

## Memory

Release builds, same session, `scripts/memory-check.ps1` (committed private memory, MB):

| Point | 2.14.0 | Now |
|---|---|---|
| At rest after start | 264 | 253 |
| After visiting every page | 326 | 284 |
| After 10 copied screenshots | 652 | 312 |
| A minute after closing again | 665 | 307 |

A blank WinUI window alone is about 82 MB, and C# objects only about 10 MB: the rest is native (graphics, text, WinUI).

- **Copied images** (`Services/ClipImage.cs`): the history kept every image uncompressed at full size, plus a second copy on the
  graphics card once shown. Now: the original as lossless PNG bytes (in memory only) and a picture big enough for the card and
  the hover preview. Check: `--clip-selftest`.
- **Native memory is invisible to the collector.** Windows' imaging objects wait for a collection that a 10 MB heap rarely
  triggers, so images are disposed when they leave, and one background collection follows the last copied image.
- **One Win2D device** (`Views/SharedCanvas.cs`): Win2D holds its shared device weakly. Once collected, the next resize built a new
  one on the UI thread (351 ms in one profile). Always use `SharedCanvas.Device`, never `CanvasDevice.GetSharedDevice()`.
- **Segment heap** (both manifests): about 13 MB less at rest.

## Smoothness

Frames are 17 ms. A "gap" is the longest time the UI thread went without one. The notch's own movement runs on the compositor, so
a gap is often a late start or a late detail rather than a visible jump.

- **First use: compiling.** .NET compiled 200+ methods on the UI thread during the first open. Releases now precompile the five
  assemblies that run while the notch animates (csproj, `TrimReadyToRun`): 42 → 15 ms of compiling, +18 MB installed.
- **Ask and the palette** start their animation before taking keyboard focus (`TakeFocusAfterFrame`): the first Ask shows its first
  frame after about 10 ms instead of 200–500, because Windows can block the first focus change for over half a second.
- **Lyrics**: the glows and blurred copies are built when the pointer reaches the button (`LyricsPanel.Prepare`).
- **The window region** is set once per change of state, not up to four times.

Still there: opening and closing again cost 2–3 frames on the UI thread on a quiet PC. Turning off, one at a time, the region, the
path bake, the glow loop, the stagger, the blur and the layout hooks made no clear difference; it is spread over WinUI's drawing.

Tried and dropped: precompiling everything (+59 MB installed for no more benefit); trimming the working set (looks good in Task
Manager, makes the next open stutter); building pages late (they cost 1–2 MB each).

## Measuring

- Release builds only, with the installed app's identity left out: `-p:ApplicationManifest=app.Debug.manifest`.
- Frame timings need an unlocked screen (Windows draws at 30 fps behind the lock screen) and a quiet CPU: run
  `dotnet build-server shutdown` first. Alternate old and new builds; runs taken an hour apart are not comparable.
- `--perf-all [quick] [twice]`: every animation traced in `perf.log`, with the time spent compiling. `twice` separates first-use
  work from what happens every time. `--perf-memory [start|empty]`: memory at fixed points.
