# Blur effects that follow the notch's animations (plan)

> Approved 2026-12-10. Build one phase at a time, in order; Phase 1 must land before any surface phase.

## Context

You want a soft blur on the notch's motion, on every page and section, without touching a single animation. The blur only reads the values the animations already write: N.Page, N.FrameOpen, N.AskOv/PalOv/PermOv, N.Act, N.Pill, N.Claude, each StaggerGroup block, and the CompSpring sets. It exists only while something moves. It has to look high quality and cost nothing at rest.

### Decisions you made
- **Default:** "Blur effects" is **on, Standard**. It turns itself off whenever `ClaudeMotion.Plain` is true (performance mode, Windows animations off, Reduced feel).
- **Old blurs:** the permission card's `ClearBlur` also obeys the new toggle, with its look unchanged. The lyric blurs stay untouched.
- **Page slides:** position only, a pure ExpressionAnimation on `N.Page`, iOS-style since 2026-12-11: subtle, and shown only through the fast part of the slide (see Phases 2 and 3).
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
| **B. Text-mask soft copy.** `DropShadow` with `TextBlock.GetAlphaMask()`, crossfaded against the sharp text, as in LyricWordView `EnsureSoft` | Tiny: a shadow per text run, no backdrop sampling | Only text moves, over a surface that must stay sharp. Track-change title lines |
| **C. Blur baked once with Win2D**, as in GlowTextures | Zero per frame: an opacity crossfade of a texture | Static images that move: album art on track change |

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
| NextSongView art and text; SignInCodeView; PhoneMessageView; ConnectPromptView | Yes, via the pill sprite | Covered by the pill sprite | – | Pill springs |
| SignInCode digit mask (fixed 9 DIP, privacy) | Untouched | Not motion | – | – |
| Notification pill (`N.Pill`) | Yes | A · child of `PillLayer`, same as the activity pill. Appear on N.Pill. | 5 | Pill spring `Changed` |
| Closed lyric line (`CollapsedLyricView` Bm) | **Leave alone** | Already blurs to sharp | – | – |
| Claude strip show / leave (`N.Claude`, scale 0.94→1) | Yes | A · child of the strip host, 384×32. Appear on N.Claude. | 3 | `_claudeShow.Changed` |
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
| Phone message pill | Via the activity pill sprite | – | – | – |

### Never blurred, and why
- Visualiser: must stay crisp, runs constantly.
- Album glow, HeaderPopup / Popover / notch SoftShadows, tag blur, halo: already blurred.
- Mascot sprites: pixel art.
- Shared header elements (clock, battery, usage rings): matched elements must stay sharp.
- Text you read at rest: Focus digits, Usage numbers, palette results while typing, streamed Ask text, swipe-dragged rows, permission card text after its entrance. All of them are sharp at rest by construction.
- Navigator, glyph micro-motion, glide pills, marquee scroll: tiny, or looping.
- Cut to keep it simple: the Claude strip's MarqueeText soft copy (stage-line swap), the collapsed-content blur (`N.Collapsed`), the Next Song SoftArt crossfade, the ChatFileView picture fade.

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

## Phases (each one builds and is checked on its own)

**Claude's checks, every phase:** the Debug build, `--blur-selftest` and `scripts/blur-motion-guard.ps1` (the 8
protected files match the recorded baseline 1e75eca; a diff against `main` is wrong on this branch). Claude takes no
screenshots, captures no frames and runs no perf scripts. Each phase ends with the commands for you to watch it in
slow motion. Close your notch first (single instance). In PowerShell, from the repo root:

```powershell
$exe = ".\src\DynamicNotch.WinUI\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\DynamicNotch.exe"
$slow = '--anim-slow','0.25','--blur-debug','--full-power','--keep-visible'
```

The red tint shows each live layer. `%LocalAppData%\DynamicNotch\logs\blur.log` pairs every `show` with a `hide`.

### Phase 0: baseline and guards (built)
`scripts/blur-motion-guard.ps1`, `scripts/blur-perf.ps1`, baseline numbers in `docs/blur-perf-baseline.txt`.

### Phase 1: shared helper, settings, toggle (built)
`Animation/MotionBlur.cs`, `Views/BlurTuning.cs`, settings `MotionBlur` / `MotionBlurStrength` (Customisation ▸
Motion), dev flags, the permission card's ClearBlur gated by the toggle.

### Phases 2 and 3: page slides and open / close entrance (built; slides reworked 2026-12-11)
- Layer **pager** over the viewport (Page term and the current page's entrance) and layer **footer** (entrance only, so
  the navigator stays sharp during slides). Header, page dots and mascots stay sharp. Checked on screen 2026-12-11.
- **Page slides, iOS-style** (2026-12-11). On this laptop's Iris Xe at 60 Hz, a full-viewport backdrop on every frame
  of a slide dropped frames visibly. Now:
  - The peak is subtler: `BlurTuning.Page` = 4 DIP at Standard (was 6).
  - The pager is up only while the slide's blur is at least `BlurTuning.SlideFloor` (1 DIP): `BlurTiming.Window`
    works that stretch out read-only from the page spring's trajectory, and `BlurLayer.ArmWindow` shows the layer for
    just that (by one timer if it starts later). `SetOpacityFloor` makes the sprite invisible at the floor and fade in
    above it, so it never pops. At Standard the layer is up 46–233 ms of a 700 ms slide; the slow end, where a dropped
    frame shows most, has no backdrop at all.
  - Mascots: while a slide or entrance involves the Claude page, the pager stops above the Agents panel
    (`ClaudePage.MascotBounds`, a rectangle clip); other slides have no clip. It was first a path-clip hole that slid
    with the page, which cost a mask pass on every slide. Never put a path clip on a backdrop layer.
  - The overlay layer's slides next to Ask / the palette still follow the whole spring (rare).
- `Balanced`, not `Speed`: Speed doubled text at small radii. ClearBlur keeps Speed. (D2D's Speed and Balanced use the
  same pre-scaling thresholds, so Speed wouldn't be much cheaper.)
- `MusicPage.EntranceBlocks` must match `RegisterEntrance`.

### Phase A: overlays and pop-ups (old 4 + 5; code built 2026-12-11)
- **Overlay** (`ExpandedFrame`): layer on its own non-moving host between the palette and the permission layer.
  `BlurTerms.Overlay`: Between(AskOv / PalOv), the Page term next to Ask / the palette as pages, and Between(FrameOpen)
  while one is up (not Appear: the layer sits over the closed notch). The pager leaves slides next to them to it
  (`BlurTerms.PagerSlide`).
- **HeaderPopup card**: Appear(o) plus Between over the `k{n}` panel swaps. **Wi-Fi / Bluetooth popover cards**:
  Appear(v). Each layer rides on its card.
- `--perf-all` gained "Ask overlay" and "Palette overlay" traces.
- *Watch it:*
  ```powershell
  & $exe @slow --open 0 --palette                 # slides in; Esc slides it out
  & $exe @slow --ask-demo                         # Ask in, then close the notch with Ask up: the clock comes back sharp
  & $exe @slow --open 0 --header notifications    # then click the Quick actions icon (panel swap), click again to close
  & $exe @slow --open 0 --header quick            # then open Wi-Fi and Bluetooth
  & $exe @slow --open 0 --cycle                   # with Ask and Palette turned on as pages in Settings ▸ Layout
  & $exe --low-power --blur-debug --open 0 --palette   # performance mode: blur.log gets no show lines
  ```

### Phase B: pills and Claude strip (old 6 + 7; code built 2026-12-11)
1. **Activity pill** "pill" (`NotchWindow.Activity.cs`; `ActivityPillView.BlockSprings` / `BlockVisuals` read-only): a
   layer riding on ActivityLayer, sized to the layer (all the pill's content is inside it; the body around it is plain
   black), Hard border. `BlurTerms.Activity`: Appear(N.Act), Max'd with Appear(average of the blocks' Opacity) × `G.Blk`
   for kind swaps. `G.Blk` is 1 only while the three-block view is the one showing (Next song, sign-in code, pairing
   and phone message leave its blocks wherever they were). Armed for the longest of N.Act and the blocks; the block
   springs arm it only while the pill is up or coming.
2. **Notification pill** "notif" (`NotchWindow.xaml.cs`, PillLayer): Appear(N.Pill).
3. **Claude strip** "strip" (`NotchWindow.Claude.cs`): Appear(N.Claude), only while the closed content can show.
4. Removed the unused `BlurTuning.Collapsed` and `StripText`.
- *Watch it:*
  ```powershell
  & $exe @slow --activity-demo        # each kind; look for a rim at the pill edge over a white desktop
  & $exe @slow --charge-demo
  & $exe @slow --phone-demo           # message pill
  & $exe @slow --demo                 # notification pills
  & $exe @slow --claude-demo run
  & $exe @slow --claude-demo stress   # rapid swaps: nothing stays blurred
  ```
  With music playing, the closed lyric line looks the same as before.

### Phase C: media page (old 8; code built 2026-12-11)
1. **Track change** "track" (`MusicPage.cs`, `Views/TrackSoftCopy.cs`), no backdrop, `BlurTerms.Track` = Appear(`p.t`):
   - Technique B: each of title, artist and source sits in a `SoftTextLine` (a dim Border around the TextBlock plus a
     soft-copy host over the same cell; lays out like the bare text; `TitleLine` takes it as its `host`). The text's own
     Opacity already carries the slide's fade, so the dimmer does the crossfade (1 at rest and whenever MB.K = 0). The
     copy is the lyrics' recipe (alpha mask through a DropShadow) and follows the slide by expression
     (`MusicPage.TrackTextSlide` must match the text's Translation in `BuildControlMotion`).
   - Technique C: `GlowTextures.SoftArt(art, px)` (centre-cropped, 160 px, plain Gaussian, drawn straight into the
     surface, latest 3 kept) on the album glow's textures, as `_artImage`'s child visual (`SoftArtCopy`). It's baked
     when the sharp cover is set, so it never runs ahead of it.
   - `BlurCopies` (MotionBlur.cs) shows and hides them on `_trackIn`; it shares `BlurClock` with `BlurLayer`.
2. **Music layer** "music" (`MusicPage.cs`): one backdrop layer, the page's own child visual. `BlurTerms.Music` = Max of
   **Between** over the lyrics morph (`px`, `py`, `ps` each on their own: one axis waits out its delay at 1 while the
   other moves), the lyrics panel's `v`, and Spotify's `o, pn, l, q, d0–d2`. Never Appear: the layer covers content at
   rest. Its **area is set when a motion starts**: the player for the morph, the panel row (plus its 12 DIP drop) for
   the Spotify panel, the details column to the right edge for playlist / queue swaps (the art stays sharp). Overlapping
   motions get the union (`BlurArea.Union`).
3. Dev: `--track-demo` (replays the slide every 2.5 s, no media command). `--perf-all` gained "Track change (replay)",
   "Lyrics open" and "Lyrics close".
- *Watch it:*
  ```powershell
  & $exe @slow --open 0 --track-demo                      # text softens and sharpens, the cover crossfades; nothing else blurs
  & $exe @slow --open 0                                   # toggle lyrics: blurred mid-morph, sharp at rest
  & $exe @slow --open music --spotify-panel playlist:1    # panel row only on open; art sharp on swaps (never press play)
  & $exe --low-power --blur-debug --open 0 --track-demo   # performance mode: no show lines, the text never dims
  ```
- **Perf A/B #1** (you run it, notch closed): `.\scripts\blur-perf.ps1 -Exe $exe` with music and lyrics on. If p95 is
  more than 1 ms worse, drop the lyrics-morph blur first.

### Phase D: pooled item blurs, then the notes (old 9 + 10 + 11 + 12; code built 2026-12-11)
- Engine (MotionBlur.cs): `ItemBlur.Follow(element, spring, term, R, corner)` lends a `BlurPool` layer while the spring
  runs. A start delay (cascade, burst, the answer's 60 ms) is waited out by one timer first, so a layer is held only
  while its item moves. `ItemBlur.Appear` (PopIn: Appear on "e.Opacity") and `ItemBlur.Leave` (`Motions.Leave`
  returns no spring: its time is `BlurTiming.Settle(FadeOut, 1, 0)`). A lent layer follows its item's size
  (SizeChanged) and is refused for an item that isn't laid out. `BodyBlur.Over(body, …)` is a Hard layer as a page
  body's child visual. Terms: `BlurTerms.Item` (Appear), `Row` (Between), `Crossfade` (Max of Between).
1. **Clipboard / Shelf tiles** (`ClipboardShelfPage.cs`): pool on PopIn's spring and on Leave. The **hover preview**
   (`PreviewCard.cs`): pool on `_card`, Item(`p.s`) on `s.Changed` only (never x / y).
2. **Screenshot drop** (`ScreenshotPage.cs`): pool on `_preview`, Item(`p.d`) on `d.Changed` (drop and delete dip).
3. **Usage crossfade** (`UsagePage.cs`): "usage" layer over `_body`, Crossfade over the three states' Opacity, armed
   by the faders only while the page is visible.
4. **History rows** (`HistoryPanel.cs`): `HistoryRow.Blur()` after EnterFromTop / EnterFromRight / LeaveRight, Row on
   the row's Opacity (`o`, after its cascade delay). The drag only snaps, so a dragged row never blurs; a fling
   commit goes through LeaveRight.
5. **Ask** (`AskPage.cs`): "ask" layer over `_panels`, Crossfade(idle, conversation); the pool for the question card
   and the answer block's PopIn.
6. **Chat bubbles** (`ChatBubbleView.cs`): pool on `_body` after PlayEntrance's and PlayLeave's SetTarget (not in
   plain mode), Item on its Opacity, the bubble's largest corner.
7. **CLAUDE.md** notes: files, flags, rules.
- *Watch it:*
  ```powershell
  & $exe @slow --open clipboard                  # copy several items fast: the 5th stays sharp
  & $exe @slow --open screenshots                # then take a screenshot (Win+Shift+S)
  & $exe @slow --open usage --usage-demo
  & $exe @slow --open notifications              # Clear all, Undo, ×, swipe
  & $exe @slow --ask-demo
  & $exe @slow --open phone --phone-demo burst   # at most 4 bubbles blur at once
  ```
- **Perf A/B #2** (you run it, notch closed): `.\scripts\blur-perf.ps1 -Exe $exe`, then
  `.\scripts\blur-perf.ps1 -Exe $exe -LowPower` (performance mode: no blur layer at all).

---

## Testing and verification

**Claude, every phase:** the Debug build, `--blur-selftest` (exit 0), `scripts/blur-motion-guard.ps1` and
`--claude-hooks-selftest`. Nothing on screen, no perf runs.

**You, end of every phase:** the "Watch it" commands above. A layer is blurred only while its surface moves and is sharp
at rest, the header and mascots never blur, and `blur.log` pairs every `show` with a `hide`.

**Perf A/B, twice:** after Phase C and at the end of Phase D, with `scripts/blur-perf.ps1` (`--perf-all`, off vs strong,
GPU counters for the app and dwm). Pass: median p95 no more than 1 ms worse, and no more than 2 extra gaps over 34 ms
per run. A row that is slow in both modes is noise: rerun with `-Repeat 4`. `-LowPower` must show no blur layer.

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
9. **Backdrop inside fading parents** (pills): proven by ClearBlur inside the fading PermOv layer, but checked on each pill in Phase B.
10. **Bursts:** at most 4 item layers at once; extra items appear sharp rather than cost frames.
