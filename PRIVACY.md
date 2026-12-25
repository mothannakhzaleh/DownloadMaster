# DownloadMaster browser extension — Privacy Policy

_Last updated: December 25, 2026_

The extension downloads files, videos and video streams in your browser, without any app. It can also hand
downloads to the DownloadMaster app on the same computer.
It has no servers of its own.

## What the extension handles

| Data | When | Where it goes |
|---|---|---|
| Direct link, image or media address | You choose a browser download in the popup, the video button or the right-click menu | Your browser requests the file from the source site using its normal download and cookie settings |
| Parts of an HLS or DASH stream | You download a stream in the browser | Fetched from the source site with your cookies for that site, put together in a temporary file in the browser's private storage for this extension, saved to your downloads folder, then deleted. Leftovers from a closed or crashed tab are deleted the next time the popup or a download tab opens, or when the browser starts |
| Address of the site a stream was found on (only its origin, such as `https://example.com/`) | The extension reads or downloads that stream | Sent to the stream's own server as the `Referer`, as the site's player does |
| Playlists of the streams found on the current tab | You open the popup; it reads them to show quality, length and size | Requested from the stream's own server without your cookies; shown in the popup and not kept |
| Active and recent browser downloads | While the popup is open, it filters the browser's list to show downloads started by this extension | Local display only. The extension keeps no separate download history |
| Download address, file name, size, type, referring page, browser user agent | You start a download that DownloadMaster takes over, or send a video to the app | The DownloadMaster app on your computer (`http://127.0.0.1:45780`, or the native helper described below) |
| Cookies for the site of that download or video | Same as above, so downloads that need your login keep working | The DownloadMaster app on your computer |
| instagram.com cookies | Only when you click **Sync from browser** in the DownloadMaster app and it opens the Instagram sync tab | The DownloadMaster app on your computer |
| Instagram posts, reels, stories and highlights of one account or post (addresses of the photo/video files, thumbnails, dates, the account name) | Only when you click **Fetch** or **Download** in the DownloadMaster app's Instagram tab and it opens that profile or post with its own one-time code; the extension passes on what Instagram's page loads in that tab and nothing else | The DownloadMaster app on your computer |
| Addresses of video streams on the page you are viewing | While a page plays video, to list them under the video button | Kept in the browser's session storage for that tab until you leave the page or close the browser; used only when you open the popup or choose one |
| Addresses of photos and videos that Instagram or Facebook pages load while you browse them, with the account name and post number | While the Instagram and Facebook button is on (it can be turned off in the popup), to offer the picture or video you point at | Kept in the memory of that tab only, gone when you leave the page. Nothing is sent anywhere; when you choose a download, your browser fetches the file from the site's own media server |
| Your extension settings | When you change them in the popup | The browser's local extension storage |

## The native helper (optional, off by default)

If something on your computer blocks the local address, you can turn on **Connect through the native helper** in the popup. The
browser then asks for permission to talk to a program on your computer. The same data as above goes to the
DownloadMaster app through that program instead of the local address, and the popup can start the app. Turning
the switch off removes the permission.

## What the extension does not do

- It does not send download history or usage data to the developer, analytics services or advertisers.
- It does not sell or share data, and does not use it for anything other than downloading the
  files and videos you ask DownloadMaster to download.
- It does not load or run code from the internet.
- It does not get around copy protection: streams protected by DRM are refused.
- It hands nothing to the app from private (incognito) windows unless you choose it there.
- It passes nothing it reads on instagram.com or facebook.com to the app unless the app asked for that profile or
  post, or you choose to send a post to the app. It stops when the app does not recognise the request.

## Good to know

While DownloadMaster reads a profile, the Instagram tab scrolls the posts and opens that account's
stories and highlights in your logged-in browser, the same as if you opened them yourself. Instagram
may therefore show you as a viewer of those stories.

## Your control

- Turn off download catching, the video button, or the Instagram and Facebook button in the extension popup.
- Close the DownloadMaster app: the extension then sends it nothing, and the browser does the downloads.
- Remove the extension at any time from your browser's extensions page.

## Contact

Questions: open an issue at https://github.com/mothannakhzaleh/DownloadMaster/issues
