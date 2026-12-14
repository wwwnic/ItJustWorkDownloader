# Watch the page's videos and link them to rows

Status: ready-for-agent

See `../spec.md` (content script, worker, `players.js`). The content script reports Players; the worker keeps them
and the hits; `linkVideos` links rows to Players; `pinned` picks Playing now / Played last; pinned entries are
prepared first. Tests: `players.test.js`, `prepare` order.
