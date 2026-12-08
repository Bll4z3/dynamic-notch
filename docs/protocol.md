# Notch Link Protocol

The protocol the Dynamic Notch PC app and the Notch Link phone app speak. Both apps follow this file exactly. Change it **first**, then both apps (see `docs/PHASES.md`).

**Protocol version:** `1` · **Port:** `52525` TCP · **mDNS service:** `_notchlink._tcp`

## 1. Roles and terms

| Term | Meaning |
|---|---|
| **PC** | The notch app. Always the **server** (WebSocket + HTTPS). |
| **Phone** | The Android app. Always the **client**. It opens every connection, including all HTTP file requests. |
| **Device token** | Secret the PC issues to a phone when pairing. Proves the phone on every connection. |
| **Fingerprint** | SHA-256 of the PC's TLS certificate (DER bytes), as 64 lowercase hex characters. The phone pins it. |
| **Envelope** | The JSON wrapper around every WebSocket message. |

## 2. Transport

| Channel | URL | Used for |
|---|---|---|
| WebSocket | `wss://<pc-ip>:52525/ws` | All messages (section 5) |
| HTTPS | `https://<pc-ip>:52525/files/...` | File bytes only (section 8) |

- WebSocket frames are **UTF-8 JSON text frames**, one envelope per frame. Max frame size **1 MiB**; larger frames get `error` `bad_request` and close `4002`. Binary frames are not used.
- **TLS:** the PC uses a self-signed certificate. The phone does **not** check a CA chain or the host name. It accepts the connection only if the certificate's fingerprint equals the one it pinned at pairing.
- **TLS and a token, always:** there is no plain `ws://` / `http://`, in debug builds either, and the PC refuses any `hello` without a valid token (since Phase 4). Section 12 explains the security model.
- **One connection per device:** if a phone connects while it already has an open connection, the PC closes the old one with `4009`.

## 3. Discovery

The PC advertises over mDNS / DNS-SD:

- Service type `_notchlink._tcp`, port `52525`, instance name = PC name.
- TXT records:

| Key | Example | Meaning |
|---|---|---|
| `pcId` | `3f2b8c1e-...-9a7d` | Stable UUID made on the PC's first run. Lets the phone recognise its paired PC even if the IP changes. |
| `pcName` | `Ayaan-Desktop` | Display name (Windows computer name unless renamed). |
| `v` | `1` | Highest protocol version the PC speaks. |

The phone finds PCs with `NsdManager`. A paired phone only connects to the PC whose `pcId` matches. Fallbacks, in order: the last IP that worked, then the IPs from the pairing QR code, then a manually entered IP.

## 4. Envelope

Every WebSocket message:

```json
{ "v": 1, "type": "message", "id": "7c9e6679-7425-40de-944b-e07fc1f90ae7", "ts": 1764950400000, "payload": { } }
```

| Field | Type | Rules |
|---|---|---|
| `v` | int | Protocol version the sender is using. In `hello`, the sender's **highest** version. |
| `type` | string | One of the types in section 5. |
| `id` | string | UUID v4, unique per sender. Used for acks, replies and de-duplication. A resent message keeps its original `id`. |
| `ts` | int | Sender's clock, Unix time in milliseconds, when first created. For display only, not ordering guarantees. |
| `payload` | object | Type-specific. Always present (`{}` if empty). |

- A reply refers to the message it answers with `payload.re` (the original `id`).
- Receivers **ignore unknown fields**. An unknown `type` gets a non-fatal `error` `unknown_type`.
- Field names are `camelCase`. Optional fields may be left out; `null` means the same as missing.

## 5. Message types

| Type | Direction | Before auth? | Purpose |
|---|---|---|---|
| `hello` | phone → PC | yes (first frame) | Open a session with the device token |
| `hello_ok` | PC → phone | yes | Session accepted |
| `pair_request` | phone → PC | yes (first frame) | Ask to pair using the QR code |
| `pair_result` | PC → phone | yes | Pairing accepted (with token) or refused |
| `message` | both | no | Chat item: `text`, `link` or `file` |
| `ack` | both | no | Mark messages `delivered` or `read` |
| `status` | phone → PC | no | Battery % and charging |
| `ping` / `pong` | both | no | Heartbeat |
| `error` | both | yes | Something went wrong |
| `file_offer` | both | no | Announce a file before its bytes move over HTTPS |
| `file_progress` | both | no | Accept, report progress, finish, fail or cancel a transfer |
| `unpair` | both | no | Forget the pairing |
| `typing` | both | no | The user is typing (or stopped) in the chat; optional |

"Before auth" = allowed before `hello_ok`. Anything else sent before `hello_ok` gets `error` `unauthorized` and close `4003`.

### `hello` (phone → PC)

```json
{ "v": 1, "type": "hello", "id": "a1f0...", "ts": 1764950400000,
  "payload": { "minV": 1, "deviceId": "5b1e6c2a-...", "deviceName": "Ayaan's S24", "model": "SM-S921B",
               "platform": "android", "app": "1.0.0", "token": "q8Zt...43-chars-base64url" } }
```
`deviceId` is a UUID the phone makes once and keeps. `token` is required from Phase 4 on.

### `hello_ok` (PC → phone)

```json
{ "v": 1, "type": "hello_ok", "id": "b2e1...", "ts": 1764950400050,
  "payload": { "re": "a1f0...", "v": 1, "pcId": "3f2b8c1e-...", "pcName": "Ayaan-Desktop", "app": "2.12.0",
               "heartbeatSec": 25 } }
```
`payload.v` is the version both sides use from now on (section 10).

### `pair_request` (phone → PC)

```json
{ "v": 1, "type": "pair_request", "id": "c3d2...", "ts": 1764950400000,
  "payload": { "code": "K7QM-4XPA", "deviceId": "5b1e6c2a-...", "deviceName": "Ayaan's S24",
               "model": "SM-S921B", "platform": "android", "app": "1.0.0" } }
```

### `pair_result` (PC → phone)

Accepted:
```json
{ "v": 1, "type": "pair_result", "id": "d4c3...", "ts": 1764950405000,
  "payload": { "re": "c3d2...", "ok": true, "token": "q8Zt...", "pcId": "3f2b8c1e-...", "pcName": "Ayaan-Desktop" } }
```
Refused (then the PC closes with `4003`):
```json
{ "v": 1, "type": "pair_result", "id": "d4c3...", "ts": 1764950405000,
  "payload": { "re": "c3d2...", "ok": false, "reason": "pair_denied" } }
```
`reason` is one of `pair_code_invalid`, `pair_code_expired`, `pair_denied`, `pair_timeout`, `rate_limited`.

### `message` (both)

```json
{ "v": 1, "type": "message", "id": "e5b4...", "ts": 1764950410000,
  "payload": { "kind": "text", "text": "hello from my phone" } }
```
```json
{ "v": 1, "type": "message", "id": "f6a5...", "ts": 1764950411000,
  "payload": { "kind": "link", "url": "https://example.com/article", "title": "Optional page title", "text": "optional note" } }
```
```json
{ "v": 1, "type": "message", "id": "07f6...", "ts": 1764950412000,
  "payload": { "kind": "file", "fileId": "9d4c...", "name": "IMG_2041.jpg", "size": 3481220, "mime": "image/jpeg" } }
```

| Kind | Required | Optional | Limits |
|---|---|---|---|
| `text` | `text` | | 64 KiB of text |
| `link` | `url` (http/https only) | `title`, `text` | 8 KiB URL |
| `file` | `fileId`, `name`, `size`, `mime` | | bytes go over HTTPS (section 8) |

An unknown `kind` is shown as "Unsupported message, update the app" and still acked.

### `ack` (both)

```json
{ "v": 1, "type": "ack", "id": "18e7...", "ts": 1764950410100,
  "payload": { "state": "delivered", "ids": ["e5b4..."] } }
```
- `delivered`: sent by the receiver as soon as a `message` (or `file_offer`) is stored. Clears it from the sender's offline queue.
- `read`: sent when the user has seen it (chat open / page viewed). `read` implies `delivered`.
- `ids` may batch many messages. Acks are idempotent and are never acked themselves.

### `status` (phone → PC)

```json
{ "v": 1, "type": "status", "id": "29d8...", "ts": 1764950400200,
  "payload": { "battery": 82, "charging": true } }
```
Sent right after `hello_ok`, then whenever the battery % or charging state changes. `battery` is 0–100. Not queued while offline (stale battery is useless); a fresh one goes out on reconnect.

### `ping` / `pong` (both)

```json
{ "v": 1, "type": "ping", "id": "3ac9...", "ts": 1764950425000, "payload": {} }
{ "v": 1, "type": "pong", "id": "4bda...", "ts": 1764950425010, "payload": { "re": "3ac9..." } }
```

### `error` (both)

```json
{ "v": 1, "type": "error", "id": "5ceb...", "ts": 1764950400060,
  "payload": { "re": "a1f0...", "code": "unauthorized", "message": "Unknown or revoked device token", "fatal": true } }
```
`re` is the message that caused it, if any. `fatal: true` means the sender closes the connection right after.

| Code | Fatal | When |
|---|---|---|
| `bad_request` | yes | Not JSON, missing envelope fields, frame too big |
| `unknown_type` | no | `type` not known to this version |
| `unsupported_version` | yes | No common protocol version (section 10) |
| `unauthorized` | yes | Missing/bad/revoked token, or a message before `hello_ok` |
| `handshake_timeout` | yes | No `hello` / `pair_request` within 10 s |
| `file_not_found` | no | Unknown or expired `fileId` |
| `file_rejected` | no | Receiver refused a file (too big, no space) |
| `internal` | no | Unexpected error on the sender's side |

Pairing failures are reported in `pair_result`, not `error`.

### `file_offer` (both)

```json
{ "v": 1, "type": "file_offer", "id": "6dfc...", "ts": 1764950412000,
  "payload": { "fileId": "9d4c...", "name": "IMG_2041.jpg", "size": 3481220, "mime": "image/jpeg",
               "sha256": "b94d27b9934d3e08a52e52d7da7dabfac484efe37a5380ee9088f7ace2efcde9" } }
```
`fileId` is a UUID v4 chosen by the sender. `sha256` is lowercase hex of the whole file. See section 8.

Optional preview fields (additive, since Phase 7), so the receiver can show a picture before the bytes arrive:

| Field | Meaning |
|---|---|
| `thumb` | Base64 (standard, padded) JPEG preview. Longest side ≤ 256 px, ≤ 32 KiB decoded. Only for images and videos. |
| `width`, `height` | Pixel size of the original image or video, so the bubble has the right shape. |
| `durationMs` | Video length in milliseconds. |

```json
{ "v": 1, "type": "file_offer", "id": "6dfc...", "ts": 1764950412000,
  "payload": { "fileId": "9d4c...", "name": "VID_0311.mp4", "size": 1288490188, "mime": "video/mp4",
               "sha256": "…", "thumb": "/9j/4AAQSkZJRg…", "width": 1920, "height": 1080, "durationMs": 63400 } }
```
A receiver that gets a bad or oversized `thumb` ignores it.

### `file_progress` (both)

```json
{ "v": 1, "type": "file_progress", "id": "7e0d...", "ts": 1764950413000,
  "payload": { "fileId": "9d4c...", "state": "transferring", "bytes": 1048576, "size": 3481220 } }
```

| `state` | Sent by | Meaning |
|---|---|---|
| `accepted` | receiver | Ready. `bytes` = how much it already has (0, or more when resuming). |
| `transferring` | receiver | Bytes stored so far. At most every 500 ms. |
| `done` | receiver | All bytes stored and SHA-256 matched. |
| `failed` | either | Gave up. `reason`: see below. |
| `cancelled` | either | The user cancelled. Both sides delete partial data. |

| `reason` | Meaning |
|---|---|
| `hash_mismatch` | All bytes arrived but the SHA-256 didn't match. The partial file is deleted. |
| `no_space` | Not enough free space on the receiver. |
| `io_error` | Reading or writing failed, or the sender's file changed or went away since the offer. |
| `expired` | Not finished within 24 h of the offer. |

### `unpair` (both)

```json
{ "v": 1, "type": "unpair", "id": "8f1e...", "ts": 1764950500000,
  "payload": { "deviceId": "5b1e6c2a-...", "reason": "user" } }
```
The receiver forgets the pairing (the PC revokes the token), and the PC closes with `4000`. A phone that unpairs while offline just deletes its token; the PC entry stays until removed in Settings (harmless, nobody has the token any more).

### `typing` (both, optional)

```json
{ "v": 1, "type": "typing", "id": "9a2f...", "ts": 1764950409000, "payload": { "active": true } }
```
- Sent while the user types in the chat: `active: true` when typing starts, repeated at most every **3 s** while it goes
  on, and `active: false` when the box is cleared or the message is sent (sending a `message` also ends it).
- The receiver shows a typing indicator until `active: false`, a `message` from the same side, or **6 s** without a
  repeat (so a lost `active: false` can't leave it stuck).
- Never queued, never acked, not stored. Additive (no version bump): a receiver that doesn't show typing ignores it.
  The PC shows the phone's typing (Phase 5); the phone sends it and shows the PC's from Phase 6.

## 6. Connection lifecycle

1. Phone opens the WebSocket (pinning the fingerprint).
2. Its **first frame** must be `hello` (paired phone) or `pair_request` (new phone) within **10 s**, or the PC sends `error` `handshake_timeout` and closes `4008`. While the PC waits for the user to allow a `pair_request`, that clock is paused. After a successful `pair_result` the phone sends `hello` (with the new token) on the **same** connection, within 10 s.
3. The PC answers `hello_ok`, or `error` + close.
4. Both sides send queued messages (section 9), the phone sends `status`, and normal traffic starts.

## 7. Pairing

### QR code

The notch shows a QR code with this URI (query values URL-encoded):

```
notchlink://pair?v=1&pcId=3f2b8c1e-...&name=Ayaan-Desktop&ips=192.168.1.20,10.0.0.5&port=52525&fp=<64 hex chars>&code=K7QM-4XPA&exp=1764950520000
```

| Param | Meaning |
|---|---|
| `v` | Highest protocol version of the PC |
| `pcId`, `name` | PC's id and display name |
| `ips` | The PC's local IPv4 addresses, comma-separated, best first (no loopback, no virtual adapters) |
| `port` | `52525` |
| `fp` | TLS certificate fingerprint to pin |
| `code` | One-time pairing code: 8 random characters (Crockford base32, shown as `XXXX-XXXX`), **single use, expires after 2 minutes** |
| `exp` | Code expiry, Unix ms (so the phone can say "code expired" without trying) |

### Flow

```mermaid
sequenceDiagram
    participant U as User
    participant P as Phone
    participant N as PC (notch)
    U->>N: Settings ▸ Pair a phone
    N-->>U: QR code (new code, 2 min)
    U->>P: Scan QR
    P->>N: Open wss:// to first reachable IP, pin fp
    P->>N: pair_request {code, deviceId, deviceName}
    N->>N: Check code (valid, unused, not expired) and mark it used
    N-->>U: "Allow Ayaan's S24 to connect?"
    U->>N: Allow
    N->>P: pair_result {ok, token, pcId}
    P->>P: Store pcId, fp, IPs, token (Keystore-backed)
    P->>N: hello {token}
    N->>P: hello_ok
```

- The phone tries the `ips` in order. It uses the first one whose TLS certificate matches `fp`, and never sends anything to a server that doesn't match.
- The code is burned on the first `pair_request` that uses it, whatever the outcome.
- A `pair_request` is only accepted while a code is live (the QR is showing in Settings); otherwise it gets `pair_code_invalid`.
- Under the QR the notch also offers the same URI as a **pairing link** to copy, for pasting into a debug build of the phone app (the emulator can't scan).
- The notch waits up to **60 s** for the user; no answer = `pair_result` `pair_timeout`.
- The PC allows at most 5 failed `pair_request`s per minute in total, then answers `rate_limited` until the minute is up.
- **Token:** 32 random bytes, base64url without padding (43 characters). The PC stores only its **SHA-256 hash**, with `deviceId`, `deviceName`, paired time and last seen time. The phone stores the token encrypted with an Android Keystore key.
- Every later connection: `hello` with `token` and `deviceId`. The PC hashes the token and compares it (constant-time) with the stored hash for that `deviceId`.

## 8. File transfer

Bytes never go over the WebSocket. The phone is always the HTTP client, so the direction decides who uploads:

| Direction | Bytes move by |
|---|---|
| Phone → PC | Phone **uploads**: `PUT /files/{fileId}?offset=N` |
| PC → phone | Phone **downloads**: `GET /files/{fileId}` with `Range` |

### Flow

1. Sender sends `file_offer`, then a `message` of kind `file` with the same `fileId` (so it shows in the chat at once). Both go into the offline queue (section 9) and are resent together, the offer first, with their original `id` and `ts`.
2. Receiver stores both, acks `delivered`, and sends `file_progress` `accepted` with `bytes` (0, or what it already has from an earlier try). Files are accepted automatically; the receiver refuses only when it can't take the file (e.g. not enough space), with `error` `file_rejected` (re = the offer id) followed by `file_progress` `failed` `no_space`.
3. The phone moves the bytes over HTTPS, starting at `bytes`.
4. The receiver sends `file_progress` `transferring` while bytes arrive, checks the SHA-256 at the end, then sends `done` (or `failed` `hash_mismatch`, after which the partial file is deleted and the sender may offer again with a new `fileId`).
5. Either side may send `cancelled` at any time; from then on the PC answers that `fileId` with HTTP `410`, and both delete partial data.

### HTTP API

Every request carries `Authorization: Bearer <device token>`. The token alone identifies the phone: the PC hashes it and looks it up among its paired devices (constant-time compare). A `fileId` only answers to the phone it was offered to or by.

| Request | Purpose | Success |
|---|---|---|
| `PUT /files/{fileId}?offset=N` | Upload bytes, starting at byte `N`. Body: `application/octet-stream`, may run to the end of the file or be a chunk. | `204`, header `Notchlink-Offset: <bytes stored>` |
| `HEAD /files/{fileId}` | Phone → PC: how much the PC has (`Notchlink-Offset`). PC → phone: `Content-Length`, `Accept-Ranges: bytes`. | `200` |
| `GET /files/{fileId}` | Download. `Range: bytes=N-` to resume. | `200` (whole) or `206` (range) |

| Status | Meaning |
|---|---|
| `400` | Bad `offset` or headers |
| `401` | Missing or bad token |
| `404` | Unknown `fileId`, or offered to another device |
| `409` | `offset` doesn't match what the PC has; response carries `Notchlink-Offset` to resume from |
| `410` | Transfer cancelled, finished or expired |
| `413` | Upload goes past the offered `size` |
| `416` | Range outside the file |
| `507` | Not enough disk space on the PC |

### Resume and limits

- After a dropped connection the phone reconnects, then asks `HEAD` (upload) or uses `Range: bytes=<what it has>-` (download), and carries on from there. Partial data is kept until done, cancelled or expired.
- After `hello_ok`, the **receiver re-sends `file_progress` `accepted`** (with its current `bytes`) for every unfinished transfer coming from that peer, so an `accepted` lost in a drop can't leave a transfer stuck. Receiving `accepted` again for a transfer already running is harmless.
- An offer expires **24 h** after its `file_offer` if not finished; partial data is deleted.
- Both sides stream files to and from disk; neither loads a whole file into memory.

## 9. Reconnecting and reliability

| Rule | Value |
|---|---|
| Heartbeat | Each side sends `ping` after **25 s** without sending anything; the other answers `pong` straight away |
| Dead connection | No frame of any kind received for **60 s** → close (`4008`) and reconnect |
| Backoff | Phone retries after 1, 2, 4, 8, 16, 32, then every **60 s** (cap), each ±20% random jitter |
| Backoff reset | On `hello_ok`, and retry at once when the network changes (e.g. back on Wi-Fi) |
| Give up | Never while paired, but after 5 failures the phone may wait for a network change instead of the timer |
| No retry | After close `4000` (unpaired), `4001` (version) or `4003` (unauthorized): stop and tell the user |

### Offline queue

- Each side keeps a **persistent, ordered queue** of the `message` and `file_offer` envelopes it has not had a `delivered` ack for, plus any `ack`s it couldn't send while offline (an `ack` leaves the queue as soon as it is sent on a live connection, since acks aren't acked).
- After `hello_ok`, each side resends its queue **in order, with the original `id` and `ts`**.
- An item leaves the queue when its `delivered` ack arrives. Items sent on a connection that drops before the ack stay queued.
- Not queued: `hello`, `pair_*`, `ping`/`pong`, `status`, `file_progress`, `error`, `typing`.

### De-duplication

- The receiver remembers the `id` of every `message` and `file_offer` it has stored (at least the last **7 days** or **5,000** ids, whichever is more).
- A repeat `id` is not shown again; the receiver just sends `delivered` (and `read`, if it was read) again.

## 10. Versioning

- The current version is **1**. The PC advertises its highest version in the mDNS TXT `v` and the QR `v`.
- In `hello`, the envelope `v` is the phone's highest version and `payload.minV` its lowest.
- The PC picks the highest version both support and returns it in `hello_ok.payload.v`. Both sides use it for the rest of the connection.
- No common version: the PC sends `error` `unsupported_version` with `payload.supported: { "min": 1, "max": 1 }`, then closes with `4001`. The phone shows "Update Notch Link on your phone" or "Update Dynamic Notch on your PC", depending on which side is older.
- **No version bump** for additive changes: new optional fields, new message types, new `message` kinds (receivers ignore or placehold what they don't know).
- **Bump** for anything that breaks an older reader: renamed or removed fields, changed meanings, new required fields.

## 11. WebSocket close codes

| Code | Meaning | Phone reconnects? |
|---|---|---|
| `1000` | Normal close (app quit, Notch Link turned off) | Yes, with backoff |
| `1001` | Going away (PC shutting down) | Yes, with backoff |
| `4000` | Unpaired | No |
| `4001` | Unsupported protocol version | No |
| `4002` | Bad request / protocol violation | Yes, with backoff |
| `4003` | Unauthorized (bad token, pairing refused) | No |
| `4008` | Handshake or heartbeat timeout | Yes, with backoff |
| `4009` | Replaced by a newer connection from the same device | No (the newer one is live) |

## 12. Security

What protects the link, and from whom: the threat is someone else on the same network.

| Piece | How |
|---|---|
| **Encryption** | Everything (WebSocket and file HTTP) is TLS to the PC's **self-signed ECDSA P-256 certificate**. The PC makes it on first run (valid 20 years) and keeps it in `%LocalAppData%\DynamicNotch\notch-link-cert.bin`, encrypted with Windows DPAPI for the current user. |
| **PC identity** | The phone gets the certificate's SHA-256 fingerprint from the QR code and **pins** it: it accepts a TLS connection only to a server with exactly that certificate. No CA, host-name or expiry checks (the PC is reached by changing LAN IPs; the pin is stricter than any of those). A fake "PC" without the private key can't finish the TLS handshake, so the phone never sends it anything. |
| **Pairing** | Needs the one-time code from the PC's screen (8 random base32 characters, single use, 2 minutes) **and** a click on Allow in the notch. At most 5 failed attempts a minute. |
| **Phone identity** | At pairing the PC issues a random 256-bit **device token**. The PC stores only its SHA-256 hash (`notch-link-devices.json`) and compares in constant time, so the file alone doesn't let anyone connect. The phone stores the token encrypted with an AES-256-GCM key in the **Android Keystore**, which can't be exported from the phone. |
| **Revoking** | Unpair on either side deletes the pairing. The PC drops the token hash and closes the phone's connection with `4000`. A phone the PC no longer knows gets `unauthorized` / `4003` and must pair again. |

- If the PC's certificate is lost or remade (deleted data folder, other Windows account), its fingerprint changes and phones must pair again; they refuse to connect until then.
- Restoring the phone app's data onto another phone doesn't carry the pairing over: the Keystore key stays on the old phone.
- Not covered: someone who can unlock the PC's Windows account or the phone itself.
