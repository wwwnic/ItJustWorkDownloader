import { test } from 'node:test';
import assert from 'node:assert/strict';
import { pageChanged, pageLoaded, titleChanged, tabUpdated, videoDetected, tabClosed, videosFor } from './tabs.js';

const TAB = 7;

test('a web page is itself a Detected Video, labelled by its title', () => {
  let s = pageChanged({}, TAB, { url: 'https://www.youtube.com/watch?v=abc', title: '' });
  s = titleChanged(s, TAB, 'Funny cats - YouTube');
  assert.deepEqual(videosFor(s, TAB), [
    {
      pageUrl: 'https://www.youtube.com/watch?v=abc',
      mediaUrl: null,
      kind: 'page',
      label: 'Funny cats - YouTube',
      pageTitle: 'Funny cats - YouTube',
      referrer: null,
      origin: null,
    },
  ]);
});

test('page without a title yet is labelled by its URL', () => {
  const s = pageChanged({}, TAB, { url: 'https://example.com/v/1' });
  assert.equal(videosFor(s, TAB)[0].label, 'https://example.com/v/1');
});

test('browser-internal pages are not Detected Videos', () => {
  const s = pageChanged({}, TAB, { url: 'chrome://newtab/', title: 'New Tab' });
  assert.deepEqual(videosFor(s, TAB), []);
});

test('a video file spotted in network responses is recorded with the page it was found on, labelled by file name', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/watch/1', title: 'Watch' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/videos/My%20Clip.mp4?sig=x', kind: 'mp4' });
  assert.deepEqual(videosFor(s, TAB)[1], {
    pageUrl: 'https://example.com/watch/1',
    mediaUrl: 'https://cdn.example.com/videos/My%20Clip.mp4?sig=x',
    kind: 'mp4',
    label: 'My Clip.mp4',
    pageTitle: 'Watch',
    referrer: null,
    origin: null,
  });
});

test('media URL without a file name is labelled by host', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/', title: 'Home' });
  s = videoDetected(s, TAB, { url: 'https://live.example.com/', kind: 'hls' });
  assert.equal(videosFor(s, TAB)[1].label, 'live.example.com');
});

test('the same Detected Video seen twice on one page appears once', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/', title: 'Home' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/a.m3u8', kind: 'hls' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/a.m3u8#t=10', kind: 'hls' });
  assert.equal(videosFor(s, TAB).length, 2);
});

test('opening a raw media file directly gives one Detected Video, not two', () => {
  let s = pageChanged({}, TAB, { url: 'https://cdn.example.com/a.mp4', title: 'a.mp4' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/a.mp4', kind: 'mp4' });
  assert.equal(videosFor(s, TAB).length, 1);
});

test('navigating to a new page clears the old Detected Videos', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/1', title: 'One' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/1.mp4', kind: 'mp4' });
  s = pageChanged(s, TAB, { url: 'https://example.com/2', title: 'Two' });
  assert.deepEqual(videosFor(s, TAB).map((v) => v.label), ['Two']);
});

test('a same-URL navigation event (hash change, duplicate event) keeps the list', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/1', title: 'One' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/1.mp4', kind: 'mp4' });
  s = pageChanged(s, TAB, { url: 'https://example.com/1#comments' });
  assert.equal(videosFor(s, TAB).length, 2);
  assert.equal(videosFor(s, TAB)[0].label, 'One');
});

const watching = () =>
  videoDetected(pageLoaded({}, TAB, { url: 'https://example.com/watch?v=1' }), TAB, { url: 'https://cdn.example.com/1.m3u8', kind: 'hls' });

test('a query change without loading a page keeps the Detected Videos, with the page they were spotted on', () => {
  let s = titleChanged(watching(), TAB, 'One');
  s = pageChanged(s, TAB, { url: 'https://example.com/watch?v=2' }); // history API
  s = tabUpdated(s, TAB, { url: 'https://example.com/watch?v=2' }, { url: 'https://example.com/watch?v=2', title: 'One' });
  s = titleChanged(s, TAB, 'Two');
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/2.m3u8', kind: 'hls' });
  assert.deepEqual(videosFor(s, TAB).map((v) => [v.label, v.pageUrl, v.pageTitle]), [
    ['Two', 'https://example.com/watch?v=2', 'Two'],
    ['1.m3u8', 'https://example.com/watch?v=1', 'One'],
    ['2.m3u8', 'https://example.com/watch?v=2', 'Two'],
  ]);
});

test('loading a page with another query clears the Detected Videos, whichever event comes first', () => {
  const url = 'https://example.com/watch?v=2';
  const updated = (s) => tabUpdated(s, TAB, { url }, { url, title: 'Two' });
  const loaded = (s) => pageLoaded(s, TAB, { url });
  assert.deepEqual(videosFor(loaded(updated(watching())), TAB).map((v) => v.label), ['Two']);
  assert.deepEqual(videosFor(updated(loaded(watching())), TAB).map((v) => v.label), ['Two']);
});

test('reloading the same page keeps the list', () => {
  assert.equal(videosFor(pageLoaded(watching(), TAB, { url: 'https://example.com/watch?v=1' }), TAB).length, 2);
});

test('a full list makes room for new videos by dropping those from before the query change', () => {
  let s = watching();
  for (let i = 0; i < 80; i++) s = videoDetected(s, TAB, { url: `https://cdn.example.com/${i}.mp4`, kind: 'mp4' });
  s = pageChanged(s, TAB, { url: 'https://example.com/watch?v=2' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/new.m3u8', kind: 'hls' });
  const labels = videosFor(s, TAB).map((v) => v.label);
  assert.equal(labels.length, 50);
  assert.equal(labels.at(-1), 'new.m3u8');
  assert.ok(!labels.includes('1.m3u8'));
});

test('tabs are kept apart', () => {
  let s = pageChanged({}, 1, { url: 'https://a.example/', title: 'A' });
  s = pageChanged(s, 2, { url: 'https://b.example/', title: 'B' });
  s = videoDetected(s, 2, { url: 'https://cdn.example/b.webm', kind: 'webm' });
  assert.equal(videosFor(s, 1).length, 1);
  assert.equal(videosFor(s, 2).length, 2);
});

test('session state from an older version (no `videos` key) does not break the tab', () => {
  const s = { [TAB]: { pageUrl: 'https://example.com/', title: 'Home', media: [{ mediaUrl: 'https://cdn.example.com/x.mp4', kind: 'mp4' }] } };
  assert.equal(videosFor(s, TAB).length, 1);
  assert.equal(videosFor(videoDetected(s, TAB, { url: 'https://cdn.example.com/y.mp4', kind: 'mp4' }), TAB).length, 2);
});

test('closing a tab forgets it', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/', title: 'Home' });
  s = tabClosed(s, TAB);
  assert.deepEqual(videosFor(s, TAB), []);
});

test('a page flooding video requests keeps at most 50 Detected Videos', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/', title: 'Home' });
  for (let i = 0; i < 80; i++) s = videoDetected(s, TAB, { url: `https://cdn.example.com/${i}.mp4`, kind: 'mp4' });
  assert.equal(videosFor(s, TAB).length, 50);
});

test('state survives a JSON round trip (stored in chrome.storage.session)', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/', title: 'Home' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/a.mp4', kind: 'mp4' });
  const restored = JSON.parse(JSON.stringify(s));
  assert.deepEqual(videosFor(restored, TAB), videosFor(s, TAB));
});

test('tab moving to another URL without a committed page (Chrome error page) starts afresh', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/watch/1', title: 'Watch' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/a.mp4', kind: 'mp4' });
  s = tabUpdated(s, TAB, { url: 'https://example.com/missing' }, { url: 'https://example.com/missing', title: 'example.com' });
  assert.deepEqual(videosFor(s, TAB).map((v) => [v.kind, v.pageUrl]), [['page', 'https://example.com/missing']]);
});

test('tab updates on the same page keep its Detected Videos and pick up the title', () => {
  let s = pageChanged({}, TAB, { url: 'https://example.com/watch/1', title: '' });
  s = videoDetected(s, TAB, { url: 'https://cdn.example.com/a.mp4', kind: 'mp4' });
  s = tabUpdated(s, TAB, { title: 'Watch' }, { url: 'https://example.com/watch/1', title: 'Watch' });
  s = tabUpdated(s, TAB, { url: 'https://example.com/watch/1#t=30' }, { url: 'https://example.com/watch/1#t=30', title: 'Watch' });
  s = tabUpdated(s, TAB, { status: 'complete' }, { url: 'https://example.com/watch/1#t=30', title: 'Watch' });
  assert.deepEqual(videosFor(s, TAB).map((v) => v.label), ['Watch', 'a.mp4']);
});

test('tab updates for a tab not seen yet record its page', () => {
  const s = tabUpdated({}, TAB, { status: 'complete' }, { url: 'https://example.com/v', title: 'V' });
  assert.equal(videosFor(s, TAB)[0].label, 'V');
});

test('a Detected Video keeps the Referer and Origin it was requested with; the page entry has none', () => {
  let s = pageChanged({}, 5, { url: 'https://blog.example/post', title: 'Post' });
  s = videoDetected(s, 5, { url: 'https://cdn.example/x/master.m3u8', kind: 'hls', referrer: 'https://player.example/e/abc', origin: 'https://player.example' });
  s = videoDetected(s, 5, { url: 'https://cdn.example/x/master.m3u8', kind: 'hls', referrer: 'https://other.example/' }); // same URL again
  const [page, media] = videosFor(s, 5);
  assert.equal(page.referrer, null);
  assert.equal(page.origin, null);
  assert.equal(media.referrer, 'https://player.example/e/abc');
  assert.equal(media.origin, 'https://player.example');
  assert.equal(videosFor(s, 5).length, 2);
});

test('state saved before player headers existed still lists its videos', () => {
  const s = { 5: { pageUrl: 'https://a.example/', title: 'A', videos: [{ mediaUrl: 'https://a.example/v.mp4', kind: 'mp4' }] } };
  const media = videosFor(s, 5)[1];
  assert.equal(media.referrer, null);
  assert.equal(media.origin, null);
});

test('a page playing YouTube-style streams is marked until the page changes', async () => {
  const { pagePlayerSeen } = await import('./tabs.js');
  let s = pageLoaded({}, 1, { url: 'https://yt.test/watch?v=1' });
  s = pagePlayerSeen(s, 1);
  assert.equal(s[1].pagePlayer, true);
  assert.equal(pagePlayerSeen(s, 1), s, 'already marked: same state');
  assert.equal(titleChanged(s, 1, 'Song')[1].pagePlayer, true);
  assert.equal(pageChanged(s, 1, { url: 'https://yt.test/watch?v=2' })[1].pagePlayer, undefined);
  assert.equal(pageLoaded(s, 1, { url: 'https://other.test/' })[1].pagePlayer, undefined);
  const none = {};
  assert.equal(pagePlayerSeen(none, 9), none, 'unknown tab: unchanged');
});
