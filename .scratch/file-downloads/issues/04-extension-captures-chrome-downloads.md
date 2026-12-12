# 04: Extension captures Chrome downloads

Spec: `.scratch/file-downloads/spec.md`

**What to build:** When Chrome starts a download, the Extension takes it over: Chrome's download is cancelled and erased, and the App gets a Create File Download with the final URL, page, referrer, cookies, user agent, suggested name and size. A notification says the App has it (click opens the App's page). App offline or unpaired → Chrome keeps the download; App answers 422 or doesn't answer → Chrome starts it again and it isn't captured a second time. A popup switch (on by default) turns capture off. Detected Videos keep working.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Permissions: downloads, cookies, notifications
- [ ] Capture module (pure, node --test): captures only when on, paired + online, http/https, not incognito, not started by the Extension; builds the body
- [ ] Background: cancel + erase, cookies for the final URL, Create File Download; 201 → notification; 422 / error → Chrome download again, not recaptured
- [ ] Popup: "Take over Chrome downloads" switch, remembered
- [ ] Existing extension tests still pass
