**Last updated:** {{DATE}}

## DownloadMaster {{VERSION}}

### What's new

#### New versions

- The app tells you when a new version is out, with a button to the download page (Settings can turn it off)

- Unexpected errors are written to a file on your computer (About → *Error reports*); nothing is sent

#### Updates

- The installed Windows version updates itself: *Update now* in the notice, or *About* → *Check for updates*. Most
  updates are small, because the tools (yt-dlp, FFmpeg) stay
- The Windows packages are much smaller: FFmpeg and FFprobe share their files, and so do the app and the command-line tool

#### Instagram

- The Instagram tab needs no cookies with the extension in Chrome, Edge or Brave, also for single stories and highlights;
  the cookie buttons moved into their own section for Firefox
- The extension installs from the Chrome Web Store

#### Video sites

- yt-dlp updates itself once a day, so video sites keep working; Settings → *Video sites (yt-dlp)* or
  `downloadmaster-cli update-yt-dlp` does it at once
- Deno, which yt-dlp needs for YouTube, is included (on Windows it is downloaded for the first YouTube link)

#### Fixes and security

- Downloads no longer hang when the connection goes silent: the app reconnects and continues
- Updating with the installer works while DownloadMaster is in the tray, and the app no longer holds up a Windows shutdown
- MP3, MKV and WebM now work for video downloads; before, the choice had no effect
- A finished download is never lost when a file with the same name appeared meanwhile
- Titles with `%` or `$` keep their name
- Your browser's cookies stay with the site they belong to, and off the command line of yt-dlp
- Downloaded programs carry Windows' "from the internet" mark, so SmartScreen checks them
- Archives that unpack to a suspicious size or would fill the disk are stopped
- The app shows the extension as connected again, and "Sync from browser" no longer calls it too old
- Only the DownloadMaster extension may connect to the app; it asks once about any other

#### Queues, limits and remote access

- Named queues with their own number of downloads, speed limit and daily window; a queue for new videos
- Speed limit per download, and a global limit that lifts itself while you are away from the computer
- Unfinished downloads come back after a restart, in the app and in the headless server
- Remote access over HTTPS with a QR code for pairing
- `downloadmaster-cli`: `get` continues a partial download, new `pause` / `resume` / `cancel`, Docker image
- Fixed: cancelled videos kept downloading in the background, cancelled waiting downloads started anyway, changing
  "Max concurrent downloads" needed a restart, parallel video downloads could open the wrong file

#### Browser extension 2.4.3

- Download button on Instagram and Facebook photos, videos, reels and stories, no app needed
- Downloads HLS and DASH videos without the desktop app: choose the quality, get one `.mp4`
- Right-click menu, a Firefox build, and an optional native helper when `127.0.0.1` is blocked
- Fixed: a specially made playlist could freeze the download tab; lost or stale video entries, downloads left paused when the browser stopped the extension mid hand-over

#### Cross-platform — Windows, macOS and Linux

- New Avalonia UI runs on Windows 10+, macOS (Apple Silicon and Intel) and Linux x64
- Release packages are built and published automatically by GitHub Actions
- Standalone: one executable plus `tools/` (yt-dlp + FFmpeg) and `browser-extension/` — nothing else to install

#### Browser extension (Chrome, Edge, Brave, Opera)

- Catches browser downloads and hands them to DownloadMaster with your cookies, referrer and user agent
- "New download caught" window, even while the app is in the tray
- Download button on videos: send the page (best quality) or a detected HLS / DASH / MP4 stream
- Install it from the app: tray menu → **Install browser extension…**

#### IDM-style download engine

- Dynamic segment splitting across up to 16 connections, with a per-connection progress bar
- Crash-safe resume, refresh an expired link from the browser, global speed limiter, SHA-256 after download
- Batch downloads (`part_[01-20].rar`), category folders, scheduler, clipboard monitor
- "When all downloads finish": sleep, shut down or quit

#### App

- Closes to the tray / menu bar; single instance; optional start with the OS
- Convert tabs gained every MediaConvertor feature (folder batches, PNG palette tuning, texture keying, ringtone/AMR fixes, cancel)

### Downloads

| Platform | File |
|----------|------|
| Windows 10/11 x64 — installer | `DownloadMaster-{{VERSION}}-win-x64-setup.exe` |
| Windows 10/11 x64 — zip | `DownloadMaster-{{VERSION}}-win-x64.zip` |
| Windows 10/11 x64 — portable | `DownloadMaster-{{VERSION}}-win-x64-portable.zip` |
| macOS Apple Silicon (M1+) | `DownloadMaster-{{VERSION}}-osx-arm64.dmg` or `DownloadMaster-{{VERSION}}-osx-arm64.zip` |
| macOS Intel | `DownloadMaster-{{VERSION}}-osx-x64.dmg` or `DownloadMaster-{{VERSION}}-osx-x64.zip` |
| Linux x64 — Debian / Ubuntu | `DownloadMaster-{{VERSION}}-linux-x64.deb` |
| Linux x64 — any distribution | `DownloadMaster-{{VERSION}}-linux-x64.tar.gz` |
| Browser extension | `DownloadMaster-{{VERSION}}-browser-extension.zip` (also bundled with the app) |
| Firefox extension (unsigned) | `DownloadMaster-{{VERSION}}-browser-extension-firefox.zip` |

`SHA256SUMS.txt` lists checksums for every file. No .NET runtime is required.

### Install

- **Windows** — run the `-setup.exe` (per-user install, no administrator rights; optional desktop shortcut and `downloadmaster-cli` on PATH), or extract the zip and run `DownloadMaster.exe`. The `-portable.zip` keeps settings and download state in a `data` folder next to the app instead of your profile.
- **macOS** — open the `.dmg` (or unzip the `.zip`) and drag `DownloadMaster.app` to Applications. The app is not notarized: the first time, right-click → **Open** (macOS 15+: **System Settings → Privacy & Security → Open Anyway**), or run `xattr -dr com.apple.quarantine /Applications/DownloadMaster.app`. If FFmpeg is reported missing: `brew install ffmpeg yt-dlp`.
- **Linux (Debian / Ubuntu)** — `sudo apt install ./DownloadMaster-{{VERSION}}-linux-x64.deb`, then start DownloadMaster from the app menu or run `downloadmaster`.
- **Linux (other)** — `tar -xzf DownloadMaster-{{VERSION}}-linux-x64.tar.gz` and run `./DownloadMaster` inside the extracted folder.

Bundled **yt-dlp** and **FFmpeg** are included under `tools/`.
