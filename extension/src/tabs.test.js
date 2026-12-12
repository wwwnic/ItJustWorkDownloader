import { test } from 'node:test';
import assert from 'node:assert/strict';
import { pageChanged, titleChanged, tabUpdated, videoDetected, tabClosed, videosFor } from './tabs.js';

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
