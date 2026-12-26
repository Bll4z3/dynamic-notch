# CLAUDE.md

## Repo layout: two apps

| Path | What | Stack | Build / run |
|---|---|---|---|
| `src/DynamicNotch.WinUI/` | The Dynamic Notch PC app | C# / .NET 8 / WinUI 3 (Windows App SDK, self-contained, unpackaged) | `DynamicNotch.sln`, `scripts/run-debug.ps1`; packaging via `scripts/make-installer.ps1` (Inno Setup, `installer/`), `scripts/make-msix.ps1`, or the portable zip. See `README.md` |
| `phone-app/` | Notch Link Android app | Kotlin + Jetpack Compose (Material 3), package `com.bll4z3.notchlink`, min SDK 26 | Open `phone-app/` in Android Studio, or `phone-app\gradlew.bat assembleDebug`; releases: `scripts/make-apk.ps1 -Version X.Y.Z [-Upload]` (signed with the key from `scripts/make-signing-key.ps1`) |
| `docs/` | Shared docs | | |
| `archive/` | Old WPF version, reference only, not built | | |

### Notch app map

- `NotchWindow.xaml(.cs)` plus `NotchWindow.<Feature>.cs` partials, one per feature (Clipboard, Focus, Lyrics, Spotify, Usage…).
- `Services/`: background services and state (`SettingsService`, `PageRegistry` for the notch pages, `ShelfService`, `SecretStore` for encrypted secrets, `NotificationService`…).
- `Views/`: code-built UI (pages, pills, settings tabs in `SettingsWindow.cs` / `*TabView.cs`). `ViewModels/`: view models.
- Dev builds share the real `settings.json` with the installed app.

## Claude Code integration (branch `claude-integration`, built in phases)

- Code in `Services/ClaudeCode/`. Hooks in `~/.claude/settings.json` run `DynamicNotch.exe --claude-hook` (exec form,
  `ClaudeHookRelay`). The relay hands the event to the notch over a current-user-only named pipe (`ClaudeHookPipe`,
  `ClaudeHookServer`) and prints the notch's answer. It always exits 0 silently when the notch isn't running. Don't use
  `http` hooks: an unreachable one shows "hook problem" in every Claude Code session.
- `ClaudeHookInstaller` adds or removes only our entries (args hold `--claude-hook`), backs the file up to
  `claude-settings-backups` in the data folder, and keeps the file's line endings. Bump `HooksVersion` when its `Spec`
  changes. `ClaudeSessions` tracks the state of each session. Settings ▸ Claude Code is `ClaudeCodeTabView`.
- Test without closing the user's notch or touching their settings: `DynamicNotch.exe --claude-hooks-server --pipe DNdev
  --seconds N`, a scratch settings file made with `--claude-hooks-install --claude-settings <file>` plus `"--pipe",
  "DNdev"` added to the args, then `claude -p "…" --model haiku --settings <file>`. Read the result in
  `logs/claude-code.log`. `--claude-hooks-status|uninstall` work the same way. The uninstaller runs
  `--claude-hooks-uninstall`.
- Phase 2, the closed-notch progress strip: `ClaudeTaskTracker` reads task lists (TodoWrite, TaskCreate/TaskUpdate and
  TaskCreated/TaskCompleted, the desktop app's `mcp__ccd_turn__update_plan`, `mcp__plan-progress__plan_progress`) into
  `ClaudeSessionInfo.Progress`; `ClaudeStageText` turns tool calls into the stage line (file names only, never logged).
  Hooks v2 take Pre/PostToolUse for every tool. UI: `NotchWindow.Claude.cs` (which session, strip vs compact, the
  "Claude" spring beside "Lyric"), `Views/ClaudeProgressView.cs`, `Views/MarqueeText.cs`, every value in
  `Views/ClaudeMotion.cs`. Settings: `ClaudeProgressEnabled`, `ClaudeClosedPriority` (claude|balanced|content),
  `ClaudeCompletionMoment`. Test: `--claude-hooks-selftest` (headless parsing checks, exit 1 on failure) and
  `--claude-demo [run|notasks|permission|input|error|all]` (fake sessions into the strip, nothing stored).
- Phase 3, the Claude page (`PageId.Claude`): `Views/ClaudePage.cs` (session tabs, context ring, Stop, activity line,
  task and agent rows; `ClaudeRing`) + `ViewModels/ClaudePageViewModel.cs` + `NotchWindow.ClaudePage.cs` (visibility,
  wheel cycling over the closed strip, `--claude-demo page`). Snapshots carry `Progress.Items`, `Agents`, `Activity`
  (`ClaudeStageText.NextActivity`), `Context` (`ClaudeContextReader`: transcript tail, tokens only) and `StopRequested`.
  Stop = hooks v3's one synchronous hook, `PostToolBatch`: `ClaudeCodeService.AnswerFor` returns `continue: false` and
  the session is marked finished (Claude Code sends no Stop event then). Test it with the dev server's
  `--stop-after N` and a `claude -p` run (see above). Try the page with `--open claude --claude-demo page`.
- Phase 4, permission prompts: hooks v4 make PermissionRequest synchronous (130 s timeout). `ClaudePermissions` is the
  queue (`Ask` waits for the card's answer, the countdown, or the relay hanging up) and builds the decision JSON;
  `ClaudePermissionRisk` (dangerous commands, paths outside the project), `ClaudePermissionRule` ("Always allow": Claude
  Code's own suggestion, else built from the input, sent as `updatedPermissions` so Claude Code writes the rule itself),
  `ClaudeDiff` (Edit/MultiEdit/Write previews). UI: `Views/ClaudePermissionCard.cs` + `Views/ClaudeDiffView.cs` on their
  own "PermOv" layer in `ExpandedFrame`, driven by `NotchWindow.Permissions.cs`; shortcuts through
  `KeyboardHookService.PromptKeysActive`. Claude Code shows its own prompt at the same time and whichever answer comes
  first counts (checked with v2.1.340). Settings: `ClaudePrompts*`, `ClaudeRuleDestination`,
  `ClaudeAlwaysAllowConfirmed`, `ClaudeAllow/DenyKey*`. Test: the dev server's `--answer none|allow|deny|always [--hold N]`
  with a `claude -p` run from a scratch folder (an untrusted folder stops interactive `claude` at the trust prompt; your
  default may be auto mode, so pass `--permission-mode default`), and `--open claude --claude-demo prompts` for the card.
- Phase 5, questions: AskUserQuestion fires PermissionRequest (even in auto mode), so the same synchronous hook carries
  it. The answer goes back as `decision: {behavior: "allow", updatedInput: {questions (verbatim), answers: {"<question
  text>": "<label>" | "A, B" | "own text"}}}`: checked with v2.1.340, it closes the terminal's question dialog and Claude
  gets the answer. No fallback needed. `ClaudeQuestion` (parse, answer text, updatedInput); `PendingPermission.Questions`;
  `Views/ClaudeQuestionView.cs` (option cards, chips for 2–4 questions, own-answer box that takes focus) inside the prompt
  card. A question waits `ClaudeCodeService.QuestionSeconds` (120 s). ExitPlanMode's Allow echoes its input as
  `updatedInput`. Setting `ClaudeQuestionsEnabled`. Test: dev server `--answer allow` (first option) or `--answer
  text:<word>`, and `--open claude --claude-demo questions[-single|-multi|-preview]`.

- Motion polish (after Phase 5): every Claude motion value is in `Views/ClaudeMotion.cs`, including the intensity
  helpers (`Intensity`, `Spring(preset)`, `Rich`, `GlowScale`, `ParticleCount`, `HoverLift`) read from the settings
  `ClaudeAnimationIntensity` (subtle|standard|expressive) and `ClaudeShimmerEnabled`. `ClaudeMotion.Plain` (performance
  mode, Windows animations off, Reduced feel) beats them all. One-shot effects (particle burst, ripple, entrance blur)
  are `Views/ClaudeEffects.cs`; the morphing row mark is `Views/ClaudeStatusGlyph.cs`; the gliding selection pill (tabs,
  question chips) is `Views/ClaudeGlidePill.cs`; `Motions.HoverLift` / `Motions.SpringIntoPlace` are opt-in. Loops run
  only while their surface is on screen. Test: `--claude-demo stress` (rapid updates and interruptions) and
  `--open claude --claude-demo prompts-auto` (answers Allow, Deny, Allow by itself to show the confirms). The closed
  strip doesn't show while a maximised window is in front; captures need the desktop or a normal window behind.
- Mascots (the Claude page's Agents panel): `docs/mascot/nib-mascot-spec.html` is the source of truth (sprites, colours,
  layout, timings, easing), ported 1:1. Sprite engine in `Views/Mascot/` (namespace `DynamicNotch.Mascots`):
  `MascotData` + `MascotPainter` (pure, frames keyed by `MascotFrameKey`), `MascotFrameCache` (one texture atlas per sprite,
  pre-baked at idle, nearest-neighbour cells; never draw while animating), `MascotClock` (shared 8 fps tick), `MascotVisual` / `MascotSprite` (reusable), `MascotEasing`
  (`CssTransition` = CSS transitions incl. reversal shortening), every number in `MascotMotion`. The panel is
  `Views/ClaudeAgentsPanel.cs` (the spec's `loop()` on `CompositionTarget.Rendering`, only while the page is visible) +
  `Views/ClaudeAgentTag.cs`; it makes the Claude page taller (`ClaudePage.TargetExtraHeight` → `ExpandedTarget`), the
  pager page grows below like Lyrics/Spotify. Data: `MascotStates` (main ghost state), `MascotRoles`, subagent
  `PreToolUse` → `ClaudeAgentInfo.Action`, `ClaudeSessionInfo.ToolFailedAt`. Settings `ClaudeMascots*`,
  `ClaudeOrbit*`, `ClaudeScrollingTags`. Test: `--claude-hooks-selftest`; `--mascot-dump <dir>` +
  `scripts/mascot-spec-hashes.js` (run on the spec page) + `scripts/mascot-compare.ps1` (pixel check, must match);
  `--mascot-lab [tour|stress|transitions|alloc|openclose] [--static] [--low]` (openclose: frame gaps after going live, %TEMP%\mascot-open.txt) (galleries + the real page on a fake session,
  runs beside the notch); `--open claude --claude-demo mascots|mascots-stress` in the notch.

## Motion blur (built in phases, `docs/BLUR-PLAN.md` is the source of truth)

- The blur only follows animations: never change a spring, timing, delay, easing or stagger for it. Engine
  `Animation/MotionBlur.cs` (`MotionBlur` gate + "MB.K", `BlurExpr` terms, `BlurLayer`, `BlurPool`), every number in
  `Views/BlurTuning.cs`. Settings `MotionBlur` / `MotionBlurStrength` (Customisation ▸ Motion); off whenever
  `ClaudeMotion.Plain`. Dev: `--blur off|subtle|standard|strong` (session override), `--blur-debug` (tint + `logs\blur.log`),
  `--low-power` / `--full-power` (force performance mode on / off for the run: Energy Saver on battery turns the blur
  off), `--blur-selftest [--out f]` (headless). Layers use Balanced blur (Speed ghosted text at small radii). Checks: `scripts/blur-motion-guard.ps1` (protected motion files
  byte-identical to the recorded baseline, no animation line changed elsewhere; tag blur-only lines `// blur`) and
  `scripts/blur-perf.ps1 -Exe <exe>` (perf A/B; needs the user's notch closed).
- Surfaces so far: `ExpandedFrame`'s "pager" layer (page slides + the current page's entrance, read from its stagger
  blocks' visual Opacity) and "footer" layer (entrance only); timing from `BlurTiming` (StaggerGroup's own numbers,
  read-only). Page slides are iOS-style: a subtle peak (`BlurTuning.Page`) and the pager up only while the slide's blur
  is at least `BlurTuning.SlideFloor` (`BlurTiming.Window` + `BlurLayer.ArmWindow`, faded in by `SetOpacityFloor`): a
  full-viewport backdrop on every slide frame dropped frames on the user's Iris Xe. Mascots are never blurred: while a
  slide or entrance involves the Claude page, the pager stops above the Agents panel (`ClaudePage.MascotBounds`) with a
  rectangle clip; otherwise it has no clip (never a path clip on a backdrop layer: it costs a mask pass every frame).
  `MusicPage.EntranceBlocks` must match `RegisterEntrance`. Phase A: the "overlay" layer over Ask / the palette
  (`BlurTerms.Overlay`; the pager leaves slides next to them to it), the header
  pop-up card ("popup") and the Wi-Fi / Bluetooth popover cards ("popover"), each riding on its card. Phase B: the
  closed notch's activity pill ("pill", `BlurTerms.Activity`: reveal plus the three-block view's kind swap, gated by
  `G.Blk`), notification pill ("notif") and Claude strip ("strip"), each riding on its layer. Phase C (media page):
  "track", no backdrop: `SoftTextLine` soft text copies (a dimmer wrapper; `TitleLine` takes it as `host`;
  `MusicPage.TrackTextSlide` must match the text's slide) and `SoftArtCopy` with `GlowTextures.SoftArt`, both in
  `Views/TrackSoftCopy.cs`, shown by `BlurCopies`. "music", one backdrop layer on the page: Between terms only
  (`BlurTerms.Music`), its area set per motion (morph / Spotify panel row / side views; `BlurArea.Union`). Dev:
  `--track-demo` (replays the track slide, no media command). Phase D (items): `ItemBlur` lends one of the
  `BlurPool`'s 4 Soft layers to a moving item (its child visual, sized to it, after any start delay; a fifth stays
  sharp): Clipboard / Shelf tiles (PopIn / `ItemBlur.Leave`), the hover preview (`s` only), the screenshot drop (`d`),
  history rows (`HistoryRow.Blur()`, never while dragged), Ask turn pops, chat bubbles. `BodyBlur.Over` layers
  "usage" and "ask" blur the state crossfades (`BlurTerms.Crossfade`). An item that already has a non-container child
  visual is skipped.

## Page change and the Shelf strip

- Page change styles (`PageTransition`: depth | slide | smooth): every number in `PageMotion` (`Views/PageTransition.cs`),
  `PageDepth` places the pages for depth and smooth (`PageMotion.Stacked`, `N.Stacked` in expressions). Smooth uses timed
  eases (`CompSpring.EaseTo`, curve `Ease.Out`), depth uses springs; both start from the current value when interrupted.
- The Clipboard page's Shelf strip opens and closes (`ShelfViewModel.IsOpen`, setting `ShelfOpen`). Both heights come from
  `ClipLayout.PageExtraHeight(open)`. Nothing is laid out again while it moves: see `ClipboardShelfPage.ArrangeShelf`.
- Dev: `--pages depth|slide|smooth`, `--page-demo`, `--shelf open|closed|demo` (none of them saved), `--pages-selftest`.

## Memory and smoothness (`docs/OPTIMISATION.md`)

- Never call `CanvasDevice.GetSharedDevice()`: use `SharedCanvas.Device`, which keeps it alive (a collected device is rebuilt on the
  UI thread mid-animation). Dispose bitmaps that leave (`ImageLoader.Release`): the collector can't see native memory.
- Copied images are `ClipImage`: draw `Preview`, hand out `OriginalAsync()`.
- Measure: `--perf-all quick twice` (perf.log, includes compile time per action), `scripts/memory-check.ps1`, `--clip-selftest`.
  Release build, screen unlocked, build servers shut down, old and new alternated.

## Notch Link (PC ↔ phone link)

- **`docs/PHASES.md`** (build plan, phase checklists, rules) and **`docs/protocol.md`** (wire protocol) are the source of truth. Read both before any Notch Link work.
- Work on one phase at a time, only the one asked for. Don't break or restyle existing notch features.
- Protocol changes go into `docs/protocol.md` first, then into both apps.
- Test the connection on a real phone: the Android emulator can't see the PC over mDNS. The emulator can still reach
  this PC at `10.0.2.2`: run `DynamicNotch.exe --notchlink-server --loopback --pair --auto-allow` (no firewall rule
  needed; add `--port 52526` if the notch itself already serves 52525) and paste the link from
  `%LocalAppData%\DynamicNotch\logs\notch-link-pair.txt` into the debug app's "paste a pairing link" box (it renews
  every 2 minutes; `adb shell input text` drops characters from long strings, so type it in chunks).
- Everything is TLS with a pinned self-signed cert plus a device token, in every build (protocol.md §12). PC: the cert
  is `notch-link-cert.bin`, paired phones `notch-link-devices.json` (token hashes only), both in the data folder.
  `scripts/notchlink-test.ps1 -Check` runs the protocol and security checks against the dev server (`-CheckQueue`
  with `--greet "hi"` checks the offline queue; `-Listen` acts as a phone for the Phone page).
- PC chat (Phase 5): history, offline queue and de-dup live in SQLite, `ChatStore` → `notch-link-chat.db` (the dev
  server uses `notch-link-chat-dev.db`). The Phone page is `Views/PhonePage.cs` + `ViewModels/PhoneViewModel.cs` +
  `NotchWindow.Phone.cs`; the message pill is `ActivityKind.PhoneMessage` (`Views/PhoneMessageView.cs`). The thread is
  `Views/ChatThreadView.cs` (virtualising ItemsRepeater, scrolling, typing bubble) + `Views/ChatBubbleView.cs`; every
  motion value is in `Views/PhoneMotion.cs`. `DynamicNotch.exe --open phone --phone-demo [typing|burst|all]` plays fake
  incoming messages (not stored); `notchlink-test.ps1 -Burst 8` / `-Typing` do it over the real protocol.
- File transfer (Phase 7): PC `Services/NotchLink/FileTransfers.cs` (offers, progress, `/files/{id}` GET/HEAD/PUT
  handlers, resume, expiry; transfers table in `ChatStore`, schema v2), `FilePreviews.cs` (the ≤ 32 KiB JPEG previews
  in `file_offer`), bubbles in `Views/ChatFileView.cs`, the Shelf's "Send to <phone>" strip in `ClipboardShelfPage`.
  Received files: `Downloads\Notch Link` (partials in its hidden `.partial` folder), then added to the Shelf. Phone
  `link/FileTransfers.kt` (Room `transfers` table, DB v2), `link/MediaPreviews.kt`, `ui/FileBubble.kt`; saves to
  Download/Notch Link via MediaStore; the service adds type `dataSync` while files move. Test: `notchlink-test.ps1
  -SendFile <path> [-DropAt 50]` / `-Receive [-DropAt 50]` (with the dev server's `--send-file <path>`); `-Check` has
  file cases. The dev server saves received files to `notch-link-dev-files` in the data folder.
- Phone app layout: `protocol/Protocol.kt` (models, must match docs/protocol.md), `link/` (PcDiscovery; LinkRepository:
  the socket, pairing, heartbeat, backoff; ChatRepository: messages, acks, typing, offline queue, de-dup; NetworkMonitor;
  ConnectionKeeper: who keeps the link up), `data/` (Room `notch-link-chat.db`: messages, outbox, seen ids; AppSettings),
  `service/` (LinkService, the `remoteMessaging` foreground service, and BootReceiver), `notify/` (message notification
  with inline reply), `ui/` (Pair, Chat, Settings screens; `NotchComponents.kt` island header, glow, cards, pills,
  switch). The phone copies the notch's look: `ui/theme/Notch.kt` mirrors `Theme/Theme.cs` (colours, radii, spacing)
  and `Views/PhoneMotion.cs` (springs, stagger, corners), always dark, Inter bundled in `res/font`; change both sides
  together. Command-line builds need
  Android Studio's JDK (`$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"`); the repo sits in OneDrive,
  which can lock `phone-app\app\build`, so CLI builds may need the build directory moved outside OneDrive with a
  Gradle init script.
