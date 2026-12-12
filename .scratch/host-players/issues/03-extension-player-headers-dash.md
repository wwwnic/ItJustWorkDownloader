# 03: The Extension remembers the player's headers and spots DASH

Spec: `.scratch/host-players/spec.md`

**What to build:** `.mpd` / `application/dash+xml` → kind `dash`. The background worker keeps the Referer and Origin Chrome sent with each media request (onSendHeaders, extraHeaders; fallback: the request's initiator) with the Detected Video. The popup sends them, Chrome's user agent and the Cookie header for the media URL with List Formats and Create Download for media entries.

**Blocked by:** 01

**Status:** resolved

- [x] Detection: dash by extension and by type
- [x] Per-tab state keeps referrer/origin; the same media URL isn't listed twice
- [x] Request bodies carry headers + cookies for media entries only
- [x] Tests with node --test

## Answer

`player.js`: `onSendHeaders` (`requestHeaders` + `extraHeaders`) records the Referer and Origin Chrome really sent (60 s, at most 500 entries), matched to `onResponseStarted` by requestId, with the initiator as fallback; an Origin of `null` is dropped. Per-tab state keeps `referrer`/`origin`. The popup adds the Cookie header from `chrome.cookies.getAll({url: mediaUrl})` and `navigator.userAgent`, for media entries only. `.mpd` and `application/dash+xml` are detected as `dash`.
