# DownloadMaster — project structure

Cross-platform (Windows / macOS / Linux) Avalonia app on .NET 10, a Chrome/Edge extension, regression tests,
and scripts. Long-term plan (native C++ rewrite): [plans/upgrade-plan.md](plans/upgrade-plan.md).

## Repository tree

```
VideoDownloader/
├── DownloadMaster.sln / .slnx       # App + test projects (Debug/Release, Any CPU)
├── Directory.Build.props            # Defaults every project to Release
├── README.md · LICENSE · THIRD_PARTY_LICENSES.md
├── .github/workflows/
│   ├── ci.yml                       # Build + tests on Windows / Linux / macOS, extension check
│   ├── release.yml                  # Tag v* → GitHub Release; push to master → "nightly" release
│   ├── chrome-web-store.yml         # Tagged release → upload the extension to the store (needs a key, see docs)
│   ├── retry-missing-runners.yml    # Repeats jobs GitHub had no free machine for (mostly macOS)
│   └── promote-nightly.yml          # Green nightly (CI + Release passed) → latest release
├── .github/actions/package/         # Packaging steps shared by release.yml (both macOS packages use one machine)
├── src/
│   ├── DownloadMaster/              # The app (see below)
│   ├── DownloadMaster.Cli/          # downloadmaster-cli: get / add / serve / list / pause / resume / cancel / native-host (links the app's UI-free sources)
│   └── browser-extension/           # Chrome / Edge / Brave / Opera extension (Manifest V3)
│       ├── manifest.json · background.js · content.js · overlay.css
│       ├── lib/                     # Browser-mode downloads: HLS / DASH parsers, transfer, AES-128, MP4 joining
│       ├── downloader/              # The tab that downloads HLS / DASH without the app
│       ├── social*.js               # Download button on Instagram and Facebook
│       ├── popup/                   # Extension popup (status, toggles, streams in this tab)
│       └── icons/
├── tests/
│   ├── ImageConversion.Regression/  # 39 image conversion checks
│   ├── Cli.Regression/              # CLI, /d /p /f /n switches, remote server security + headless queue
│   ├── extension/                   # node:test suites for the browser extension
│   └── DownloadEngine.Regression/   # Multi-connection engine checks against a local range server
├── scripts/                         # .bat (Windows) and .sh (Linux / macOS)
│   ├── publish-chrome.mjs           # Chrome Web Store upload, used by chrome-web-store.yml
│   ├── build-extension.mjs          # Chrome and Firefox builds → ship/extension/
│   ├── setup-tools    build    run    test    publish    clean.bat    release-github.bat
│   └── screenshots.ps1              # Regenerates docs/images from the ship build
├── packaging/                       # Installer / package definitions used by release.yml
│   ├── windows/DownloadMaster.iss   # Inno Setup script → per-user -setup.exe
│   ├── docker/Dockerfile            # Headless server image (downloadmaster-cli serve + yt-dlp + FFmpeg)
│   └── linux/downloadmaster.desktop # Menu entry installed by the .deb
├── docs/
│   ├── images/                      # README screenshots
│   ├── plans/upgrade-plan.md
│   ├── STRUCTURE.md · TODO.md · release-notes-template.md
├── ship/                            # Ready-to-run builds from scripts/publish (gitignored)
└── test-output/                     # Test runs and sandboxes (gitignored)
```

## The app — `src/DownloadMaster/`

```
src/DownloadMaster/
├── Program.cs                 # Entry point; hands off to an already running instance
├── App.axaml(.cs)             # Theme + styles, tray icon and menu, local bridge startup
├── MainWindow.axaml(.cs)      # Video / Instagram / Files / Convert tabs and the download queue
├── MainWindow.Queues.cs       # Named queues, per-download limits, idle speed limit, restoring the list
├── Windows/                   # Dialogs
│   ├── DownloadCaughtWindow   # "New download caught" popup (from the extension, clipboard, …)
│   ├── ExtensionInstallWindow # 3-step browser extension installer
│   ├── BatchDownloadWindow    # part_[01-20].rar style batch links
│   ├── QueuesWindow           # Named queues editor (from Settings)
│   ├── SettingsWindow · AboutWindow · InstagramCookiesWindow · FinishCountdownWindow
├── Views/                     # Convert sub-tabs: Video, Image, Audio, Speech
├── Controls/                  # SegmentedProgressBar (per-connection progress)
├── Models/                    # DownloadItem, AppSettings, conversion settings, catalogs
├── Services/
│   ├── Downloads/             # DownloadManager (retry), DownloadSlots (per-queue limits), QueueStore (saved
│   │                          # list), HttpFileDownloadService (multi-connection
│   │                          # engine, dynamic splitting, resume), YtDlpService, SpeedLimiter, checksums
│   ├── Bridge/                # LocalBridgeServer (127.0.0.1:45780), SingleInstance, request models
│   ├── Remote/                # RemoteServer (token-paired page + API, HTTPS on port 45781), certificate, QR, headless host, mini HTTP
│   ├── CommandLine/           # LaunchOptions: /d /p /f /n /s and --url style switches
│   ├── Queue/                 # QueueSet (one QueueScheduler per queue), idle detection, finish actions, categories, batch patterns, clipboard watcher
│   ├── Convert/               # FFmpeg video/audio, Magick.NET images, previews
│   ├── Speech/                # Windows voices, macOS say, Linux espeak-ng / spd-say
│   ├── Instagram/             # Profile browsing, cookies, direct media download
│   ├── Ui/                    # Dialogs, file pickers, open file/folder/URL (cross-platform)
│   ├── Localization/          # Feature string tables (English + Arabic)
│   └── AppPaths · SettingsService · ToolLocator · ThemeService · AutoStartService · BrowserExtensionInstaller
├── Styles/Controls.axaml      # Shared look: Button.primary/secondary, RadioButton.chip, Border.card, tabs
├── Themes/Theme.axaml         # Dark and Light palettes
├── Assets/                    # Icons
└── tools/                     # yt-dlp + Deno + FFmpeg (binaries gitignored; scripts/setup-tools)
```

## How the parts talk

```
 Browser ──extension──▶ 127.0.0.1:45780 (LocalBridgeServer) ──▶ DownloadCaughtWindow ──▶ DownloadManager
                                                                                          ├─ HttpFileDownloadService (files)
 MainWindow tabs / clipboard / batch / tray ───────────────────────────────────────────▶ └─ YtDlpService (videos, pages)
                                                                                               │
                                                                    tools/yt-dlp, tools/ffmpeg ◀┘ (ToolLocator: bundled → PATH → Homebrew)
```

- **Browser downloads**: the extension cancels the browser download and POSTs `/api/v1/download` with cookies,
  referrer and user agent. The app shows the caught popup; the item carries those headers on every request.
- **Videos**: the extension's video button posts `/api/v1/media-stream` (a sniffed HLS / DASH / MP4 stream, or the
  page itself) → yt-dlp, which gets the headers through its standard input (never on the command line), or the file
  engine for plain MP4.
- **Who may connect**: `ExtensionTrust` knows the store id and the unpacked copy in the data folder; any other extension
  gets 403 until the user allows it (`AllowedExtensions` in the settings).
- **Files engine**: probe (`Range: bytes=0-0`) → N segments → finished connections split the largest remaining
  segment → state saved about every second to `file-downloads/<id>.json` → `.part` renamed when complete (never over
  another file) → web mark (`WebFileMark`) → SHA-256. `DownloadHttp` follows redirects itself, so cookies and login
  headers stay with their site, and ends connections that go silent.
- **Archives**: `ExtractionBudget` counts the bytes written and stops at 500 times the archive size (from 10 GB on) or
  when the disk is nearly full.
- **Remote control**: `RemoteServer` (off by default, port 45781) serves the phone page and a Bearer-token API.
  The desktop app is the host (`MainWindow.Remote.cs`, UI thread); `downloadmaster-cli serve` uses
  `ManagerRemoteHost` (no UI) plus the same local bridge for the extension.
- **HTTPS**: `RemoteServer` tells TLS from plain HTTP by the first byte, so both use one port. With a certificate,
  other devices are redirected (page) or refused (API) over plain HTTP; loopback may keep using it.
- **Queues**: `QueueSet` decides *when* an item may start (daily windows), `DownloadManager` + `DownloadSlots` *how many*
  run per queue. Limits stack: global, queue and per-download `SpeedLimiter`; yt-dlp gets the lowest at start.
- **Native messaging** (optional): browser → `downloadmaster-cli` (started with the extension's origin as argument) →
  the same bridge on 45780. Relays only the extension's own routes, never `/activate`.
- **Command line**: `downloadmaster-cli get` drives `DownloadManager` directly; `add` and the app's `/d … /n`
  switches go through `/api/v1/activate` on the bridge (or the remote API when only a server runs).
- **New versions**: `release.yml` builds the run number into the programs (`BuildNumber`) and publishes it in `version.json`;
  `AppUpdateChecker` compares the two once a day. Builds made by hand have number 0 and never ask.
  `AppUpdater` downloads the setup program into `updates/` in the data folder, checks it against `SHA256SUMS.txt` (which
  also lists `version.json`, so both are from one build) and runs it with `/SILENT /relaunch=1`.
  With the same tool set it takes the small `-update.exe` (no yt-dlp, FFmpeg). Raise `packaging/toolset.txt` when the
  app needs newer tools, or now and then for their security fixes: everybody then gets the full setup once.
- **Unexpected errors**: `CrashLog` writes them to `logs/` (newest 10, addresses shortened); an error in a window is
  shown and the app goes on, unless they keep coming.
- **Expired links**: HTTP 403/410 keeps the `.part`; catching the same file again offers to continue it.

## Data and settings

`AppPaths.DataDir` = `%AppData%\DownloadMaster` (Windows) or `~/.config/DownloadMaster` (macOS / Linux), or
`$DOWNLOADMASTER_DATA_DIR` when set (tests and `scripts\run.bat --sandbox` use `test-output/`).

**Portable mode:** when a file named `DownloadMaster.portable` sits next to the executable
(`AppContext.BaseDirectory`), `DataDir` is `<exe dir>/data` and `AppPaths.IsPortable` is true. The environment
variable still wins over the marker. Only the data folder moves; the default download folder does not. The
`-portable.zip` release and `scripts/publish --portable` ship the marker; the installer and `.deb` never do.

| File | Purpose |
|------|---------|
| `settings.json` | Save folder, theme, language, connections, tray, scheduler, interception, categories |
| `file-downloads/*.json` | Resume state per direct-file download |
| `queue.json` / `server-queue.json` | Unfinished downloads of the app / list of the headless server (no cookies or headers) |
| `remote-certificate.pfx` | Self-signed certificate and private key for remote access |
| `native-host/` | Native messaging manifests (Windows) |
| `tools/yt-dlp-<version>` | yt-dlp updates (the newest and the one before); used when newer than the bundled one |
| `instagram-cookies.txt` | Saved Instagram session (never committed) |
| `browser-extension/` | Copy of the extension that the browser loads ("Load unpacked") |

## External programs

| Program | Role |
|---------|------|
| `tools/yt-dlp(.exe)`, `yt-dlp.version` | Video metadata and downloads, browser cookie export; `YtDlpUpdater` puts newer versions into the data folder |
| `tools/deno(.exe)` | Runs YouTube's player code for yt-dlp (`--js-runtimes`), without file or network access. Not in the Windows packages: `DenoInstaller` downloads it into the data folder for the first YouTube link and renews it every two months |
| `tools/ffmpeg/ffmpeg(.exe)`, `ffprobe(.exe)` | Merging, Convert tabs, probing |
| `say` / `espeak-ng` / `spd-say` | Speech tab on macOS / Linux |

## Scripts

| Script | Steps |
|--------|-------|
| `scripts/setup-tools` | Download yt-dlp, Deno and FFmpeg into `src/DownloadMaster/tools/` |
| `scripts/build` | `dotnet build -c Release` |
| `scripts/run` | Build, then start (`--sandbox` = data in `test-output/sandbox`) |
| `scripts/test` | `dotnet run` every project in `tests/` with a sandbox data folder |
| `scripts/publish` | Self-contained single-file publish → `ship/<rid>/` with `tools/` and `browser-extension/`, plus `downloadmaster-cli` when `src/DownloadMaster.Cli` exists; `--portable` adds the portable marker |
| `scripts/clean.bat` | Delete `bin/`, `obj/`, `test-output/` and the app builds in `ship/` |
| `scripts/release-github.bat` | Local win-x64 release upload (fallback; prefer tagging) |
| `scripts/screenshots.ps1` | Run the ship build sandboxed and capture `docs/images/*.png` |

## Release formats

`release.yml` builds every platform on GitHub-hosted runners. `<tag>` is `vX.Y.Z`, or `nightly` for the rolling
pre-release. Every file is listed in `SHA256SUMS.txt`.

| File | Built with | Contents |
|------|-----------|----------|
| `DownloadMaster-<tag>-win-x64.zip` | 7-Zip | App folder: `DownloadMaster.exe`, `tools/`, `browser-extension/` |
| `DownloadMaster-<tag>-win-x64-portable.zip` | 7-Zip | Same files plus the `DownloadMaster.portable` marker |
| `DownloadMaster-<tag>-win-x64-setup.exe` | Inno Setup (`packaging/windows/DownloadMaster.iss`) | Per-user install to `%LocalAppData%\Programs\DownloadMaster`: Start menu entry, optional desktop shortcut, optional user-PATH entry for `downloadmaster-cli`, uninstaller; closes a running copy first |
| `DownloadMaster-<tag>-linux-x64.tar.gz` | tar | App folder plus `downloadmaster.png` |
| `DownloadMaster-<tag>-linux-x64.deb` | dpkg-deb | `/opt/downloadmaster`, `/usr/bin/downloadmaster` (+ `downloadmaster-cli`), menu entry and icon; tag versions become Debian versions (`2.0.0-nightly.5` → `2.0.0~nightly.5`) |
| `DownloadMaster-<tag>-osx-arm64.zip` / `-osx-x64.zip` | ditto | Ad-hoc signed `DownloadMaster.app` (tools in `Contents/MacOS/tools`) + README |
| `DownloadMaster-<tag>-osx-arm64.dmg` / `-osx-x64.dmg` | hdiutil (UDZO) | The same `.app` with an Applications shortcut |
| `DownloadMaster-<tag>-browser-extension.zip` | zip | The extension, with the version of its own `manifest.json` |
| `DownloadMaster-<tag>-browser-extension-firefox.zip` | zip | The Firefox build (unsigned) |

The command-line tool (`src/DownloadMaster.Cli`, `downloadmaster-cli`) is published next to the app in every
package when that project exists. None of the packages are signed with a paid certificate.

## Release checklist

- [ ] `scripts\test.bat` (or `scripts/test.sh`) passes
- [ ] Update **What's new** in `docs/release-notes-template.md`
- [ ] `git tag vX.Y.Z && git push origin vX.Y.Z` — GitHub Actions builds every platform and publishes
- [ ] Never commit `bin/`, `obj/`, `ship/`, `test-output/`, or tool binaries
