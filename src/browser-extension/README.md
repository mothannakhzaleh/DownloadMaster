# DownloadMaster browser extension (Chrome, Edge, Brave, Opera, Firefox)

Downloads files, videos and HLS / DASH streams in your browser. The DownloadMaster desktop app is optional.

## Browser mode (no app needed)

- **Video button.** Hover a video on any page and a **Download** button appears in its top-right corner, with the
  files and streams found on that page.
- **Instagram and Facebook button.** Hover a photo, video, reel or story: download the one you see in the largest size
  the page has loaded, the whole post, or every story loaded so far. Facebook videos offer HD and SD. See below.
- **Popup.** Lists the videos of the current tab with quality, length and size, takes a pasted file, `.m3u8` or
  `.mpd` link, and shows your downloads with pause, resume, cancel and show in folder. Downloads belong to the
  browser: the popup shows the active ones and up to five recent ones. Resume depends on browser and server support.
- **Right-click** a link, image, video or audio → **Download with DownloadMaster**.
- **HLS and DASH streams** open in their own tab: pick a quality and audio track, press **Download**, and keep the tab
  open until it says *Saved*. Parts are fetched six at a time and retried by themselves; if some still fail, you can
  retry them or continue without them.

What comes out:

| Stream | File |
|---|---|
| fMP4 (HLS or DASH), video and audio together or separate | one `.mp4` |
| MPEG-TS, also with AES-128 encryption | one `.ts` |
| MPEG-TS video with separate audio, WebM, or tracks that are ordinary MP4 files | video and audio as two files; the tab says so |
| A stream that changes format halfway (for example ads in another resolution) | numbered `.mp4` files |

Limits: a stream from the internet that points to an address on your local network is refused, and so are browser
downloads from a private window in Chrome (they would land in the normal window's history). Streams with DRM (Widevine, PlayReady, FairPlay, SAMPLE-AES) and live streams are refused. Subtitles are not
saved. Streams from private windows are refused too, because extension tabs open in a normal window without that
window's logins. Pages such as YouTube need the desktop app; the extension has no general page extraction
and its stream list ignores the media hosts of YouTube, Facebook and Instagram. The file is built in the browser's private storage before it is
saved, which briefly needs up to twice its size on disk.

## With the desktop app

- **Catches downloads.** While the app runs, matching downloads are paused until the app accepts them, then removed
  from the browser. DownloadMaster shows a "New download caught" window (even while the app sits in the tray). It
  catches the file types the app lists (zip, exe, iso, mp4, pdf, …) and anything larger than the size you set in the
  popup. Downloads from private windows stay in the browser.
- **Send to app** next to every stream, and **Send this page to the app** to let DownloadMaster (yt-dlp) read the page.
- The right-click menu sends to the app instead of the browser.

If DownloadMaster isn't running (or interception is switched off in its tray menu), the browser downloads normally.

## Install (unpacked)

**Chrome, Edge, Brave, Opera**

1. Download `DownloadMaster-vX.Y.Z-browser-extension.zip` from the GitHub release and unzip it
   (or use this `browser-extension/` folder from the repo).
2. Open `chrome://extensions` (Edge: `edge://extensions`).
3. Turn on **Developer mode**, click **Load unpacked** and choose the unzipped folder.

**Firefox 140 or newer**

1. Download `DownloadMaster-vX.Y.Z-browser-extension-firefox.zip`, or run `node scripts/build-extension.mjs`.
2. Open `about:debugging#/runtime/this-firefox`, click **Load Temporary Add-on** and choose the zip
   (or `ship/extension/firefox/manifest.json`). Firefox removes it when it closes; a permanent install needs a signed
   package from addons.mozilla.org.

The extension icon turns colored when the app is connected.

## Source layout

| Path | What it does |
|---|---|
| `background.js` | Finds streams, catches downloads, right-click menu, talks to the app |
| `content.js`, `overlay.css` | The button on videos |
| `popup/` | The popup |
| `downloader/` | The tab that downloads a stream; it runs in a page because browsers stop background workers |
| `lib/` | Playlist and manifest parsers, transfer, MP4 joining, temporary storage: no dependencies |
| `social*.js` | The Instagram and Facebook button, see below |
| `instagram*.js` | Reading Instagram for the app, see below; `instagram-parse.js` also serves the button |

`node scripts/build-extension.mjs [--version 1.2.3] [--out folder]` writes the Chrome and Firefox builds;
`node --test tests/extension/*.test.js` runs the tests (`media.test.js` needs the bundled FFmpeg).

## How the Instagram and Facebook button works

`social-hook.js` runs in the page's own world and reads the photo and video addresses out of the responses the page
loads anyway (`social-parse.js`, `instagram-parse.js`). It makes no requests of its own. `social.js` keeps the list in
that tab, matches it to the picture or video under the pointer (post link, id, or the picture's file name) and shows the
menu. Facebook streams its answers in pieces and keeps the page loading for a long time, so both are read as they
arrive. A click sends the chosen addresses to `background.js`, which accepts only `*.cdninstagram.com` and `*.fbcdn.net`
and starts normal browser downloads.

Only what your login can see and the page has loaded can be saved. Says *Not loaded yet*? Open the post itself or play
the video. Both sites change their pages now and then, which can break the button until the extension is updated. Turn
it off with **Show button on Instagram and Facebook** in the popup.

## How it talks to the app

The app runs a small HTTP server on `127.0.0.1:45780` (your computer only):

| Endpoint | Purpose |
|---|---|
| `GET /api/v1/status` | Is the app running, is interception on, which file types to catch |
| `POST /api/v1/download` | `{ url, filename, fileSize, mimeType, referrer, userAgent, cookies, headers }` |
| `POST /api/v1/media-stream` | `{ tabId, pageTitle, pageUrl, streamUrl, streamType, qualityLabel, fileSize, cookies, userAgent, referrer }` |
| `POST /api/v1/cookies` | `{ domain: "instagram.com", cookies: [...] }` — answer to the app's Instagram **Sync from browser** |
| `POST /api/v1/instagram/collect` | `{ nonce, phase, items: [...], highlights: [...], done, partial, hidden }` — the app's Instagram **Fetch** |

### Native helper (native messaging)

For computers where that address is blocked. Turn on **Connect through the native helper** in the popup (the browser asks for the
permission) and register the host once; the popup shows the exact command with your extension's id:

```
downloadmaster-cli native-host install --extension-id <id>     (Chrome, Edge, …)
downloadmaster-cli native-host install                         (Firefox)
```

The extension then uses the host `com.downloadmaster.bridge` whenever the local address does not answer, and the popup
offers **Start DownloadMaster** while the app is closed. Messages are
`{ id, method: "GET" | "POST", path, body }`, with paths relative to `/api/v1`, or `{ id, method: "START" }`; replies are
`{ id, status, body, error }`, where status 0 means the app is not running. A message can be up to 1 MB.

### Instagram "Sync from browser"

Chrome and Edge 127+ encrypt their cookie store so that no other program can read it, even with the
browser closed. So the app opens `https://www.instagram.com/#downloadmaster-sync` in your browser;
the extension sees that tab and sends **only instagram.com cookies, only to 127.0.0.1**, and only once
you are logged in (if you log in on that tab, it sends right after). The app ignores the cookies
unless its own Sync is waiting (2 minutes after you click it).

### Instagram Fetch (profiles and posts)

Instagram no longer answers the requests a desktop program can make for a profile, so the app lets
Instagram's own page do it in your browser. **Fetch** opens
`https://www.instagram.com/<user or post>/#downloadmaster-collect=<one-time code>`:

- `instagram-hook.js` (runs in the page's own world) and `instagram-parse.js` read the posts, reels,
  stories and highlights out of the responses Instagram's page receives — only while that tab is
  collecting for the app.
- `instagram.js` scrolls the post grid, opens the account's stories and each highlight, then goes
  back to the profile, and sends what was found to the app in batches. The first batch carries the
  code; the app refuses anything else (409) and the tab stops.
- The app keeps only files on Instagram's CDN (`*.cdninstagram.com`, `*.fbcdn.net`, https) of that
  account, and downloads them straight from there (photos are saved as PNG).

Keep the tab visible while it reads: Instagram doesn't load more posts in a hidden or covered tab.
Opening the stories this way can show you as a viewer, the same as opening them yourself.

The app only accepts browser requests from extension origins (`chrome-extension://`,
`moz-extension://`) and only on the loopback address, so web pages can't push downloads into it.
Every caught download is shown to you before anything is saved.

## Permissions

`downloads` (start, manage and catch downloads), `cookies` (send your session cookies for that site only),
`webRequest` (spot video streams), `storage` (your settings), `contextMenus` (the right-click items),
`declarativeNetRequestWithHostAccess` (name the video's site in the extension's own stream requests), and access to all
sites (to show the video button, fetch streams and read cookies for the download's site). Optional: `nativeMessaging`
(the native helper).
