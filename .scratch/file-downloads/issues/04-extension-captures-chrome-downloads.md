# 04: Extension captures Chrome downloads

Spec: `.scratch/file-downloads/spec.md`

**What to build:** When Chrome starts a download, the Extension takes it over: Chrome's download is cancelled and erased, and the App gets a Create File Download with the final URL, page, referrer, cookies, user agent, suggested name and size. A notification says the App has it (click opens the App's page). App offline or unpaired → Chrome keeps the download; App answers 422 or doesn't answer → Chrome starts it again and it isn't captured a second time. A popup switch (on by default) turns capture off. Detected Videos keep working.

**Blocked by:** 01

**Status:** resolved

- [x] Permissions: downloads, cookies, notifications
- [x] Capture module (pure, node --test): captures only when on, paired + online, http/https, not incognito, not started by the Extension; builds the body
- [x] Background: cancel + erase, cookies for the final URL, Create File Download; 201 → notification; 422 / error → Chrome download again, not recaptured
- [x] Popup: "Take over Chrome downloads" switch, remembered
- [x] Existing extension tests still pass

## Answer

`extension/src/capture.js` (pure) decides and builds the body; `background.js` listens on `chrome.downloads.onDeterminingFilename`, cancels and erases Chrome's item, reads cookies for the final URL with `chrome.cookies.getAll`, and calls `POST /api/downloads/file`. 201 shows a notification (click opens the App's page). 422, another status or no answer gives the download back with `chrome.downloads.download`; those items carry `byExtensionId` = the Extension, so they are never captured again. Capture is skipped when the switch is off, the App is offline or unpaired, the item is incognito, or the URL isn't http/https (blob:, data:, file: stay in Chrome).

Popup: "Take over Chrome downloads", stored as `captureEnabled` in `chrome.storage.local`, on by default. Manifest 0.2.0 adds downloads, cookies, notifications and an icon.

Not done: Chrome doesn't say whether a download came from a form POST, so such a download is captured and the App re-requests it with GET; if the site refuses, the App answers 422 and Chrome gets it back.

Tests: `extension/src/capture.test.js` (node --test). Real-Chrome behaviour: ticket 05.
