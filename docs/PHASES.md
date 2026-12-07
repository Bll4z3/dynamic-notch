# Notch Link: Build Phases

A PC ↔ phone link for the dynamic notch, in the style of Samsung Flow: a messages-style thread for sending text, links and files both ways, plus extras later.

> **Working name:** "Notch Link". Rename it anywhere you like, but keep it consistent across both apps.

---

## Repo layout

Everything lives in the existing `dynamic-notch` repo:

```
dynamic-notch/
├── (existing notch app — WinUI 3 / C#)
├── phone-app/          ← Android app (Kotlin + Jetpack Compose)
└── docs/
    ├── PHASES.md       ← this file
    └── protocol.md     ← the shared "language" both apps speak (Phase 1)
```

## Tech choices

| Area | PC (notch) | Phone |
|---|---|---|
| Language / UI | C# / WinUI 3 (existing) | Kotlin + Jetpack Compose (Material 3) |
| Connection | Embedded Kestrel (ASP.NET Core) WebSocket + HTTP server | OkHttp WebSocket + HTTP |
| Discovery | mDNS advertise with Windows' built-in DNS-SD responder (`DnsServiceRegister`, Windows 10+) | Android `NsdManager` |
| Pairing | QR code (e.g. QRCoder) | Google code scanner (no camera permission) |
| Security | TLS with self-signed cert, phone pins its fingerprint + per-device token | Same, token stored with Android Keystore |
| History | SQLite (Microsoft.Data.Sqlite) | Room |
| Messages | JSON envelopes | kotlinx.serialization |

**Default port:** `52525` (TCP) · **mDNS service:** `_notchlink._tcp`

## Rules for Claude Code (every phase)

1. Read `docs/PHASES.md` and `docs/protocol.md` before starting.
2. Only work on the phase you're asked for. Don't start the next one.
3. Don't break or restyle existing notch features.
4. If the protocol needs changing, update `docs/protocol.md` **first**, then both apps.
5. When done: tick the phase's checklist below, list exactly what I should test, and commit with a clear message.
6. If something here is outdated (library versions, Android requirements), check the current docs and use the up-to-date approach. Tell me what you changed.

---

## Phase 0: Setup *(you do this by hand)*

- [ ] Install **Android Studio** (Windows).
- [ ] In Android Studio: **New Project → Empty Activity (Compose)**
  - Name: `Notch Link`
  - Package: `com.bll4z3.notchlink`
  - Save location: `dynamic-notch\phone-app`
  - Language: Kotlin · Minimum SDK: API 26
- [ ] On your phone: **Settings → About phone → Software information → tap Build number 7 times**, then **Developer options → USB debugging ON**.
- [ ] Plug the phone in and run the empty app once from Android Studio to check it installs.
- [ ] Put this file in `docs/PHASES.md`.

> ⚠️ Use your **real phone** for testing the connection. The Android emulator sits behind its own network, so it can't see the PC with mDNS.

---

## Phase 1: Repo prep + protocol spec

**Goal:** The repo is ready for two apps, and `docs/protocol.md` defines every message.

**Done when:**
- [x] `.gitignore` covers Android build output (`phone-app/.gradle`, `phone-app/build`, `phone-app/app/build`, `local.properties`, `.idea` etc.)
- [x] `CLAUDE.md` (create or update) explains the two-app layout and points to these docs
- [x] `docs/protocol.md` written and covers everything listed in the prompt

**Prompt:**
```
Read docs/PHASES.md. We're doing Phase 1 only.

The repo now holds two apps: the existing WinUI 3 notch app, and a new Android app in /phone-app (created with Android Studio, Kotlin + Compose, package com.bll4z3.notchlink). First explore the repo so you understand the notch's structure.

Then:
1. Update .gitignore for the Android project.
2. Create or update CLAUDE.md with a short section explaining the two-app layout, where each app lives, and that docs/PHASES.md and docs/protocol.md are the source of truth for the Notch Link feature.
3. Write docs/protocol.md, the shared protocol both apps will follow. It must cover:
   - Transport: WebSocket at wss://<pc>:52525/ws plus HTTPS on the same port for file transfer. Plain ws:// is allowed only in dev builds until Phase 4.
   - Discovery: mDNS service _notchlink._tcp, with TXT records for pcId, pcName, protocol version.
   - Envelope format for every message: { "v": 1, "type": "...", "id": "<uuid>", "ts": <unix ms>, "payload": { ... } }
   - Message types with example JSON for each: hello, hello_ok, pair_request, pair_result, message (kinds: text, link, file), ack (delivered/read), status (battery %, charging), ping/pong, error, file_offer, file_progress, unpair.
   - Pairing flow: the QR code contains a notchlink:// URI with PC IPs, port, TLS cert SHA-256 fingerprint, a one-time pairing code (expires in 2 minutes) and the PC name. The phone pins the fingerprint, sends pair_request, the user confirms on the notch, and the PC issues a per-device token used in every later hello.
   - File transfer: file_offer over the WebSocket, then the bytes over HTTPS (PUT /files/{fileId}?offset=N to upload, GET /files/{fileId} with Range to download), Bearer token auth, resume support.
   - Reconnect rules: heartbeat interval, timeout, backoff, offline message queue, and de-duplication by message id.
   - Versioning: how to handle a version mismatch.
Keep it clear and concise, with tables where helpful. Don't write any app code yet.
```

---

## Phase 2: PC server (no UI)

**Goal:** The notch runs a server, advertises itself, and logs anything it receives.

**Done when:**
- [x] Kestrel server starts with the notch on port 52525 (plain ws for now)
- [x] mDNS advertising `_notchlink._tcp` works
- [x] Incoming messages are parsed and logged, and `hello` gets a `hello_ok` reply
- [x] Windows Firewall rule added for the port (and the installer adds it too)
- [x] A "Notch Link" on/off toggle in Settings

**Prompt:**
```
Read docs/PHASES.md and docs/protocol.md. We're doing Phase 2 only.

Add a Notch Link server to the WinUI 3 notch app, with no UI apart from a settings toggle:
1. Embed a Kestrel (ASP.NET Core) server inside the app, running in the background, listening on 0.0.0.0:52525 with a WebSocket endpoint at /ws. Check how the app is packaged (unpackaged / installer / portable zip) and make sure this works for all of them. Plain ws:// is fine for this phase.
2. Advertise the service over mDNS as _notchlink._tcp with the TXT records from protocol.md. Generate a persistent pcId on first run.
3. Create C# models for the protocol envelope and message types, in their own folder or namespace so they're easy to find.
4. Parse incoming messages, log them (debug output plus a rolling log file), reply to hello with hello_ok, and answer ping with pong.
5. Add a firewall rule for TCP 52525 inbound. Add it in the installer, and handle it gracefully when the app runs portable (explain to me what happens).
6. Add a "Notch Link" toggle in Settings that starts and stops the server, styled like the existing settings.
Don't touch other features. Tell me how to test the server from my PC (for example a tiny test script or a websocat command on Windows).
```

---

## Phase 3: Bare-bones phone app 🎉

**Goal:** Type "hello" on your phone and see it arrive in the notch log.

**Done when:**
- [x] The phone finds the PC through mDNS (plus a manual IP entry fallback)
- [x] It connects, sends `hello`, and gets `hello_ok`
- [x] A text box + send button sends a `message` (text) that the notch logs
- [x] The phone shows messages the PC sends back

**Prompt:**
```
Read docs/PHASES.md and docs/protocol.md. We're doing Phase 3 only, in /phone-app.

Build a bare-bones Android app (Kotlin + Jetpack Compose, Material 3):
1. Discover PCs with NsdManager (_notchlink._tcp) and list them. Add a manual "enter IP" fallback.
2. Connect with an OkHttp WebSocket (plain ws:// allowed in debug builds only), send hello, and handle hello_ok, ping/pong and errors.
3. Create Kotlin protocol models with kotlinx.serialization that match docs/protocol.md exactly.
4. One simple screen: connection status, a text box, a send button, and a plain list of sent and received messages. No styling yet.
5. Add whatever the PC side needs so I can send a test message back to the phone (for example a debug command or a temporary button in the notch settings).
6. Structure the code so the connection lives in its own class or repository, ready to move into a foreground service later.
Handle the Android permissions and manifest entries needed (internet, nearby Wi-Fi / local network discovery on newer Android). Give me step-by-step testing instructions on my real phone.
```

---

## Phase 4: Pairing + security

**Goal:** Only your paired phone can connect, and everything is encrypted.

**Done when:**
- [x] The PC generates and keeps a self-signed TLS cert, and the server switches to wss/https
- [x] The notch shows a pairing QR code, the phone scans it, and the notch asks "Allow <phone>?"
- [x] The PC issues a device token (stored hashed), and the phone stores it securely
- [x] Unpaired or bad-token connections are rejected
- [x] Paired devices list in Settings with Unpair, and Unpair from the phone too
- [x] Plain ws:// removed from release builds (and from debug builds too)

**Prompt:**
```
Read docs/PHASES.md and docs/protocol.md. We're doing Phase 4 only, on both apps.

Add pairing and security exactly as described in protocol.md (update the doc first if anything needs changing):
PC:
- Generate a self-signed certificate on first run, store it safely, and switch Kestrel to wss/https on 52525.
- "Pair a phone" button in the Notch Link settings, which shows a QR code (QRCoder) containing the notchlink:// URI: local IPs, port, cert SHA-256 fingerprint, one-time code (expires in 2 min, single use), PC name.
- On pair_request, show a confirm prompt in the notch ("Allow <device name> to connect?"), styled like existing notch popups. On allow, issue a random device token and store only its hash.
- Reject any hello without a valid token. Add a paired devices list in settings with Unpair.
Phone:
- "Pair with PC" screen using Google's code scanner (play-services-code-scanner, no camera permission needed).
- Pin the cert fingerprint with a custom OkHttp trust setup so only that cert is trusted.
- Store the PC info and token securely (Android Keystore-backed). Use the currently recommended approach and avoid deprecated libraries.
- Auto-reconnect to the paired PC using mDNS, falling back to the last known IP.
- Unpair option.
Remove plain ws:// from release builds. Explain how the security works in a short section of protocol.md, and tell me how to test pairing, rejection and unpairing.
```

---

## Phase 5: Notch chat page

**Goal:** A proper messages-style page in the notch with real data.

**Done when:**
- [x] New "Phone" page in the notch, in the page navigator and reorderable like the others
- [x] Chat bubbles, timestamps, delivered/read ticks, clickable links
- [x] Input box (Enter to send), drag files onto the page to send (wired up fully in Phase 7)
- [x] Connection status (connected / reconnecting / off) with the phone name
- [x] Closed notch: activity pill for incoming messages, and an unread badge on the page icon
- [x] History saved in SQLite

**Prompt:**
```
Read docs/PHASES.md and docs/protocol.md. We're doing Phase 5 only, on the notch (WinUI 3).

Build the Notch Link chat page:
1. A new "Phone" page that works with the existing page system: navigator dots/icons, reorder and turn off in settings.
2. Messages-style thread: bubbles (mine vs phone), timestamps, delivered/read ticks using ack messages, clickable links that open in the default browser, copy/delete on right-click.
3. An input box at the bottom (Enter sends, Shift+Enter adds a new line). Accept files dropped onto the page and queue them as file messages. The actual transfer comes in Phase 7, so show them as "pending" for now.
4. A header showing phone name + connection status (connected / reconnecting / off).
5. Incoming message while the notch is closed: an animated activity pill ("📱 <phone>: message preview"), plus an unread badge on the page icon that clears when the page is viewed (which also sends a read ack).
6. Save history in SQLite (Microsoft.Data.Sqlite) and load the most recent messages with lazy scroll-back.
Match the notch's existing styling exactly: accent, fonts, radius, animations, glow, scale settings. Respect performance mode.
```

---

## Phase 6: Phone chat UI + background connection

**Goal:** The phone app feels like a real messages app and stays connected in the background.

**Done when:**
- [x] Polished chat thread (Material 3, dynamic colour), same features as the notch page
- [x] History saved in Room
- [x] Foreground service keeps the connection alive, with a small persistent notification
- [x] Notifications for incoming PC messages, with an inline reply action
- [x] Offline queue: messages sent while disconnected are delivered on reconnect
- [x] Reconnects automatically when back on home Wi-Fi

**Prompt:**
```
Read docs/PHASES.md and docs/protocol.md. We're doing Phase 6 only, in /phone-app.

1. Replace the debug screen with a polished messages-style chat UI (Material 3, dynamic colour): bubbles, timestamps, delivered/read ticks, clickable links, long-press for copy/delete, connection status in the top bar, a settings screen (paired PC, unpair, notifications).
2. Store history in Room, with paging for scroll-back.
3. Move the connection into a foreground service so it stays alive in the background. Use the correct foregroundServiceType and permissions for current Android versions (check the current requirements). Show a small, low-priority persistent notification.
4. Post a notification for each incoming PC message, with an inline reply (RemoteInput) action. Send read acks when the chat is opened.
5. Offline queue: messages sent while disconnected are kept and sent on reconnect, with de-duplication by id.
6. Reconnect automatically when the network changes or home Wi-Fi comes back (ConnectivityManager callbacks + backoff from protocol.md).
Be battery-friendly. Explain any battery-optimisation settings I should change on a Samsung phone.
```

---

## Phase 7: File transfer

**Goal:** Send any file both ways with progress, and phone files land in the Shelf.

**Done when:**
- [x] Files send PC → phone and phone → PC using file_offer + HTTPS
- [x] Progress bars, cancel, resume after a dropped connection
- [x] Image/video thumbnails in both chat threads
- [x] Received files on PC go to `Downloads\Notch Link` **and** appear in the Shelf
- [x] Received files on phone go to `Downloads/Notch Link` (MediaStore)
- [x] Drag a file from the Shelf onto the Phone page to send it (a "Send to <phone>" strip on the Shelf while dragging)

> Verified with `scripts/notchlink-test.ps1` against the dev server: `-Check` file cases, and a 1 GB file both ways
> with the connection cut at 50% (resumed at the exact byte, SHA-256 matched). The phone app builds; its first run on a
> real phone, and the notch's new bubbles and Shelf strip, still need a hands-on check.

**Prompt:**
```
Read docs/PHASES.md and docs/protocol.md. We're doing Phase 7 only, on both apps.

Implement file transfer exactly as in protocol.md:
1. file_offer over the WebSocket, then bytes over HTTPS: PUT /files/{fileId}?offset=N to upload, GET /files/{fileId} with Range to download, Bearer token auth. Stream large files, never load whole files into memory.
2. Progress (file_progress messages + UI progress bars), cancel, and resume from the last offset after a disconnect. Verify with SHA-256 at the end.
3. Thumbnails for images and videos in both chat threads, and tap/click to open.
4. PC: save to Downloads\Notch Link, add received files to the existing Shelf, and let me drag a file from the Shelf or Explorer onto the Phone page to send. Finish the "pending" files from Phase 5.
5. Phone: attach button (photo picker + file picker, multiple files), save received files to Downloads/Notch Link using MediaStore, transfers continue in the foreground service.
Test with a large video (1 GB+) and tell me how resume behaves if I turn Wi-Fi off halfway.
```

---

## Phase 8: Quick wins

**Goal:** The features that make it feel like Samsung Flow.

**Done when:**
- [ ] **Share sheet:** "Send to PC" appears when sharing from any app (text, links, single + multiple files)
- [ ] **Phone battery ring** in the notch header next to the Bluetooth devices, plus charging and low-battery pills
- [ ] **Find my phone:** a notch button makes the phone ring loudly until stopped
- [ ] **"Phone connected" pill** when the phone connects

**Prompt:**
```
Read docs/PHASES.md and docs/protocol.md. We're doing Phase 8 only, on both apps. Update protocol.md first for any new message types.

1. Share sheet: register the phone app for ACTION_SEND and ACTION_SEND_MULTIPLE (text, URLs, any file type) as "Send to PC", which sends through the existing message/file system. A shared URL becomes a link message.
2. Phone battery: send status messages (battery %, charging) on change and on connect. In the notch, show a battery ring for the phone in the header next to the Bluetooth device rings, plus the existing-style charging and low-battery activity pills.
3. Find my phone: a button on the notch Phone page sends a ring command. The phone plays a loud sound on the alarm stream at max volume, with a full-screen or high-priority notification to stop it. Explain how it behaves on silent and Do Not Disturb.
4. An animated "phone connected" system pill when the phone connects, matching the other system pills.
```

---

## Later (v2 ideas)

Use this prompt shape for each one:
```
Read docs/PHASES.md and docs/protocol.md. Add <feature> to Notch Link on both apps. Update protocol.md first, match existing styling, and tell me what to test.
```

- [ ] Phone notifications mirrored into the notch notification history (NotificationListenerService), filterable per app
- [ ] Reply to phone notifications from the PC (WhatsApp etc.) using notification reply actions
- [ ] Dismissals sync both ways
- [ ] Incoming call pill with caller name + mute/decline
- [ ] Phone music in the notch Media Player (MediaSession), with the visualiser and lyrics
- [ ] Phone as a remote for PC music
- [ ] Clipboard sync (PC → phone automatic, phone → PC via Quick Settings tile)
- [ ] Quick Settings tile + home-screen widget
- [ ] Links shared from the phone open on the PC
- [ ] Phone screenshots go to the Screenshot Shelf
- [ ] "Take photo" button on the notch opens the phone camera
- [ ] Focus Timer sync: Pomodoro turns on Do Not Disturb on the phone
- [ ] Touchpad/keyboard mode, presentation remote, PC volume/lock/sleep from the phone
- [ ] Ask Claude from the phone using the PC's API key
- [ ] Browse the phone gallery from the notch, and PC files from the phone
- [ ] Auto-lock the PC when the phone walks away
- [ ] Phone app theme synced from the notch settings
