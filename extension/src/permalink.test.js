import { test } from 'node:test';
import assert from 'node:assert/strict';
import './permalink.js';

const { cleanLink, linkRank, pickLink, chooseTarget } = globalThis.DMPermalink;
const FEED = 'https://www.facebook.com/';

test('links are made absolute, kept on the page\'s own site, and lose their tracking parameters', () => {
  assert.equal(cleanLink('/someone/posts/pfbid02abc?__cft__[0]=AZX&__tn__=%2CO%2CP-R#x', FEED), 'https://www.facebook.com/someone/posts/pfbid02abc');
  assert.equal(cleanLink('/watch/?v=123&fbclid=x&utm_source=y', FEED), 'https://www.facebook.com/watch/?v=123');
  assert.equal(cleanLink('https://m.facebook.com/reel/9', FEED), 'https://m.facebook.com/reel/9', 'another name of the same site');
  assert.equal(cleanLink('https://evil.test/videos/1', FEED), null, 'another site');
  assert.equal(cleanLink('https://facebook.com.evil.test/videos/1', FEED), null);
  assert.equal(cleanLink('javascript:alert(1)', FEED), null);
  assert.equal(cleanLink(`/videos/${'1'.repeat(3000)}`, FEED), null, 'too long');
  assert.equal(cleanLink('::', 'not a url'), null);
});

test('a video\'s own link ranks before a post\'s; other links rank 0', () => {
  for (const u of ['https://www.facebook.com/page/videos/123', 'https://www.facebook.com/reel/77', 'https://www.facebook.com/watch/?v=5',
    'https://www.facebook.com/share/v/abc', 'https://www.youtube.com/shorts/x1', 'https://vimeo.com/123'])
    assert.equal(linkRank(u), 1, u);
  for (const u of ['https://www.facebook.com/someone/posts/pfbid0', 'https://www.facebook.com/permalink.php?story_fbid=1&id=2',
    'https://www.facebook.com/groups/g/permalink/3', 'https://x.com/a/status/1'])
    assert.equal(linkRank(u), 2, u);
  for (const u of ['https://www.facebook.com/someone', 'https://www.facebook.com/photo/?fbid=1', 'https://www.facebook.com/hashtag/x',
    'https://www.facebook.com/login/?next=/video/123', 'https://site.test/a/p/b', 'https://site.test/x?u=https://vimeo.com/1'])
    assert.equal(linkRank(u), 0, u);
});

test('the nearest container with a ranked link decides; in it the video\'s own link wins', () => {
  const levels = [
    [], // the video's box
    ['/someone', '/someone/posts/pfbid1?__cft__[0]=a', '/page/videos/42/'], // the post
  ];
  assert.equal(pickLink(levels, FEED), 'https://www.facebook.com/page/videos/42/');
  assert.equal(pickLink([['/someone/posts/p1'], ['/reel/9']], FEED), 'https://www.facebook.com/someone/posts/p1', 'nearer wins');
  assert.equal(pickLink([['/someone', '/hashtag/x']], FEED), null);
});

test('what to send: the link, else the page when it is the video\'s, else the file, else the page', () => {
  assert.deepEqual(chooseTarget({ pageUrl: FEED, levels: [['/reel/1']] }), { pageUrl: 'https://www.facebook.com/reel/1', how: 'link' });
  assert.deepEqual(chooseTarget({ pageUrl: 'https://www.facebook.com/reel/1', levels: [['/reel/1']] }),
    { pageUrl: 'https://www.facebook.com/reel/1', how: 'page' }, 'a link to the page itself is the page');
  assert.deepEqual(chooseTarget({ pageUrl: 'https://www.facebook.com/watch/?v=5&__tn__=x', levels: [] }),
    { pageUrl: 'https://www.facebook.com/watch/?v=5', how: 'page' });
  assert.deepEqual(chooseTarget({ pageUrl: 'https://site.test/news', src: 'https://cdn.test/a.mp4' }),
    { pageUrl: 'https://site.test/news', mediaUrl: 'https://cdn.test/a.mp4', how: 'file' });
  assert.deepEqual(chooseTarget({ pageUrl: 'https://site.test/news', src: 'blob:https://site.test/1' }), { pageUrl: 'https://site.test/news', how: 'page' });
  const tiktok = 'https://www.tiktok.com/@a/video/111';
  assert.deepEqual(chooseTarget({ pageUrl: tiktok, levels: [['/@b/video/222']], videoCount: 1 }), { pageUrl: tiktok, how: 'page' },
    'a video\'s own page with one video: that video, not a recommended one');
  assert.deepEqual(chooseTarget({ pageUrl: 'https://www.facebook.com/watch/?v=1', levels: [['/watch/?v=2']], videoCount: 5 }),
    { pageUrl: 'https://www.facebook.com/watch/?v=2', how: 'link' }, 'a feed of videos: the link near the one pointed at');
});
