# Blur effects that follow the notch's animations (plan)

> Approved 2026-12-10. Build one phase at a time, in order; Phase 1 must land before any surface phase.

## Context

You want a soft blur on the notch's motion, on every page and section, without touching a single animation. The blur only reads the values the animations already write: N.Page, N.FrameOpen, N.AskOv/PalOv/PermOv, N.Act, N.Pill, N.Claude, each StaggerGroup block, and the CompSpring sets. It exists only while something moves. It has to look high quality and cost nothing at rest.

### Decisions you made
- **Default:** "Blur effects" is **on, Standard**. It turns itself off whenever `ClaudeMotion.Plain` is true (performance mode, Windows animations off, Reduced feel).
- **Old blurs:** the permission card's `ClearBlur` also obeys the new toggle, with its look unchanged. The lyric blurs stay untouched.
- **Page slides:** position only, a pure ExpressionAnimation on `N.Page`. On a jump across several pages the blur dips briefly at each page it passes.
- **Item blurs** (tiles, history rows, screenshot drop, chat bubbles): included, from a pool of at most 4 pre-built layers. A fifth item moving at the same time stays sharp.

### What the code already gives us (no motion file changes needed)
- `CompSpring.Changed` fires on every retarget, snap and impulse. `spring.Model.RemainingDuration` says when the spring will settle, including any start delay (`Animation/CompSpring.cs:37`, `SpringModel.cs:43`). Together they give one timer per retarget. Nothing ticks per frame.
- `StaggerGroup.Played(bool)` already exists (`Motions.cs:197`). Each block's visual Opacity is exactly `Clamp(v,0,1)`. An expression can read a visual's animated `Opacity`; `NotchWindow.Clock.cs:55-81` already does this. So a blur can follow any block or item without reaching into its property set.
- `ContentRoot` carries the live notch body clip (`NotchWindow.xaml.cs:310`). Every layer inside it is already cut to the notch shape, shoulders included.
- Lessons already learned in this repo:
  - `ClaudeAgentTag.cs:205`: building a backdrop brush during an open cost a frame. So compile the factory once, warm it, and only toggle `IsVisible`.
  - `ClearBlur`'s `Soft` border fades the edge to transparent black. On the see-through window that shows as a dark or see-through rim.

None of these are touched: `Theme/Motion.cs`, `Views/ClaudeMotion.cs`, `Views/PhoneMotion.cs`, `Views/Mascot/MascotMotion.cs`, `Animation/CompSpring.cs`, `Animation/SpringModel.cs`, `Animation/Motions.cs` (StaggerGroup/Motions) and `Animation/Anim.cs`. No hook needs adding: the read-only hooks the plan needs already exist.

---

## The three techniques, and which one each place uses

| Technique | Cost | When it's right |
|---|---|---|
| **A. Backdrop blur sprite.** `GaussianBlurEffect` over `CreateBackdropBrush`, animatable `Blur.BlurAmount`, as in ClearBlur / SignInCodeView | One GPU blur pass over the sprite's area, only while visible | A whole surface moves together: pages, entrance, overlays, popovers, pills, single items |
| **B. Text-mask soft copy.** `DropShadow` with `TextBlock.GetAlphaMask()`, crossfaded against the sharp text, as in LyricWordView `EnsureSoft` | Tiny: a shadow per text run, no backdrop sampling | Only text moves, over a surface that must stay sharp. Track-change title lines, Claude strip line swap |
| **C. Blur baked once with Win2D**, as in GlowTextures | Zero per frame: an opacity crossfade of a texture | Static images that move: album art on track change, Next Song art |

**Rules every layer follows:**
- **Surface layers use `BorderMode.Hard`.** They never fade their edge to transparent black, so there's no rim on the see-through window. Item layers use `Soft`, but only when padded inside an opaque fill.
- **`EffectOptimization.Speed` everywhere.** It downsamples, which is invisible at these radii. The sprite's opacity ramps in over the first 0.75 DIP of blur, so the tiny downsample shift at radius ≈0 never shows.
- **Hard radius cap of 12 DIP** (Strong). Each layer is sized to just its area and clipped: inherited body clip, plus its own rect or rounded-rect `CompositionGeometricClip`.
- **Every driver is exactly 0 at both rest positions.** That way the layer can't hold a stale blur, and text is sharp the moment motion ends.

**Driver shapes** (strings built in one place, `MotionBlur.Expr`):
- **Appear** (0 = hidden, 1 = shown): `term = 1 - Clamp(x, 0, 1)`. Blurred while arriving, sharp when there, blurring as it leaves. Overshoot past 1 clamps to sharp.
- **Between** (moving between two shown states, x from 0 to 1): `term = Clamp(4 * x * (1 - x), 0, 1)`. Peaks mid-move.
- **Page**: `term = Clamp(2 * Abs(N.Page - Floor(N.Page + 0.5)), 0, 1)`
- **Final:** `BlurAmount = Min(Cap, MB.K * R * term)`, sprite `Opacity = Clamp(BlurAmount / 0.75, 0, 1)`. `MB.K` is one global scalar (strength factor, or 0 when off), so the toggle and strength apply live without rebuilding anything.

---

## Inventory: every animation and what it gets

R = max radius at Standard, in DIP (Subtle ×0.6, Strong ×1.4, cap 12). "On/off" = when the layer is shown and hidden.

### Open / close and the expanded frame
| Animation (where) | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| Shell morph W/H/R (`NotchShape` baked paths) | No | Shape outline. Blurring it would soften the notch edge. | – | – |
| Expanded content entrance and exit (`ExpandedFrame.Stagger`, `MusicPage.RegisterEntrance`, page `StaggerBlocks`) | Yes | A · **PagerBlur** over the pager + footer rows only (header excluded). Appear on the *average Opacity of the current page's non-held block visuals*. | 8 | On: `Stagger.Played` / H spring `Changed`. Off: H `RemainingDuration` + stagger tail (`SpringModel(StaggerIn).SettleDuration()` + last block delay, read-only maths) |
| Shared clock, battery and usage rings (`NotchWindow.Clock.cs`, `Expanded.cs AddMatched`) | **No, stay sharp** | Header row is outside every layer | – | – |
| Header icons drop-in (`IconsEntrance`), date | No | Small icons in the header; excluded with it | – | – |
| Album art entrance (order 1 block) | Yes, via PagerBlur | Covered by the entrance layer | – | – |
| Page slides (`N.Page`, strip translation) | Yes | A · **the same PagerBlur sprite**, Page term. Driver = `Max(entrance, page)`. | 6 | On: Page spring `Changed`. Off: its `RemainingDuration` |
| Page navigator (dots ⇄ icons, jelly pill) | No | Tiny shape visuals; blur only smears them and costs a pass | – | – |
| Ask / Palette overlays (`AskOv`, `PalOv`, slide 56 + fade; as pages they ride `N.Page`) | Yes | A · **OverlayBlur** on a new non-moving `BlurHost` element above `_paletteLayer` and below `_permLayer`. Between on AskOv/PalOv; Page term when `AskIdx`/`PalIdx` ≥ 0. Content's fade-out is covered by the same sprite. | 8 | AskOv / PalOv / Page `Changed` |
| `FrameOpen` (overlays fading on close) | Yes, via OverlayBlur | Appear on FrameOpen while an overlay is up | 8 | FrameOpen `Changed` |
| Claude permission card (`PermOv` + `ClearBlur` 6 DIP / 220 ms) | Existing only | **Keep ClearBlur unchanged.** Gate it with `MotionBlur.Enabled` (your answer). PermOv is not added to OverlayBlur, so nothing blurs twice. | 6 (existing) | Existing scoped batch |
| Card prompt switch (`_rootO/_rootX`), question view swap (`_bodyO/_bodyX` ±12), button wake | No | Short 6–12 DIP nudges of text you're about to read. Blur would delay reading. | – | – |
| ClaudeDiffView | No | Static | – | – |

### Header pop-ups and popovers
| Animation | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| HeaderPopup card (`o`, slide 56, fade) | Yes | A · child of the card, rounded clip. Appear on `p.o`. | 6 | `_open.Changed` |
| HeaderPopup panel swaps (`k{n}`, slide 14) | Yes | Same sprite, `Max` of Between over the `k{n}` terms | 4 | `k{n}.Changed` |
| HeaderPopup SoftShadow | No | Already a baked blur | – | – |
| Wi-Fi / Bluetooth popover card (scale 0.6→1 from the tile, fade) | Yes | A · child of the card (scales with it), rounded clip. Appear on `v`. | 6 | `_open.Changed` |
| Popover rows (PopRow 6 DIP rise, stagger), dim backdrop | No | Rows land inside the card while it's still blurred. 6 DIP is too small to need it. | – | – |
| Notifications / Quick Actions as pages | Via PagerBlur | – | – | – |

### Pills and the closed notch
| Animation | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| Activity pill reveal / hide (`N.Act`, scale 0.9→1) | Yes | A · child of `ActivityLayer`. Size from `Vector2(N.W, N.H)` by expression, Hard border. Appear on N.Act. | 5 | `_activityContent.Changed` |
| ActivityPillView kind swap (blocks fade out, 90 ms, re-enter) | Yes | Same sprite: Appear on the *average Opacity of its 3 block visuals* | 5 | Its block springs `Changed` |
| ActivityPillView icon micro-motion (shackle, rays, A/a, bolt) | No | Tiny glyph physics. Blur reads as a rendering fault. | – | – |
| NextSongView art and text; SignInCodeView; PhoneMessageView; ConnectPromptView | Yes, via the pill sprite | Plus **C**: Next Song art crossfades with a baked soft-art copy, Appear on `_artIn` | – / 6 (baked) | Pill springs |
| SignInCode digit mask (fixed 9 DIP, privacy) | Untouched | Not motion | – | – |
| Notification pill (`N.Pill`) | Yes | A · child of `PillLayer`, same as the activity pill. Appear on N.Pill. | 5 | Pill spring `Changed` |
| Collapsed content returning (`N.Collapsed`) | Yes (light) | A · child of `CollapsedLayer`, sized 32 px tall. Appear on N.Collapsed. | 3 | Collapsed `Changed` |
| Closed lyric line (`CollapsedLyricView` Bm) | **Leave alone** | Already blurs to sharp | – | – |
| Claude strip show / leave (`N.Claude`, scale 0.94→1) | Yes | A · child of the strip host, 384×32. Appear on N.Claude. | 3 | `_claudeShow.Changed` |
| Claude strip stage-line swap (`MarqueeText` o/y, rise 8) | Yes | **B** · soft copy per canvas TextBlock. Appear on that canvas's `o`. | 2.5 | o `Changed` |
| Marquee scroll loop, strip fill / tick / spark / burst | No | Continuous loops would keep a layer alive forever; tiny shapes | – | – |
| Visualiser bars / wave | **No** | Must stay crisp and lively; runs constantly | – | – |
| Minimal mode (150×6 bar) | No | No content | – | – |

### Media page
| Animation | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| Track change slide (`_controlSet.t`: title, artist and source slide 18 DIP; art slides 10 + pop) | Yes | **B** for title, artist and source: Appear on `t`. **C** for the art: a new `GlowTextures.SoftArt(art)` bake (plain light blur, no grade or fade, cached per track next to `BlurredArt`) crossfaded over the art, Appear on `t`. No backdrop at all. | text 1+0.16·fontSize (the lyrics' own formula); art 6 baked | `t.Changed` |
| Play/pause morph, next/prev nudge, heart | No | Small glyph motion | – | – |
| Lyrics layout morph (`_morph` px/py/ps, FLIP from 1 to 0; panel `_panelShow`) | Yes | A · **MusicBlur**, one sprite over the music page. Between on `Max(px, py)` (values go 1→0, so 4x(1−x) peaks mid-path). | 5 | px/py `Changed` |
| Lyric lines' own Bm blur, current line sharp | **Leave alone** | Existing | – | – |
| Spotify panel / playlist / queue (`_sp`: o, pn, l, q, d0–d2) | Yes | Same MusicBlur sprite: `Max` of Between(l), Between(q), Between(pn), Appear(o) | 5 | `_sp` springs `Changed` |
| Album glow (baked blur, drift, breath) | **No** | Already blurred | – | – |

### Clipboard, Shelf, Screenshots
| Animation | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| Clip / shelf tile appear (`PopIn`) and leave (`Leave`) | Yes | A · **pooled item layer** as the tile's child, rounded clip, Soft + pad. Appear on the tile visual's Opacity. | 5 | PopIn's returned spring `Changed`. Leave: `SpringModel(FadeOut).SettleDuration()` |
| Tile hover zoom / lift, neighbour nudge, drop-zone ants, send strip hover | No | Hover feedback must stay crisp; the ants loop forever | – | – |
| Hover preview card pop (`s`, 0.6→1) | Yes | A · pooled item layer on the card. Appear on `s`. **Not** during cursor follow (x/y). | 5 | `s.Changed` |
| Screenshot drop (`d`, underdamped, 26 DIP) and delete dip | Yes | A · pooled item layer on the preview. Appear on `d`. | 5 | `d.Changed` |
| Screenshot action buttons (10 DIP slide, stagger), thumbs, toast | No | Small, short; text labels | – | – |

### Usage, Focus, Notifications, Palette, Ask
| Animation | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| Usage state crossfade (3 faders, StateFade) | Yes | A · one sprite over `_body`: `Max` of Between over the three faders' Opacity | 6 | Fader springs `Changed` |
| Focus digits / label (CrossfadeText every second), phase cue dip | **No** | Ticks every second, so a layer would never sleep. The countdown must stay readable. | – | – |
| History row leave (Clear all cascade, × dismiss), Undo enter | Yes | A · pooled item layer per row in flight (max 4; extra rows stay sharp). Between on the row's Opacity, so it peaks mid-fade. | 5 | Row `o.Changed` |
| History swipe drag | **No** | Follows the finger; must stay readable. A fling commit after release uses the leave layer. | – | – |
| Sweep band, empty-state bell wobble, Undo pill | No | Decorative / tiny | – | – |
| Command palette rows (fade + 6 DIP, every keystroke), highlight glide, glow | **No** | Would retrigger on every keystroke. Costly while typing, and the results must be readable. | – | – |
| Ask idle ⇄ conversation crossfade | Yes | A · one sprite over the Ask page body. Between on the two panels' Opacity. | 6 | Panel springs `Changed` |
| Ask turn pop (question card, answer +60 ms, `PopIn`) | Yes | A · pooled item layer on the question card and answer block. Appear on their Opacity. | 4 | PopIn springs `Changed` |
| Streamed answer text fade, Thinking pulse | No | Text being read; a loop | – | – |

### Claude page and mascots
| Animation | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| Page entrance (stagger blocks + `PlayEntrance` rows) | Yes, via PagerBlur | Same 8 DIP family as ClearBlur's 6; same Appear shape | 8 | As the entrance |
| **Agents panel / mascot sprites** | **Never** | PagerBlur's clip excludes the agents band whenever the Claude page is the current page, or the source or target of a slide. Pages slide sideways, so a horizontal band exclusion holds on every frame. Downside: the other page's bottom band stays sharp during that one slide. | – | – |
| Tabs glide pill, task / agent row enter / leave, strike-through, status glyph, lane, ring trims | No | Small 4–8 DIP moves of labels; glyph art | – | – |

### Phone page
| Animation | Blur? | Technique · driver | R | On / off |
|---|---|---|---|---|
| Chat bubble entrance (`v` Arrive, dx ±22, dy 10, scale 0.92; burst 50 ms apart) | Yes | A · pooled item layer on the bubble body, rounded clip. Appear on `v`. Max 4 at once. | 5 | `v.Changed` (PlayEntrance) |
| Bubble leave (`PlayLeave`) | Yes | Same, Appear while it fades | 5 | Its returned duration |
| Row glide into place, corner crossfade, action row, typing dots, new-message pill | No | Small, or loops | – | – |
| ChatFileView picture fade-in (260 ms keyframe) | Yes | A · pooled item layer, Appear on the picture visual's Opacity | 5 | Its known 260 ms × `PhoneMotion.Ms` |
| Phone message pill | Via the activity pill sprite | – | – | – |

### Never blurred, and why
- Visualiser: must stay crisp, runs constantly.
- Album glow, HeaderPopup / Popover / notch SoftShadows, tag blur, halo: already blurred.
- Mascot sprites: pixel art.
- Shared header elements (clock, battery, usage rings): matched elements must stay sharp.
- Text you read at rest: Focus digits, Usage numbers, palette results while typing, streamed Ask text, swipe-dragged rows, permission card text after its entrance. All of them are sharp at rest by construction.
- Navigator, glyph micro-motion, glide pills, marquee scroll: tiny, or looping.

---

## Shared pieces (Phase 1)

**New `Animation/MotionBlur.cs`.** Engine only, no numbers.
- `MotionBlur.Enabled => Settings.MotionBlur && !ClaudeMotion.Plain` (reads `Plain`, doesn't change it). `Refresh()` is called from theme change, performance change (`App.xaml.cs:250`) and `Anim.RefreshSystemSetting` callers (`NotchWindow.xaml.cs:233`). It sets `Props.K` (factor, or 0) and hides every live layer at once when off.
- `Props`: one global `CompositionPropertySet "MB"` with `K`.
- `Factory(Compositor, hard)`: two cached `CompositionEffectFactory`s (Hard and Soft) with `Name="Blur"`, `Speed`, animatable `"Blur.BlurAmount"`. `Warm(c)` at startup when enabled, like `ClaudeAgentTag.Warm`.
- `BlurLayer`: one sprite plus brush plus its own backdrop brush, built once on first `Arm`.
  - `Attach(ContainerVisual host)`, `Size` / `SizeExpr`, `Clip(Rect | rounded)`, `Exclude(bandTop, bandHeight)` (a rect clip of the remaining area).
  - `Drive(string termExpr, R, refs…)` binds `Blur.BlurAmount` and Opacity once.
  - `Arm(seconds)`: shows the sprite and (re)starts **one** `DispatcherQueueTimer` for `seconds + Slack`. On tick it sets `IsVisible = false`.
  - `Follow(CompSpring s)`: subscribes to `s.Changed`, then `Arm(s.Model.RemainingDuration)`.
  - No-ops when `!Enabled`.
- `BlurPool`: 4 pre-built item layers (Soft, padded, rounded clip).
  - `Rent(element, termExpr, R, seconds)` reparents a free sprite as the element's child visual (without replacing an existing child visual; it inserts into a container, fixing ClearBlur's caveat), drives it, and returns it to the pool on timer.
  - When all 4 are busy it returns null and the item stays sharp.
- `Expr.Appear(x)`, `Expr.Between(x)`, `Expr.Page()`, `Expr.AvgOpacity(n)`: one place for the formulas.

**New `Views/BlurTuning.cs`.** Every blur number: each surface's R, `Cap = 12`, strength factors (Subtle 0.6, Standard 1, Strong 1.4), `Slack = 0.05 s`, opacity ramp 0.75 DIP, item pad 6 DIP, pool size 4.

**Settings** (`Services/CustomSettings.cs`):
- New properties: `MotionBlur = true` and `MotionBlurStrength = "standard"`, with Sanitize lines (`Pick` subtle|standard|strong).
- `ThemeService.ApplyDiff` adds a diff line on the same Part as `MotionFeel`. `NotchWindow.ApplyTheme` then calls `MotionBlur.Refresh()`.

**UI** (`Views/CustomisationTabView.cs` `BuildMotion`): `Toggle("Blur effects", "Soft blur while things move. Off in performance mode.")` and `Choice("Blur strength", … subtle/standard/strong)`. The strength choice is disabled while the toggle is off. Both apply live.

**Permission card** (`ClaudePermissionCard.cs:804`): `if (ClaudeMotion.Rich && MotionBlur.Enabled)`. Its effect factory is reused from the cache, so the look is unchanged.

**Dev flags** (`App.xaml.cs`; `Program.cs` for the selftest). Dev builds share the real `settings.json`, so A/B tests never write settings:
- `--blur off|subtle|standard|strong`: session override, not saved.
- `--blur-debug`: tints each live layer faintly red and writes `show/hide <layer> <ms>` lines to `logs/blur.log`.
- `--blur-selftest`: headless, exit 1 on failure. Checks the gate matrix (toggle × LowPower × Anim off × reduced), the strength and cap maths, and that each term is exactly 0 at both ends (sampling the formulas in C#).

No `.xaml` files are edited (every element is code-built), which avoids the dev-build "XAML parsing failed" problem.

---

## Phases (each one builds and is tested on its own)

Each phase ends with these checks:
- `git diff --exit-code main -- <the 8 protected files>` is empty.
- `scripts/blur-motion-guard.ps1` (Phase 0) passes.
- `--blur-selftest` passes.
- One slow-motion look and one perf A/B (Testing section).

### Phase 0: baseline and guards
- Copy this plan to `docs/BLUR-PLAN.md`.
- Add `scripts/blur-motion-guard.ps1`. It hashes the 8 protected files against a recorded baseline, and scans the branch diff for any added or removed line with `SetTarget(`, `.Snap(`, `Impulse(`, `Motion.`, `ClaudeMotion.`, `PhoneMotion.` presets, or a `StartAnimation(` whose target isn't a blur sprite or brush. Matches fail the check; reads are whitelisted by comment tag `// blur:read`.
- Add `scripts/blur-perf.ps1` (Testing section).
- Record baseline perf numbers with the current build.

### Phase 1: shared helper, settings, toggle
- **Files:** new `Animation/MotionBlur.cs` and `Views/BlurTuning.cs`; edits to `CustomSettings.cs`, `ThemeService.cs`, `NotchWindow.Theme.cs`, `App.xaml.cs` (Refresh hooks, flags, Warm), `Program.cs` (selftest), `CustomisationTabView.cs` and `ClaudePermissionCard.cs` (gate).
- **Test:** `--blur-selftest`. Toggle and strength flip live in Settings ▸ Customisation ▸ Motion. With the toggle off, `--open claude --claude-demo prompts` shows no card blur. Toggle on, it shows the old look.

### Phase 2: PagerBlur, page slides
- **Files:** `ExpandedFrame.cs`. A `BlurLayer` as `_viewport`'s child visual, sized to the viewport (rect clip same as `_viewportClip`'s visible part), Hard border. Page term. `Follow(page spring)`; NotchWindow passes the page CompSpring into the frame read-only.
- **Claude band:** `ClaudePage` exposes the agents panel's top and height (read-only, from existing measurement). The frame calls `Exclude` when the Claude page is the current page, or the source or target of a slide.
- **Test:** `--anim-slow 0.25 --blur-debug`, wheel across pages, `--nav-spam`, `--open claude --claude-demo mascots` then slide (sprites never blurred). `blur.log` shows exactly one show and one hide per slide.

### Phase 3: open / close entrance
- **Files:** `ExpandedFrame.cs` (same sprite, entrance term `Max`'d in, average Opacity of the current page's non-held blocks; ExpandedFrame records the elements it passes to `Stagger.Add`), `MusicPage.cs` (exposes its RegisterEntrance block list read-only), `NotchWindow.xaml.cs` (Follow H spring; Played tail).
- **Test:** `--anim-slow 0.25 --open 0`, `--toggle` / `--cycle` repeatedly. Header clock and rings must stay sharp every frame; capture with Win+Shift+S at 0.1 speed. Also `--open claude --claude-demo page`.

### Phases 2 and 3: as built (2026-12-10)
- **Built and checked on screen (2026-12-11):** selftest (85 checks) and motion guard pass. Captured frames at
  `--anim-slow 0.5 --blur-debug --full-power` with `--cycle` and `--toggle` show slides blurred mid-way and sharp at rest,
  the entrance blurred while arriving and leaving, the header (clock, rings, date, icons) and the page dots sharp on
  every frame, and the Agents panel's hole sliding with the Claude page (mascots sharp). `blur.log`: every show has its
  hide, ~50–60 ms after the spring's remaining time. **Perf A/B still to do.**
- **Changed from the "Shared pieces" rule "Speed everywhere":** with `Speed`, the end of each slide (a blur of a few
  DIPs at full sprite opacity) showed a doubled copy of text shifted a few pixels, because Speed pre-scales even at
  small radii. Blur layers now use `EffectOptimization.Balanced`, which pre-scales only at larger radii; the ghosting is
  gone. `MotionBlur.Factory(c, hard, speed)` caches both. The permission card's ClearBlur passes `speed: true`, so it
  keeps its original look. The perf A/B should confirm Balanced costs nothing noticeable.
- Dev flag `--full-power` keeps performance mode off for one run (Energy Saver on battery otherwise turns the blur off
  mid-test, as it should).
- `ExpandedFrame` "Motion blur" section: layer **pager** (child visual of `_viewport`; size by expression = viewport +
  PageBleed each side, down to where the footer starts) with term `Max(Appear(avg block Opacity of the current page),
  Page × Page/Entrance)` at R = Entrance; layer **footer** (child visual of `_footer`, entrance only, so the navigator
  stays sharp during slides). Pager follows the page spring only while the notch is open (`BindBlur`, gated by
  `SetOverlaysOpen`); both arm on `Stagger.Played` for the tail `BlurTiming.ShowTail` / `HideTail` computes from the
  same orders, delays and presets as `StaggerGroup` (read-only).
- **Deviation 1, mascots:** the Agents panel is a column, not a band, so instead of `Exclude` the pager's clip is a
  path with a hole at `ClaudePage.MascotBounds` (+ `BlurTuning.MascotHoleMargin`, down to the bottom), its Offset bound
  to `Vector2((Ci - N.Page) * N.Slot, 0)`. The hole slides with the Claude page; nothing else is left sharp (downside
  #8 is gone).
- **Deviation 2:** the footer has its own layer instead of sharing the pager sprite. No H-spring follow is needed: the
  entrance starts at `Stagger.Show` and its own timing decides when it ends. No block uses `hold:` today, so the
  average covers every block of the page. `MusicPage.EntranceBlocks` lists `RegisterEntrance`'s blocks (keep in step).
- The "diff against main" check is wrong on this branch (the motion files changed on `claude-integration` before the
  blur work); the guard's recorded baseline (1e75eca) is the right reference, and they match it.

### Phase 4: Ask / Palette overlays and FrameOpen
- **Files:** `ExpandedFrame.cs` (new hit-test-free `BlurHost` Border above `_paletteLayer`; OverlayBlur driven by AskOv / PalOv / FrameOpen / Page-when-idx≥0).
- **Test:** `--anim-slow 0.25 --palette`, `--ask-demo`, the header Ask icon, Ask and Palette as pages.

### Phase 5: HeaderPopup and popovers
- **Files:** `HeaderPopup.cs` (card layer: Appear(o) plus panel Between), `Popover.cs` (card layer: Appear(v)).
- **Test:** `--anim-slow 0.25 --header notifications`, `--header quick`, open Wi-Fi and Bluetooth, swap panels. `--perf-popovers` A/B.

### Phase 6: activity, notification and collapsed pills
- **Files:** `NotchWindow.Activity.cs` (pill sprite on ActivityLayer, size from N.W/N.H), `ActivityPillView.cs` (exposes its 3 block visuals and springs read-only for kind swaps), `NotchWindow.xaml.cs` (PillLayer and CollapsedLayer sprites), `GlowTextures.cs` (`SoftArt` bake), `NextSongView.cs` (art crossfade).
- **Test:** `--anim-slow 0.25 --activity-demo` (each kind), `--charge-demo`, `--phone-demo` (message pill). Check no rim at the pill edge over a white desktop.

### Phase 7: Claude strip
- **Files:** `NotchWindow.Claude.cs` (strip sprite, Appear(N.Claude)), `MarqueeText.cs` (B soft copy per canvas, Appear(o)).
- **Test:** `--anim-slow 0.25 --claude-demo run`, `--claude-demo stress` (rapid swaps: no stuck blur, `blur.log` balanced). Closed lyric unchanged, checked with music playing.

### Phase 8: media page
- **Files:**
  - `MusicPage.cs`: B soft copies for title, artist and source on `t`; C SoftArt crossfade on `t`; MusicBlur sprite for the lyrics morph.
  - `MusicPage.Spotify.cs`: Spotify terms into MusicBlur.
  - `GlowTextures.cs`: reuse SoftArt.
- **Test:** `--anim-slow 0.25 --open 0` while playing; skip tracks; toggle lyrics; `--spotify-panel` playlist and queue. Perf A/B with lyrics on (the busiest case).

### Phase 9: Clipboard, Shelf, Screenshots
- **Files:** `ClipboardShelfPage.cs` (pool on PopIn/Leave), `PreviewCard.cs` (pool on `s` only), `ScreenshotPage.cs` (pool on `d`).
- **Test:** `--anim-slow 0.25 --open clipboard`, copy several items fast (the 5th stays sharp), hover preview, take a screenshot (Win+Shift+S).

### Phase 10: Usage, Notifications, Ask turns
- **Files:** `UsagePage.cs` (body sprite, Between on faders), `HistoryPanel.cs` (pool on row leave/enter; none while dragging), `AskPage.cs` (body sprite for the panel crossfade; pool for turn pops).
- **Test:** `--anim-slow 0.25 --usage-demo`, `--open notifications` with Clear all / Undo / × / swipe, `--ask-demo`.

### Phase 11: Phone page
- **Files:** `ChatBubbleView.cs` (pool on `v` in PlayEntrance / PlayLeave), `ChatFileView.cs` (pool on the picture fade).
- **Test:** `--anim-slow 0.25 --open phone --phone-demo burst` (cap 4), `notchlink-test.ps1 -Burst 8`.

### Phase 12: final pass
- Full perf A/B on every busy case, plus performance mode.
- Update `CLAUDE.md` with a short "Motion blur" section (files, flags, rules).

---

## Testing and verification

**Frame by frame.** `DynamicNotch.exe --anim-slow 0.25 --blur-debug` plus each phase's flags: `--open <page>`, `--claude-demo page|mascots|stress|prompts`, `--phone-demo burst|typing`, `--activity-demo`, `--palette`, `--ask-demo`, `--header …`, `--mascot-lab openclose` (sprites stay pixel-identical). The red debug tint shows each layer's extent and clip. `logs/blur.log` proves every layer is hidden after its spring settles: every `show` is paired with a `hide` within RemainingDuration + 50 ms.

**Mascot pixels.** `--mascot-dump` + `scripts/mascot-compare.ps1` must still match. The engine isn't touched, and this confirms it.

**Performance** (`scripts/blur-perf.ps1`). PerfOverlay counts UI-thread frames only, and blur cost lives on the compositor and GPU, so measure both. For each scenario the script runs `--blur off`, then `--blur strong`, and collects:
- PerfLog frame gaps (`--perf-all` → `%LocalAppData%\DynamicNotch\perf.log`: mean, p95, max, count over 25 ms).
- `typeperf "\GPU Engine(pid_<pid>*engtype_3D)\Utilization Percentage"` and the same counter for `dwm`, every 0.5 s. Built into Windows; nothing to download.

Scenarios:
- music playing with lyrics, open/close ×20 (`--cycle`)
- page slides (`--nav-spam`)
- palette typing (`--palette` + scripted keys)
- `--claude-demo stress`
- `--phone-demo burst`

**Pass criteria:**
- p95 gap not worse by more than 1 ms.
- No new gap over 34 ms.
- GPU 3D during motion reported. At rest, the GPU delta is about 0 (layers hidden).
- **Performance mode** (Settings ▸ Performance low, or `--blur strong` with LowPower): `blur.log` is empty and no sprites are created.

**Motion untouched.**
- `git diff --exit-code main -- src/DynamicNotch.WinUI/Theme/Motion.cs src/DynamicNotch.WinUI/Views/ClaudeMotion.cs src/DynamicNotch.WinUI/Views/PhoneMotion.cs src/DynamicNotch.WinUI/Views/Mascot/MascotMotion.cs src/DynamicNotch.WinUI/Animation/CompSpring.cs src/DynamicNotch.WinUI/Animation/SpringModel.cs src/DynamicNotch.WinUI/Animation/Motions.cs src/DynamicNotch.WinUI/Animation/Anim.cs` prints nothing.
- `blur-motion-guard.ps1` passes.
- `--claude-hooks-selftest` still passes.

---

## Where blur could cost frame rate or look bad (and what I recommend)

1. **Music page (glow + lyrics + backdrop):** the backdrop forces what's under it into a texture each frame while visible. *Recommendation:*
   - Track change uses B + C, so no backdrop there.
   - The lyrics morph uses one Speed sprite sized to the page.
   - If the A/B shows p95 more than 1 ms worse, drop the lyrics-morph blur first; its lines already have their own blur.
2. **Soft border on the see-through window:** dark or see-through rim. *Recommendation:* Hard for every surface layer; Soft only for padded item layers on opaque fills.
3. **Building backdrop brushes mid-animation:** a dropped first frame. *Recommendation:* build once, warm the factory at startup, pool item layers, and only toggle visibility.
4. **Small radius with `Speed`:** a faint shift. *Recommendation:* fade the sprite in over the first 0.75 DIP.
5. **Overshooting springs** (PermOv, Pop, ShotDrop): the driver could go odd past 1. *Recommendation:* every term clamps to [0, 1].
6. **Constant triggers** (palette typing, Focus ticks, marquee scroll, visualiser): a layer that never sleeps. *Recommendation:* no blur there (listed above).
7. **Multi-page jumps:** brief dips at each passing page (your choice). Acceptable at slide speed.
8. **Claude band exclusion:** during a slide to or from Claude, the other page's bottom band stays sharp. *Recommendation:* accept it. The sprites must never blur.
9. **Backdrop inside fading parents** (pills): proven by ClearBlur inside the fading PermOv layer, but checked on each pill in Phase 6.
10. **Bursts:** at most 4 item layers at once; extra items appear sharp rather than cost frames.
