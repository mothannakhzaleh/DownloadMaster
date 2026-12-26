# DownloadMaster — future work

Open items, roughly in priority order. Long-term plan: [plans/upgrade-plan.md](plans/upgrade-plan.md).
Done items are removed; see the git history and README for what already ships.

## Next up

### App
- Update yt-dlp from inside the app (it stays at the version the package was built with, and sites change every few
  weeks), and tell users about new app versions.
- yt-dlp needs a JavaScript runtime for all YouTube formats (it warns today): bundle one, such as Deno.
- Write a crash log.

### Verify on real systems
- **Status:** CI builds and tests pass on Windows, Linux and macOS; nobody has run the packages by hand yet.
- Launch the macOS `.dmg` / `.app` (Apple Silicon and Intel) and the Linux `.deb` / `.tar.gz` on a desktop.
- Install the Windows setup `.exe` (per-user), check the PATH option for `downloadmaster-cli`, uninstall.
- Load the extension in Chrome / Edge with **Load unpacked** and catch a real download and a video;
  with the app closed, download an HLS and a DASH video.
- Open the remote-control page on a phone over Wi-Fi: scan the QR code, accept the certificate (Windows asks to allow
  the app through the firewall).
- `downloadmaster-cli native-host install`, then the extension's native helper switch, in Chrome, Edge and Firefox.
- The "away from the computer" speed limit on macOS and on Linux with X11 (Wayland does not report idle time).

### Remote control
- Publish the Docker image (GitHub Container Registry) from `release.yml`; today it is built from the repo.
- Named queues' daily windows on the headless server (it uses their limits only), and choosing a queue or a speed
  limit through the API and the phone page.

### Extension
- Instagram and Facebook button: the data of real Facebook reels, photo posts and photo stories was checked in a
  logged-in browser (December 2026). Still to try there: Facebook video stories and albums, everything on Instagram,
  and the button itself on both sites.
- Next version (after 2.4.2 is approved): includes a fix for manifests with very many quotes, which could freeze the
  download tab.
- Chrome Web Store: 2.4.2 has been in review since December 25, 2026 (users have 2.0.2 until it is approved). Then
  set up the automatic upload (chrome-web-store.md) and submit it to Edge Add-ons.
- Try the Firefox build in Firefox, then submit it to addons.mozilla.org; check the data-collection entries of its
  manifest against Mozilla's policy first.
- Subtitles, and pause / resume, for HLS / DASH downloads in browser mode.
- Downloads started by a form POST reach the app as GET (the browser does not reveal the method).

## Later

### Native C++ rewrite (plan Phases 1 and 6)
- **Status:** Not started — the current app is C# / Avalonia; the C++ version will replace it later.
- Dear ImGui (event-driven, near-zero idle GPU/CPU), multi-viewport popups.
- Native HLS / DASH parsing with AES-128 decryption and in-process muxing (libavformat) instead of yt-dlp / ffmpeg programs.
- Keeping yt-dlp is still recommended for site extraction (it is updated every few weeks as sites change).

### Smaller downloads
- Custom FFmpeg build with only the codecs DownloadMaster uses (~20–40 MB instead of ~400 MB).
- Try .NET trimming / Native AOT for the app and the command-line tool.

### More sources
- **MEGA.nz:** encrypted API downloads (the `#key` in links decrypts client-side). Integrate a MEGA client library
  as its own `DownloadKind`, not in the HTTP engine. Free accounts have ~5 GB/day limits.
- **Torrents / magnet links** with file selection — needs a BitTorrent library; large feature.
- **Image galleries** (gallery-dl as an optional bundled tool).

### Distribution
- Sign and notarize the macOS app (Apple Developer ID) so Gatekeeper doesn't block the first launch.
- Sign the Windows installer and executables (SmartScreen warning today).
- `winget`, Homebrew cask, AppImage and `.rpm` packages.
