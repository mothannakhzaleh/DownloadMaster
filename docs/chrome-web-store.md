# Browser store submission

Build both packages from the one source folder (plain Node, nothing to install):

```
node scripts/build-extension.mjs
```

This writes `ship/extension/chrome` and `ship/extension/firefox` (README left out). Zip the *contents* of a
folder, so that `manifest.json` is at the zip root, for example in PowerShell 7:

```
New-Item -ItemType Directory -Force ship/chrome-web-store
Compress-Archive -Force -Path ship/extension/chrome/* -DestinationPath ship/chrome-web-store/DownloadMaster-extension-2.4.3.zip
Compress-Archive -Force -Path ship/extension/firefox/* -DestinationPath ship/chrome-web-store/DownloadMaster-extension-2.4.3-firefox.zip
```

Each new upload needs a higher `version` in `src/browser-extension/manifest.json`, or pass `--version 2.4.4`.

**2.3.0 for existing Chrome users:** the two new required permissions have no warning of their own, so the update
installs without a prompt and the extension is not disabled. `nativeMessaging` is optional and asked for only when
the user turns on the native helper.

## Automatic upload from GitHub

`.github/workflows/chrome-web-store.yml` uploads the extension and sends it to review after every tagged release
(`git push origin vX.Y.Z`), not for nightlies or pre-releases. Google still reviews each version; once approved it goes
live by itself. The version is the one in `src/browser-extension/manifest.json`: if the store already has it, or
another version is still in review, the workflow says so and changes nothing. By hand: **Actions → Chrome Web Store →
Run workflow**; that uploads only a draft unless you untick the box.

Set it up once (it does nothing until then). The extension must already be in the store, with the listing and privacy
tabs filled in, and your Google account needs 2-step verification.

There is no key or password. GitHub gives each run a signed token that says which repository and workflow it is;
Google is told to accept it from this one workflow only.

1. In the [Google Cloud Console](https://console.cloud.google.com/), create a project and enable the
   **Chrome Web Store API** and the **IAM Service Account Credentials API**.
2. **IAM & Admin → Service Accounts**: create one, without roles and without a key.
3. **IAM & Admin → Workload Identity Federation**: create a pool with an OpenID Connect provider:
   - issuer `https://token.actions.githubusercontent.com`, default audience
   - mapping `google.subject` = `assertion.sub` and `attribute.repository_id` = `assertion.repository_id`
   - condition (the numbers are this repository and its owner; they stay when names change):
     `assertion.repository_id == '1273523644' && assertion.repository_owner_id == '47788615' && assertion.job_workflow_ref.startsWith('mothannakhzaleh/DownloadMaster/.github/workflows/chrome-web-store.yml@refs/')`
4. In the pool, **Grant access → service account impersonation**: the service account, for identities with
   `repository_id` = `1273523644`.
5. In the [Developer Dashboard](https://chrome.google.com/webstore/devconsole), **Account**, add the service account's
   email address (one per publisher).
6. In the GitHub repository, **Settings → Secrets and variables → Actions → Variables** (none of these is secret):
   `CWS_IDENTITY_PROVIDER` (`projects/<number>/locations/global/workloadIdentityPools/<pool>/providers/<provider>`),
   `CWS_SERVICE_ACCOUNT` (its email address), `CWS_PUBLISHER_ID` (under **Publisher → Settings** in the dashboard) and
   `CWS_EXTENSION_ID`.
7. Try it with **Run workflow** (draft only).

Whoever can push to `master` can publish to the store this way, so keep 2-step verification on for GitHub.

When a new version adds permissions or changes what data is used, update the privacy tab in the dashboard before the
release; the API cannot do that.

## Store listing

**Name:** DownloadMaster

**Summary (max 132 chars):** the `description` in the manifest:
Download files, videos and HLS or DASH streams in your browser, or hand them to the free DownloadMaster desktop app.

**Description:**

> Download files and videos from the pages you visit. DownloadMaster works on its own in your browser; the free
> desktop app is optional.
>
> In your browser, no app needed:
> • A "Download" button on video players, and a list of the videos found on the current tab with quality, length
>   and size.
> • HLS and DASH streams: choose the quality and audio track, watch the progress, retry failed parts. Video and
>   audio are joined into one MP4 where the format allows it.
> • Right-click a link, image, video or audio to download it.
> • On social pages, save the photo, video or story you are looking at.
> • Pause, resume and cancel your downloads from the popup.
>
> With the free DownloadMaster desktop app (Windows, macOS, Linux):
> • Browser downloads are handed to the app: several connections, queues and scheduling.
> • Send a video or its page to the app, with your login for that site.
> • Instagram: "Sync from browser" and "Fetch" in the app use the Instagram page in your browser.
>
> Good to know: streams protected by DRM and live streams can't be downloaded. Some streams keep video and audio
> in formats that can't be joined in the browser; they are saved as two files. Download only what you have the
> right to.
>
> Your data stays with you: no accounts, no analytics, no servers of ours. The extension talks to the sites you
> download from and, if you use it, to the app on your own computer.
> App: https://github.com/mothannakhzaleh/DownloadMaster

**Category:** Tools (or Productivity) · **Language:** English

**Graphics:** icon 128×128 = `src/browser-extension/icons/icon128.png`; at least one screenshot
1280×800 or 640×400 (the popup in browser mode, the downloader tab, the video button on a page); small promo tile
440×280 (optional). The 2.2.0 screenshots show the old popup and need replacing.

## Privacy practices tab

**Single purpose:**
Download the files and videos of the pages the user visits, in the browser or through the DownloadMaster desktop
app on the same computer.

**Permission justifications:**

| Permission | Justification |
|---|---|
| `downloads` | Save the files and finished videos the user chooses, show and control these downloads in the popup, and, when the desktop app is running, hand a download the user starts to it (cancelled in the browser only after the app accepts it). |
| `cookies` | Send the cookies for the download's own site to the local desktop app so downloads that need the user's login work; and, when the user clicks "Sync from browser" in the app, send instagram.com cookies to it. They go only to the app on the same computer. |
| `webRequest` | Read response headers (content type, size) to detect video streams (HLS/DASH/MP4) on the current tab. No requests are blocked or modified with it. |
| `storage` | Save the user's settings and, for the browser session, the streams found on each tab. |
| `contextMenus` (new) | Add "Download link with DownloadMaster" and "Download with DownloadMaster" to the right-click menu of links, images, video and audio. |
| `declarativeNetRequestWithHostAccess` (new) | Set the Referer header on the extension's own requests while it reads or downloads a stream the user found on a page, because many media servers answer only requests that name the site the video is on. The rules are temporary session rules limited to requests started by the extension in that one tab or popup, send only the site's origin, and are removed afterwards. No page's own requests are changed or blocked. |
| `nativeMessaging` (new, optional) | Requested only when the user turns on "Connect through the native helper" in the popup: talks to the DownloadMaster app on the same computer when the local address is blocked, and starts the app when the user clicks "Start DownloadMaster". |
| Host permission `<all_urls>` | Show the Download button on video players, detect streams, fetch the parts of a stream the user downloads (they are often on another host than the page), and read that site's cookies for the download. Downloads and videos can come from any website, so the access cannot be limited to a fixed list. |
| Content scripts on instagram.com and facebook.com (including ones in the page's own world) | Show a Download button on the photo, video or story the user points at. To know its file address, read the media addresses out of the responses the page itself loads; they stay in that tab's memory, and a file is fetched only when the user clicks. The user can turn this off in the popup. On instagram.com also, only when the desktop app opens an Instagram profile or post with its one-time code: read the media Instagram's page loads (file addresses, thumbnails, dates) and send that list to the local app, which downloads the files the user picks. |

**Remote code:** No, I am not using remote code. All scripts are in the package; playlists and manifests are parsed as
data.

**Data usage** — tick:
- **Authentication information** (cookies, sent only to the local app)
- **Web history** (the page/download address the user chooses to send)
- **Website content** (detected video stream addresses; photo and video addresses on Instagram and Facebook pages; the Instagram media list the app asked for)

Then tick all three certifications (not sold, not used for unrelated purposes, not used for
creditworthiness).

**Privacy policy URL:**
https://github.com/mothannakhzaleh/DownloadMaster/blob/master/PRIVACY.md

## Notes for review

"Test instructions" (Distribution tab, if shown):
"No app or account is needed. Open a page that plays an unprotected HLS or DASH video, start it, click the extension
icon and choose Download next to the stream; pick a quality in the tab that opens. Or right-click any link or image
and choose Download with DownloadMaster. The optional desktop app is at
https://github.com/mothannakhzaleh/DownloadMaster/releases/latest; while it runs, the popup shows Connected."

Browser mode does not extract videos from YouTube, which the store does not allow; DRM-protected streams are refused.
2.4.0 adds a download button on Instagram and Facebook. **Risk:** both sites' terms restrict saving content, and a
reviewer or a complaint from the site can lead to a rejection or takedown. Don't use their names or logos in the
title, icon or screenshots. Do not publish 2.3.0 to 2.4.1: they lack the playlist fixes. Broad
host permissions plus `cookies` usually means an in-depth review (days to weeks).

## Firefox (addons.mozilla.org)

Upload the Firefox zip. The build script sets the fixed id `downloadmaster@mothannakh`, Firefox 140 as the minimum,
and a content security policy without `upgrade-insecure-requests` (Firefox's default would turn the app's
`http://127.0.0.1` address and `http://` video servers into `https://`). The code is not minified, so no source upload
is needed.

The manifest declares `authenticationInfo`, `browsingActivity` and `websiteContent` as data that leaves the browser,
because handing a download to the desktop app sends its cookies and addresses out of Firefox, to the same computer
only. Firefox shows this when the extension is installed. Check the declaration against Mozilla's current policy before
the first upload.

Check a build with `npx web-ext lint --source-dir ship/extension/firefox`.
