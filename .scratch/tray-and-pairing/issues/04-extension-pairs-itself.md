# 04: The Extension pairs itself

Spec: `.scratch/tray-and-pairing/spec.md` (part 4)

**What to build:** Extension 0.7.0 with `pairing.js` (`autoPair()` over native messaging), called on install / browser start when there is no token and from `ensureApp` when Health is `unpaired` or `bad-token` (then the usual start if `offline`). Ports from `pair` / `start` replies are stored. Settings page: "Pair with the App" button on top, token and port under a closed "Pair by hand". The App's page shows the token with Copy (not in the side panel).

**Blocked by:** 03

**Status:** done, waiting for review (built 2026-12-12, local commits; Windows parts not run yet, see 05)

- [x] `pairing.js`: outcome mapping (`paired`, `not-set-up` on not found / forbidden, `failed`, 10 s timeout); saves `token`, `port`, `pairedBy`
- [x] `onInstalled` / `onStartup` without a token → pair
- [x] `ensureApp`: unpaired / bad-token → pair, Health again, then start when offline; no automatic retry for a minute after a failed pair; never from the alarm or Prepared Formats
- [x] Port taken from `pair` and `start` replies when different
- [x] `health.js` texts updated; "(automatically)" when `pairedBy` is `auto`
- [x] Settings page: Pair with the App button with its messages; "Pair by hand" section (sets `pairedBy: 'manual'`)
- [x] `web/src/Settings.jsx`: "Pairing token" hidden with Copy, left out when `embedded`
- [x] `node --test`: pairing outcomes, `ensureApp` order and retry rule, port adoption
