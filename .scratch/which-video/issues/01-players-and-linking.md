# Watch the page's videos and link them to rows

Status: resolved

See `../spec.md` (content script, worker, `players.js`). The content script reports Players; the worker keeps them
and the hits; `linkVideos` links rows to Players; `pinned` picks Playing now / Played last; pinned entries are
prepared first. Tests: `players.test.js`, `prepare` order.

## Comments

- Built on branch `which-video`, checked with unit tests and the real Chrome run (23/23); review fixes applied (see spec).
