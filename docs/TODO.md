# DownloadMaster — future work

Open items, roughly in priority order. Long-term plan: [plans/upgrade-plan.md](plans/upgrade-plan.md).
Done items are removed; see the git history and README for what already ships.

## Next up

### Verify on real systems
- Instagram tab without cookies: a story, a highlight and a post in the logged-in Chrome (Instagram answered HTTP 429 on
  December 26, 2026; checked against pretend pages only). Retake `docs/images/main-instagram.png` and
  `extension-installer.png` then.
- **Status:** CI builds and tests pass on Windows, Linux and macOS; nobody has run the packages by hand yet.
- Launch the macOS `.dmg` / `.app` (Apple Silicon and Intel) and the Linux `.deb` / `.tar.gz` on a desktop.
- Windows setup `.exe`: checked in December 2026 (install, tools, downloads, PATH option, update over a running older
  version, uninstall).
- Browser to app: a download with a login went from Chromium through the extension into the real app (December 2026).
  Still open: the same with a video, in Edge, and with the installed app and the store's extension.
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
- Chrome Web Store: 2.4.2 is live; 2.4.3 has been in review since December 26, 2026, sent by the automatic upload
  (chrome-web-store.md). Then Edge Add-ons.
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
