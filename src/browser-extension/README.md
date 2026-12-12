# DownloadMaster browser extension (Chrome, Edge, Brave, Opera)

Download direct files in your browser or send them to the DownloadMaster desktop app.

## Browser mode

Paste a direct HTTP or HTTPS link in **Browser downloads** or choose **Download in browser**
on a video. The browser handles saving the file even if the desktop app is closed. Reopen
the popup to see progress, pause, resume, cancel or show completed files in their folder.
The list shows active extension downloads and up to five completed or interrupted items
from the browser's 50 most recent downloads. Resume depends on browser and server support.

Use a file URL, not a web page. Page extraction, HLS and DASH require the desktop app.
Some sites restrict direct links or require a fresh login.

## What it does

- **Catches downloads.** When the app is connected, the extension pauses matching downloads
  until the app accepts them, then cancels the browser copy. DownloadMaster shows a "New download caught" window
  (even while the app sits in the tray). It catches the file types the app lists
  (zip, exe, iso, mp4, pdf, …) and anything larger than the size you set in the popup.
- **Video button.** Hover a video on any page and a **Download** button appears in its top-right
  corner. Pick "This video (best quality)" to let DownloadMaster (yt-dlp) read the page, or pick a
  detected HLS / DASH / MP4 stream.
- **Popup.** Shows whether the app is running, lets you turn catching and the video button on or
  off, and lists the streams found in the current tab.

If DownloadMaster isn't running (or interception is switched off in its tray menu), the browser
downloads normally.

## Install (unpacked)

1. Download `DownloadMaster-vX.Y.Z-browser-extension.zip` from the GitHub release and unzip it
   (or use this `browser-extension/` folder from the repo).
2. Open `chrome://extensions` (Edge: `edge://extensions`).
3. Turn on **Developer mode**.
4. Click **Load unpacked** and choose the unzipped folder.
5. Optionally start DownloadMaster. The extension icon turns colored when it's connected.

## How it talks to the app

The app runs a small HTTP server on `127.0.0.1:45780` (your computer only):

| Endpoint | Purpose |
|---|---|
| `GET /api/v1/status` | Is the app running, is interception on, which file types to catch |
| `POST /api/v1/download` | `{ url, filename, fileSize, mimeType, referrer, userAgent, cookies, headers }` |
| `POST /api/v1/media-stream` | `{ tabId, pageTitle, pageUrl, streamUrl, streamType, qualityLabel, cookies, userAgent, referrer }` |
| `POST /api/v1/cookies` | `{ domain: "instagram.com", cookies: [...] }` — answer to the app's Instagram **Sync from browser** |
| `POST /api/v1/instagram/collect` | `{ nonce, phase, items: [...], highlights: [...], done, partial, hidden }` — the app's Instagram **Fetch** |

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
`webRequest` (spot video streams), `storage` (your settings), and access to all sites (to show the
video button and read cookies for the download's site).
