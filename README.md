# DownloadMaster

[![Release](https://img.shields.io/github/v/release/mothannakhzaleh/DownloadMaster?label=latest)](https://github.com/mothannakhzaleh/DownloadMaster/releases)
[![CI](https://github.com/mothannakhzaleh/DownloadMaster/actions/workflows/ci.yml/badge.svg)](https://github.com/mothannakhzaleh/DownloadMaster/actions/workflows/ci.yml)
[![Release build](https://github.com/mothannakhzaleh/DownloadMaster/actions/workflows/release.yml/badge.svg)](https://github.com/mothannakhzaleh/DownloadMaster/actions/workflows/release.yml)

An IDM-style download manager and media converter for **Windows, macOS and Linux**. Downloads videos from
1000+ sites (yt-dlp), Instagram profiles, and direct files over multiple connections; catches downloads and
videos straight from your browser with an extension that also works on its own; converts video, images, audio and text-to-speech.
Ships as one standalone app — nothing else to install.

---

## Screenshots

| Video downloads | Files + download queue |
|-----------------|------------------------|
| ![Video tab](docs/images/main-video.png) | ![Download queue](docs/images/download-queue.png) |

| Caught from the browser | Browser extension setup |
|-------------------------|-------------------------|
| ![New download caught](docs/images/browser-download-caught.png) | ![Install browser extension](docs/images/extension-installer.png) |

| Instagram | Files |
|-----------|-------|
| ![Instagram tab](docs/images/main-instagram.png) | ![Files tab](docs/images/main-files.png) |

| Video Convert | Image Convert |
|---------------|---------------|
| ![Video Convert](docs/images/convert-video.png) | ![Image Convert](docs/images/convert-image.png) |

| Audio Convert | Speech |
|---------------|--------|
| ![Audio Convert](docs/images/convert-audio.png) | ![Speech](docs/images/convert-speech.png) |

| Settings | Light theme |
|----------|-------------|
| ![Settings](docs/images/settings.png) | ![Light theme](docs/images/main-video-light.png) |

Screenshots are generated from the real app by [`scripts/screenshots.ps1`](scripts/screenshots.ps1).

---

## Features

### Browser extension (Chrome, Edge, Brave, Opera)
- **Catches browser downloads** and hands them to the app with your **cookies, referrer and user agent** — logged-in downloads just work, no cookie copying
- **"New download caught"** window pops up on top of the browser, even while the app sits in the tray
- **Download button on videos** — hover a video to send the page (yt-dlp, best quality) or a detected **HLS / DASH / MP4** stream
- **Refresh download address** — if a link expired, start it again in the browser and the app continues the old `.part` file
- **Works without the desktop app**: direct files, and **HLS / DASH** videos with a quality choice, parallel parts and AES-128, joined into one `.mp4` (or `.ts`) in the browser. DRM-protected and live streams are refused; downloading a whole page (yt-dlp) needs the app
- **Instagram and Facebook button** (no app needed): hover a photo, video, reel or story to save it in the largest loaded size, the whole post, or all loaded stories
- **Right-click** a link, video, audio or image → *Download with DownloadMaster*
- **Firefox** build (new, not yet tried in Firefox itself)
- **Install from the app**: tray menu or Settings → *Browser extension…* (see [src/browser-extension/README.md](src/browser-extension/README.md))

### Files (IDM-style engine)
- Direct http/https links and public **Google Drive** links
- **Up to 32 connections** (16 in the app's menus, 32 with the command line) with **dynamic segment splitting** — finished connections take over the slowest part
- **Per-connection progress bar**, pause / resume, crash-safe resume (state saved every second)
- **Speed limits**: global (tray: Unlimited / 2 MB/s / 500 KB/s), per queue and per download (*⋯* on the download); the global one can lift itself while you are away from the computer
- **SHA-256** shown after each download (*Copy SHA-256*)
- **Batch download** with patterns like `https://example.com/part_[01-20].rar`, `img_[a-f].jpg`, `[1-100:5]`
- **Category folders** (optional): Video, Music, Programs, Compressed, Documents, Images, Other
- **Extract archives when done** (optional): `.zip` and `.tar(.gz)` built in; `.7z`, `.rar`, `.tar.xz` and split / multi-part sets (`.part1.rar`, `.r00`, `.7z.001`) with 7-Zip, once every part is downloaded; safe against entries that escape the folder, "zip bombs" and a full disk; can delete the archive afterwards
- **Antivirus scan after download** (optional): Windows Defender on Windows, ClamAV (`clamscan`) on macOS / Linux; a threat is flagged in the list and the file is kept
- **Marked as downloaded from the internet** on Windows, like in a browser, so SmartScreen checks programs before they run (also those unpacked from an archive)
- **Your login stays with its site**: cookies are not sent along when a link redirects to another site
- A connection that goes silent for a minute is replaced and the download continues

### Video (yt-dlp)
- YouTube, X/Twitter and 1000+ sites · fetch preview with auto-detected quality and format
- **MP4, MKV, WebM or MP3**: MP3 extracts the audio; WebM only where the site offers it (otherwise the site's own type is kept)
- **Updates itself** (installed Windows version): a notice offers a new version; one click downloads it from GitHub, compares its checksum, and *Restart and install* replaces the old one. *About* → *Check for updates* looks at once. The portable version, macOS and Linux get the download page
- **yt-dlp stays up to date by itself**: checked once a day against its official GitHub releases, verified by checksum, kept in the data folder; turn it off or update at once in Settings, or with `downloadmaster-cli update-yt-dlp`
- Playlists · progress, speed and ETA · **Open folder** and **Play** when done

### Instagram
- Download a **post / reel / story / highlight** link, or browse a **profile** (stories, highlights, posts) with thumbnails
- **No cookies needed** with the browser extension (2.1.0+) in Chrome / Edge / Brave: the app opens the page in your logged-in browser and the extension passes on what Instagram shows there; keep that tab visible while it reads a profile. Reading stories can show you as a viewer
- For a single photo or video, the extension's own Download button on instagram.com is enough; no app needed
- Carousel & highlight rows — one item or the whole batch
- Firefox, or without the extension: cookies, synced from the browser or pasted from DevTools

### Queue & automation
- **Named queues** (Settings → *Download queues…*): each with its own number of downloads at once, speed limit and daily window; choose one for new videos, move downloads with *⋯*
- **Scheduler**: start downloads at / pause downloads at a time of day
- **The list survives a restart**: unfinished downloads come back stopped, ready to resume; scheduled ones wait for their window. Browser cookies are never written to disk, so a download that needs your login asks you to start it again in the browser and then continues the same file
- **When all downloads finish**: nothing, sleep, shut down or quit (60-second countdown with Cancel)
- **New version notice**: once a day the app looks at the latest GitHub release and shows a small notice with a download button (nothing is installed by itself; turn it off in Settings)
- **Error reports** stay on your computer: unexpected errors are written to `logs/` in the data folder (About → *Error reports*), without tokens from addresses or your user name
- **Clipboard monitor**: copy a download link → the "download caught" window opens
- **Start with the OS** in the tray (Windows, macOS, Linux)

### Convert
- **Video** — convert format, optimize in place, **GIF**, **frame textures**; resolution presets; cancel
- **Image** — single image or **folder batch** (subfolders); PNG, JPEG, WebP, BMP, TIFF, GIF, TGA, DDS; optimize, PNG palette + dither, resize filters, colour depth, extension filters, transparent-pink texture keying, parallel conversion, live per-file results
- **Audio** — MP3, WAV, M4A, FLAC, OGG, MP2, AMR, iPhone ringtone (M4R); quality presets; extract audio from video
- **Speech** — text-to-speech with system voices (Windows voices, macOS `say`, Linux `espeak-ng`); export WAV / MP3 / M4A

### App
- **Windows, macOS and Linux** (Avalonia UI) · dark / light themes · English + Arabic (RTL)
- **Closes to the tray / menu bar** instead of quitting: open, add URL from clipboard, browser interception on/off, install extension, speed limit, pause/resume all, exit; the first time, a short notice says it is still running there
- **Single instance** — launching again (or with a URL) hands over to the running app
- Local bridge for the extension on `127.0.0.1:45780` (loopback only, extension origins only; you confirm every caught download)
- **Standalone** release: .NET is included (one executable on macOS and Linux, a folder on Windows), plus `tools/` (yt-dlp + FFmpeg, and Deno on macOS and Linux) and `browser-extension/`. On Windows, Deno is downloaded once when a YouTube link is first used

---

## Download & install

Open [Releases](https://github.com/mothannakhzaleh/DownloadMaster/releases) and download the file for your system:

| System | File | Run |
|--------|------|-----|
| Windows x64 — installer | `DownloadMaster-v*-win-x64-setup.exe` | Run it: installs for your user only (no administrator rights) to `%LocalAppData%\Programs\DownloadMaster`, with a Start menu entry and an uninstaller |
| Windows x64 — zip | `DownloadMaster-v*-win-x64.zip` | Extract anywhere, run `DownloadMaster.exe` |
| Windows x64 — portable | `DownloadMaster-v*-win-x64-portable.zip` | Extract anywhere (e.g. a USB drive), run `DownloadMaster.exe` — settings stay in the `data` folder next to it |
| macOS Apple Silicon | `DownloadMaster-v*-osx-arm64.dmg` (or `.zip`) | Open, drag `DownloadMaster.app` to Applications |
| macOS Intel | `DownloadMaster-v*-osx-x64.dmg` (or `.zip`) | Open, drag `DownloadMaster.app` to Applications |
| Debian / Ubuntu x64 | `DownloadMaster-v*-linux-x64.deb` | `sudo apt install ./DownloadMaster-v*-linux-x64.deb`, then start it from the app menu or run `downloadmaster` |
| Linux x64 (any) | `DownloadMaster-v*-linux-x64.tar.gz` | `tar -xzf DownloadMaster-v*-linux-x64.tar.gz`, then `./DownloadMaster` |
| Browser extension | `DownloadMaster-v*-browser-extension.zip` | Also bundled with the app — use *Install browser extension…* |
| Firefox extension | `DownloadMaster-v*-browser-extension-firefox.zip` | Not signed yet: load it from `about:debugging` → *Load Temporary Add-on* |

Nothing else to install: each package contains the app, **yt-dlp**, **FFmpeg** and the browser extension.

- **Installer options:** a desktop shortcut, and *Add the command-line tool to PATH* (your user PATH only; shown
  when the build includes `downloadmaster-cli`). Uninstall from **Settings → Apps**; your settings in
  `%AppData%\DownloadMaster` are kept.
- **Portable mode:** any copy of the app becomes portable when a file named `DownloadMaster.portable` sits next to
  the executable — settings, resume state and the extension copy then live in `data/` beside it instead of your
  profile. Delete the file to go back. (`DOWNLOADMASTER_DATA_DIR`, when set, still takes precedence.)
- **Debian package:** installs to `/opt/downloadmaster` with `downloadmaster` (and `downloadmaster-cli`, when
  included) in `/usr/bin`. Remove with `sudo apt remove downloadmaster`.

**Latest build:** the [`nightly` release](https://github.com/mothannakhzaleh/DownloadMaster/releases/tag/nightly) is rebuilt on every push to `master` with the same standalone packages (`DownloadMaster-nightly-*`) and becomes the **latest release** as soon as all tests pass on Windows, Linux and macOS. It always holds only the newest build.
`SHA256SUMS.txt` on the release page lists checksums.

**Install the browser extension:** get it from the [Chrome Web Store](https://chromewebstore.google.com/detail/onpmbmmjfhephefdnallpnmhhkbdgkin)
(Chrome, Edge, Brave and other Chromium browsers), or right-click the tray icon → **Install browser extension…**, which also
explains how to load it from a folder. An extension the app does not know (Firefox, or a copy loaded from a folder of your
own) has to be allowed once in the app.

#### macOS: first launch (unsigned app)

The macOS app is not signed or notarized, so Gatekeeper blocks the first launch. Right-click
`DownloadMaster.app` → **Open** (macOS 15+: **System Settings → Privacy & Security → Open Anyway**), or:

```bash
xattr -dr com.apple.quarantine /Applications/DownloadMaster.app
```

If FFmpeg is reported missing on macOS: `brew install ffmpeg yt-dlp`.

### Command line

Every package includes `downloadmaster-cli` (next to the app; on PATH with the installer option or the `.deb`):

```bash
downloadmaster-cli get https://example.com/file.iso -o ~/Downloads        # download now, prints the saved path
downloadmaster-cli get "https://www.youtube.com/watch?v=…" --quality 720p   # video pages go through yt-dlp
downloadmaster-cli add https://example.com/file.zip                        # hand over to the running app
downloadmaster-cli serve --network                                          # headless server + phone page
downloadmaster-cli list                                                     # downloads of a running server
downloadmaster-cli pause 3f2a91bc                                           # or resume / cancel, with an id from list
```

`get` options: `-o` folder, `-n` file name, `-c` connections, `-l` speed limit (KB/s), `-H "Cookie: …"`, `--video`,
`--quality`, `--format`, `--sha256`, `-q`. Running the same `get` again continues an unfinished file in that folder
(`--restart` starts over). Exit codes: `0` ok, `1` failed, `2` bad arguments, `3` app/server not
reachable, `130` cancelled (Ctrl+C keeps the partial file). Run `downloadmaster-cli --help` for everything.

The app itself also accepts the classic download-manager switches, so other programs can hand over links:
`DownloadMaster /d <url> [/p <folder>] [/f <file name>] [/n]` (`/n` = start without the confirmation window) and
`DownloadMaster /s` (resume all). A second launch passes them to the running instance.

`downloadmaster-cli native-host install` registers a helper the browser extension can use when the browser or a
security program blocks its connection to `127.0.0.1`. Extension not installed from the app's own folder? Add
`--extension-id <id>` with the id from the browser's extensions page. `native-host uninstall` removes it.

### Remote control (phone, other computers, headless server)

- **From the desktop app:** Settings → **Remote access** → turn it on (optionally *on my home network*). Scan the
  QR code or open the pairing link on your phone: a page to add links and watch, pause, resume or cancel downloads.
- **Without a desktop** (NAS, server, spare PC): `downloadmaster-cli serve --network` runs the same queue, the
  phone page and the browser-extension bridge without a window. It prints the pairing link; `--new-token` unpairs
  every device. Stop it with Ctrl+C or `SIGTERM` (works under systemd / Docker / launchd). Its list is kept in the
  data folder: after a restart or crash, interrupted downloads continue and paused ones stay paused. The server uses
  the queues' limits but not their daily windows.
- **Security:** off by default; every API call needs the pairing token (wrong tokens lock the client out for two
  minutes); remote clients can only save inside the save folder and never see local paths. Keep the pairing link private.
- **HTTPS** is on for new installations, with a certificate this computer makes itself. The phone warns once: compare
  the fingerprint shown next to the link, then continue. Plain HTTP then only works on the computer itself. If you
  already used remote access before HTTPS existed, it stays off until you turn on *Encrypt the connection* (paired
  devices must open the new link). `serve --https` / `--http` overrides the setting. To reach an HTTPS server from
  another computer: `downloadmaster-cli list --server nas:45781 --token … --fingerprint …`
  (type `http://nas:45781` for a server without HTTPS).
- **API** (`Authorization: Bearer <token>`, default port `45781`): `GET /api/v1/downloads`,
  `POST /api/v1/downloads {url, folder?, name?, video?}`, `POST /api/v1/downloads/{id}/pause|resume|cancel`,
  `DELETE /api/v1/downloads/{id}`, `GET /api/v1/info`.

### Docker

The headless server with yt-dlp and FFmpeg inside (amd64 and arm64):

```bash
docker build -f packaging/docker/Dockerfile -t downloadmaster .
docker run -d --name downloadmaster -p 45781:45781 \
  -v downloadmaster-data:/data -v downloadmaster-files:/downloads \
  downloadmaster serve --network -o /downloads --link-host 192.168.1.5:45781   # your server's address
docker logs downloadmaster                                                      # pairing link and fingerprint
```

`/data` holds the settings, pairing token, certificate and list; `/downloads` the files. The program runs as user id
1654; a host folder mounted instead of a volume must be writable for it (or add `--user "$(id -u):$(id -g)"`).
Behind a reverse proxy on the same computer every visitor looks local: let the proxy speak HTTPS to the server and
keep the pairing link private. yt-dlp updates itself inside `/data`; rebuild with `--pull --no-cache` now and then for
the rest.

### Requirements

| | Windows | macOS | Linux |
|---|---------|-------|-------|
| Run | Windows 10/11 x64 | macOS 14+ | x64 desktop (X11 / XWayland), e.g. Ubuntu 22.04+ |
| Speech (optional) | built in | built in (`say`) | `sudo apt install espeak-ng` |
| Tray icon | built in | menu bar | KDE / XFCE built in; GNOME needs the AppIndicator extension |

---

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
(`winget install Microsoft.DotNet.SDK.10`, `brew install --cask dotnet-sdk`, or `sudo apt install dotnet-sdk-10.0`).

```bash
git clone https://github.com/mothannakhzaleh/DownloadMaster.git
cd DownloadMaster
```

All scripts live in [`scripts/`](scripts/) (`.bat` for Windows, `.sh` for Linux / macOS):

| Script | Purpose |
|--------|---------|
| `setup-tools` | Download yt-dlp + Deno + FFmpeg into `src/DownloadMaster/tools/` (once) |
| `build` | Build Release → `src/DownloadMaster/bin/Release/net10.0/` |
| `run` | Build and start the app (`run.bat --sandbox` keeps settings and downloads in `test-output/`) |
| `test` | Run every regression test project in `tests/` (writes only to `test-output/`) |
| `publish` | **Ready-to-run build in `ship/<rid>/`** — single exe + `tools/` + `browser-extension/` |
| `build-extension.mjs` | `node scripts/build-extension.mjs` → Chrome and Firefox builds in `ship/extension/` |
| `clean.bat` | Remove `bin/`, `obj/`, `test-output/` and the app builds in `ship/` |
| `release-github.bat` | Local Windows-only release upload (the normal path is GitHub Actions, below) |
| `screenshots.ps1` | Regenerate the README screenshots from the `ship` build |

Windows:

```bat
scripts\setup-tools.bat
scripts\run.bat
scripts\publish.bat
```

Linux / macOS:

```bash
scripts/setup-tools.sh
scripts/run.sh
scripts/publish.sh          # RID defaults to this machine, e.g. linux-x64 or osx-arm64
```

`ship/` after `scripts\publish.bat`:

```
ship/win-x64/
├── DownloadMaster.exe        ← single file, .NET runtime included
├── tools/                    ← yt-dlp + Deno (YouTube) + FFmpeg
├── browser-extension/        ← installed from the app's tray menu
├── LICENSE
└── THIRD_PARTY_LICENSES.md
```

Copy that folder anywhere and run `DownloadMaster.exe`. Open `DownloadMaster.sln` / `.slnx` in Visual Studio,
Rider or VS Code (C# Dev Kit) to develop.

---

## CI / CD (GitHub Actions)

Official builds run on **GitHub-hosted runners**, not your machine.

| Workflow | Trigger | What it does |
|----------|---------|--------------|
| [`ci.yml`](.github/workflows/ci.yml) | Every push and pull request | Builds on Windows, Linux and macOS; runs the image and download-engine regression tests; checks the browser extension; builds and tries the Docker image; uploads a 7-day build artifact |
| [`release.yml`](.github/workflows/release.yml) — nightly | Every push to `master` (code changes) | Same packages as a release, published to the single `nightly` release (replaced each time; a pre-release until green) |
| [`promote-nightly.yml`](.github/workflows/promote-nightly.yml) | CI or Release finished on `master` | Marks the nightly as the latest release once CI and Release both passed for its commit |
| [`release.yml`](.github/workflows/release.yml) — release | Push of a `v*` tag (or manual run) | Standalone builds for `win-x64`, `linux-x64`, `osx-arm64`, `osx-x64` with yt-dlp + FFmpeg, macOS `.app`, the extension zip, checksums, and the GitHub Release |
| [`chrome-web-store.yml`](.github/workflows/chrome-web-store.yml) | After a tagged release, or manual run | Uploads the extension to the Chrome Web Store and sends it to review; skipped until [set up](docs/chrome-web-store.md#automatic-upload-from-github) |
| [`retry-missing-runners.yml`](.github/workflows/retry-missing-runners.yml) | CI or Release did not finish on a push | Repeats jobs that never got a machine from GitHub, up to three times; real failures are left alone |

Cut a release:

```bash
git tag v2.0.0
git push origin v2.0.0
```

The version comes from the tag (`v2.0.0` → `2.0.0`); tags like `v2.1.0-beta.1` become pre-releases. Release notes
come from [`docs/release-notes-template.md`](docs/release-notes-template.md) plus GitHub's generated changelog.

---

## Settings & data

| OS | Folder |
|----|--------|
| Windows | `%AppData%\DownloadMaster\` |
| macOS / Linux | `~/.config/DownloadMaster/` |

Holds `settings.json`, the unfinished downloads (`queue.json`, `server-queue.json`), download resume state (`file-downloads/`),
the remote-access certificate (`remote-certificate.pfx`, private), Instagram cookies (`instagram-cookies.txt`, never
committed), newer versions of yt-dlp (`tools/`), error reports (`logs/`) and the installed copy of the browser extension. Set `DOWNLOADMASTER_DATA_DIR` to use another folder
(the test scripts use `test-output/`).

---

## Repository layout

```
├── src/
│   ├── DownloadMaster/       Avalonia app (.NET 10) — see docs/STRUCTURE.md
│   └── browser-extension/    Chrome / Edge MV3 extension
├── tests/                    ImageConversion, DownloadEngine and Cli regressions, extension tests
├── packaging/                Windows installer, Linux menu entry, Docker image
├── scripts/                  build / run / test / publish / setup-tools / release (.bat + .sh)
├── docs/
│   ├── images/               README screenshots
│   ├── plans/upgrade-plan.md Long-term plan (native C++ rewrite)
│   ├── STRUCTURE.md          Architecture and folder guide
│   └── release-notes-template.md
├── .github/workflows/        ci.yml, release.yml
├── ship/                     Ready-to-run builds (gitignored)
└── test-output/              Test runs and sandboxes (gitignored)
```

---

## Author & license

**Copyright © 2026 [mothannakh](https://github.com/mothannakhzaleh/DownloadMaster)** ·
[satisfy.live](https://satisfy.live/) · [YouTube @ToPSourceDevelopment](https://www.youtube.com/@ToPSourceDevelopment)

| What | License |
|------|---------|
| DownloadMaster source code | [MIT License](LICENSE) |
| yt-dlp, FFmpeg (GPL builds), .NET, Avalonia, Magick.NET, … | See [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md) |

Pull requests are welcome; contributions are licensed under the same MIT License.

## Disclaimer

Use DownloadMaster responsibly and only for content you have the right to download. The author is not responsible
for misuse of this software or for third-party site terms of service.
