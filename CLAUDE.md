# CLAUDE.md

## Repo layout: two apps

| Path | What | Stack | Build / run |
|---|---|---|---|
| `src/DynamicNotch.WinUI/` | The Dynamic Notch PC app | C# / .NET 8 / WinUI 3 (Windows App SDK, self-contained, unpackaged) | `DynamicNotch.sln`, `scripts/run-debug.ps1`; packaging via `scripts/make-installer.ps1` (Inno Setup, `installer/`), `scripts/make-msix.ps1`, or the portable zip. See `README.md` |
| `phone-app/` | Notch Link Android app | Kotlin + Jetpack Compose (Material 3), package `com.bll4z3.notchlink`, min SDK 26 | Open `phone-app/` in Android Studio, or `phone-app\gradlew.bat assembleDebug` |
| `docs/` | Shared docs | | |
| `archive/` | Old WPF version, reference only, not built | | |

### Notch app map

- `NotchWindow.xaml(.cs)` plus `NotchWindow.<Feature>.cs` partials, one per feature (Clipboard, Focus, Lyrics, Spotify, Usage…).
- `Services/`: background services and state (`SettingsService`, `PageRegistry` for the notch pages, `ShelfService`, `SecretStore` for encrypted secrets, `NotificationService`…).
- `Views/`: code-built UI (pages, pills, settings tabs in `SettingsWindow.cs` / `*TabView.cs`). `ViewModels/`: view models.
- Dev builds share the real `settings.json` with the installed app.

## Notch Link (PC ↔ phone link)

- **`docs/PHASES.md`** (build plan, phase checklists, rules) and **`docs/protocol.md`** (wire protocol) are the source of truth. Read both before any Notch Link work.
- Work on one phase at a time, only the one asked for. Don't break or restyle existing notch features.
- Protocol changes go into `docs/protocol.md` first, then into both apps.
- Test the connection on a real phone: the Android emulator can't see the PC over mDNS.
