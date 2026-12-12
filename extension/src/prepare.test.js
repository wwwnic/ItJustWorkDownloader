import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  entryKey, isPagePlayerUrl, toPrepare, keptFor, isFresh, pickNext, pruneKept, readyCount, bestText, preparedText,
  KEEP_MS, MAX_PREPARING, RETRY_MS,
} from './prepare.js';

const PAGE = 'https://site.test/watch/1';
const page = { pageUrl: PAGE, mediaUrl: null, kind: 'page' };
const media = (n, kind = 'hls') => ({ pageUrl: PAGE, mediaUrl: `https://cdn.test/v${n}.m3u8`, kind });
const formats = (...labels) => ({ status: 200, body: { title: 't', formats: labels.map((label, i) => ({ id: String(i), label })) } });

test('key: the media URL, or page: + the page URL', () => {
  assert.equal(entryKey(media(1)), 'https://cdn.test/v1.m3u8');
  assert.equal(entryKey(page), `page:${PAGE}`);
});

test('first 3 media entries are prepared, the page entry only when needed', () => {
  const videos = [page, media(1), media(2), media(3), media(4)];
  assert.deepEqual(toPrepare(videos).map(entryKey), [1, 2, 3].map((n) => media(n).mediaUrl));
});

test('a page playing YouTube-style streams prepares its page entry first', () => {
  assert.deepEqual(toPrepare([page], { pagePlayer: true }), [page]);
  assert.equal(toPrepare([page]).length, 0);
  assert.ok(isPagePlayerUrl('https://rr3---sn-abc.googlevideo.com/videoplayback?id=1'));
  assert.ok(!isPagePlayerUrl('https://cdn.test/v.mp4'));
  assert.ok(!isPagePlayerUrl('not a url'));
});

test('a page whose address is itself a video or playlist prepares its page entry', () => {
  const direct = { pageUrl: 'https://cdn.test/movie.mp4?x=1', mediaUrl: null, kind: 'page' };
  assert.deepEqual(toPrepare([direct]), [direct]);
});

test('Formats and "not supported" are kept; errors are not', () => {
  assert.equal(keptFor(formats('720p (mp4)'), 5).state, 'ready');
  assert.equal(keptFor({ status: 422, body: { message: 'Video not supported' } }, 5).state, 'unsupported');
  assert.equal(keptFor({ status: 200, body: { formats: [] } }, 5).state, 'unsupported');
  for (const r of [{ error: { name: 'TypeError' } }, { status: 401, body: {} }, { status: 500, body: {} }]) {
    assert.deepEqual(keptFor(r, 5), { state: 'failed', at: 5 });
    assert.ok(!isFresh(keptFor(r, 5), 5), 'a failure is no answer to show');
  }
});

test('kept answers last 10 minutes', () => {
  const k = keptFor(formats('720p (mp4)'), 1000);
  assert.ok(isFresh(k, 1000 + KEEP_MS - 1));
  assert.ok(!isFresh(k, 1000 + KEEP_MS));
  assert.ok(!isFresh({ state: 'preparing', at: 1000 }, 1000));
});

test('at most 2 requests at once; running or kept entries are never asked again', () => {
  const candidates = [media(1), media(2), media(3)];
  assert.equal(MAX_PREPARING, 2);
  assert.deepEqual(pickNext(candidates, {}, new Set(), 0, 0).map(entryKey), [media(1).mediaUrl, media(2).mediaUrl]);
  assert.deepEqual(pickNext(candidates, {}, new Set(), 1, 0).map(entryKey), [media(1).mediaUrl]);
  assert.deepEqual(pickNext(candidates, {}, new Set(), 2, 0), []);
  const kept = { [media(1).mediaUrl]: keptFor(formats('720p (mp4)'), 0) };
  const running = new Set([media(2).mediaUrl]);
  assert.deepEqual(pickNext(candidates, kept, running, 1, 0).map(entryKey), [media(3).mediaUrl]);
  // expired: asked again
  assert.deepEqual(pickNext([media(1)], kept, new Set(), 0, KEEP_MS).map(entryKey), [media(1).mediaUrl]);
});

test('leaving the page drops its kept answers; expired ones and stale preparing hints go too', () => {
  const kept = {
    [media(1).mediaUrl]: keptFor(formats('720p (mp4)'), 0),
    [media(2).mediaUrl]: { state: 'preparing', at: 0 },
    [media(3).mediaUrl]: { state: 'preparing', at: 0 },
  };
  const listed = [page, media(1), media(2), media(3)];
  assert.equal(pruneKept(kept, listed, new Set([media(2).mediaUrl, media(3).mediaUrl]), 10), kept, 'unchanged: same object');
  assert.deepEqual(Object.keys(pruneKept(kept, listed, new Set([media(2).mediaUrl]), 10)), [media(1).mediaUrl, media(2).mediaUrl]);
  assert.deepEqual(pruneKept(kept, [{ pageUrl: 'https://site.test/other', mediaUrl: null }], new Set(), 10), {});
  assert.deepEqual(Object.keys(pruneKept(kept, listed, new Set(), KEEP_MS)), []);
});

test('ready count only counts listed, fresh lists of Formats', () => {
  const kept = {
    [media(1).mediaUrl]: keptFor(formats('720p (mp4)'), 0),
    [media(2).mediaUrl]: keptFor({ status: 422, body: {} }, 0),
    'https://gone.test/x.mp4': keptFor(formats('Original (mp4)'), 0),
  };
  assert.equal(readyCount(kept, [page, media(1), media(2)], 10), 1);
  assert.equal(readyCount(kept, [page, media(1)], KEEP_MS), 0);
});

test('detail line: best quality once ready', () => {
  assert.equal(bestText(formats('720p (mp4)', '1080p (webm)', '360p (mp4)', 'Audio only').body), 'up to 1080p');
  assert.equal(bestText(formats('Original (mp4)', 'Audio only (m4a)').body), 'Original (mp4)');
  assert.equal(preparedText(keptFor(formats('720p (mp4)'), 0), 1), 'up to 720p');
  assert.equal(preparedText(keptFor({ status: 422, body: {} }, 0), 1), 'not supported');
  assert.equal(preparedText({ state: 'preparing', at: 0 }, 1), 'getting info…');
  assert.equal(preparedText(undefined, 1), '');
  assert.equal(preparedText(keptFor(formats('720p (mp4)'), 0), KEEP_MS), '');
});

test('a failed request holds the entry back for a minute, then it is asked again', () => {
  const kept = { [media(1).mediaUrl]: keptFor({ status: 500, body: {} }, 1000) };
  assert.deepEqual(pickNext([media(1), media(2)], kept, new Set(), 0, 1000 + RETRY_MS - 1).map(entryKey), [media(2).mediaUrl]);
  assert.deepEqual(pickNext([media(1)], kept, new Set(), 0, 1000 + RETRY_MS).map(entryKey), [media(1).mediaUrl]);
  assert.equal(pruneKept(kept, [media(1)], new Set(), 1000 + 5), kept, 'kept while held back');
  assert.deepEqual(pruneKept(kept, [media(1)], new Set(), 1000 + RETRY_MS), {});
  assert.equal(preparedText(kept[media(1).mediaUrl], 1001), '');
  assert.equal(readyCount(kept, [media(1)], 1001), 0);
});
