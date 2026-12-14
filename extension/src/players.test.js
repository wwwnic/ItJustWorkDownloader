import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  cleanReport, playerReported, hitSeen, frameGone, tabGone, linkVideos, currentPlayer, withPlayers, lengthText, rowFacts, pinnedFirst,
  MAX_PLAYERS, MAX_HITS, MAX_ADDRESSES, HIT_GAP_MS, PICTURE_ROOM,
} from './players.js';
import { toPrepare, entryKey } from './prepare.js';

const TAB = 7;
const PAGE = 'https://site.test/feed';
const page = { pageUrl: PAGE, mediaUrl: null, kind: 'page' };
const media = (n, kind = 'mp4') => ({ pageUrl: PAGE, mediaUrl: `https://cdn.test/v${n}.mp4`, kind });
const THUMB = 'data:image/jpeg;base64,/9j/4AAQSkZJRg==';
const report = (id, extra = {}) => ({ type: 'player', id, event: 'scan', src: '', stream: true, playing: false, duration: 30, width: 1280, height: 720, poster: '', ...extra });

/** Applies reports / hits in order: ['p', frameId, report, at] or ['h', frameId, url, at]. */
function build(steps) {
  let s = {};
  for (const [what, frame, x, at] of steps) s = what === 'p' ? playerReported(s, TAB, frame, x, at) : hitSeen(s, TAB, frame, x, at);
  return s;
}

test('reports are checked: bad ids, addresses, pictures and numbers are dropped', () => {
  assert.equal(cleanReport(null), null);
  assert.equal(cleanReport({ id: 'a b' }), null);
  assert.equal(cleanReport({ id: 'x'.repeat(41) }), null);
  const r = cleanReport({
    id: 'ab-1', event: 'evil', src: 'javascript:alert(1)', poster: 'file:///etc/passwd', thumb: 'data:text/html;base64,AAAA',
    duration: -3, width: 1e9, height: 'x', playing: 'yes', stream: 1,
  });
  assert.deepEqual(r, { id: 'ab-1', event: 'scan', src: '', stream: false, playing: false, duration: null, width: 0, height: 0, poster: '', thumb: undefined });
  assert.equal(cleanReport({ id: 'a', thumb: THUMB }).thumb, THUMB);
  assert.equal(cleanReport({ id: 'a', thumb: `${THUMB}"><script>` }).thumb, undefined);
  assert.equal(cleanReport({ id: 'a', thumb: `data:image/jpeg;base64,${'A'.repeat(40000)}` }).thumb, undefined);
  assert.equal(cleanReport({ id: 'a', src: `https://x.test/${'a'.repeat(2048)}` }).src, '');
  assert.equal(cleanReport({ id: 'a', duration: 'live' }).duration, 'live');
  assert.equal(cleanReport({ id: 'a', duration: Infinity }).duration, null);
});

test('a Player keeps when its source was set, when it played, and its last picture', () => {
  let s = playerReported({}, TAB, 0, report('a', { event: 'loadstart' }), 1000);
  s = playerReported(s, TAB, 0, report('a', { event: 'loadeddata', thumb: THUMB }), 1500);
  s = playerReported(s, TAB, 0, report('a', { event: 'playing', playing: true }), 2000);
  s = playerReported(s, TAB, 0, report('a', { event: 'pause' }), 9000);
  const p = s[TAB].players.a;
  assert.equal(p.attachedAt, 1000);
  assert.equal(p.playedAt, 2000);
  assert.deepEqual(p.spans, [[2000, 9000]]);
  assert.equal(p.thumb, THUMB); // a report without a picture keeps the last one
  assert.equal(p.frameId, 0);
  s = playerReported(s, TAB, 0, report('a', { event: 'emptied' }), 9500);
  assert.equal(s[TAB].players.a.thumb, '', 'a new source: the old picture goes');
});

test('bad reports and frames change nothing', () => {
  const s = {};
  assert.equal(playerReported(s, TAB, 0, { id: '' }, 1), s);
  assert.equal(playerReported(s, TAB, -1, report('a'), 1), s);
  assert.equal(playerReported(s, TAB, undefined, report('a'), 1), s);
});

test('at most MAX_PLAYERS per tab: the least recently reported goes', () => {
  let s = {};
  for (let i = 0; i <= MAX_PLAYERS; i++) s = playerReported(s, TAB, 0, report(`p${i}`), 1000 + i);
  assert.equal(Object.keys(s[TAB].players).length, MAX_PLAYERS);
  assert.ok(!s[TAB].players.p0);
  assert.ok(s[TAB].players[`p${MAX_PLAYERS}`]);
});

test('hits: one per second per address, the last MAX_HITS kept, MAX_ADDRESSES per tab', () => {
  let s = hitSeen({}, TAB, 0, 'https://cdn.test/v1.mp4#x', 1000);
  assert.equal(hitSeen(s, TAB, 0, 'https://cdn.test/v1.mp4', 1000 + HIT_GAP_MS - 1), s, 'too soon: same state, no write');
  for (let i = 1; i <= MAX_HITS + 5; i++) s = hitSeen(s, TAB, 0, 'https://cdn.test/v1.mp4', 1000 + i * HIT_GAP_MS);
  assert.equal(s[TAB].hits['https://cdn.test/v1.mp4'].at.length, MAX_HITS);
  s = hitSeen(s, TAB, 3, 'https://cdn.test/v1.mp4', 99999);
  assert.deepEqual(s[TAB].hits['https://cdn.test/v1.mp4'], { frameId: 3, at: [99999] }, 'another frame starts over');
  for (let i = 0; i < MAX_ADDRESSES + 1; i++) s = hitSeen(s, TAB, 0, `https://cdn.test/a${i}.mp4`, 100000 + i);
  assert.equal(Object.keys(s[TAB].hits).length, MAX_ADDRESSES);
});

test('a frame\'s new document forgets its Players; a new page forgets the tab', () => {
  let s = build([['p', 0, report('a'), 1], ['p', 4, report('b'), 1], ['h', 0, 'https://cdn.test/v1.mp4', 1]]);
  s = frameGone(s, TAB, 4);
  assert.deepEqual(Object.keys(s[TAB].players), ['a']);
  assert.equal(frameGone(s, TAB, 9), s);
  assert.equal(frameGone(s, 99, 0), s);
  assert.deepEqual(tabGone(s, TAB), {});
  const empty = {};
  assert.equal(tabGone(empty, TAB), empty);
});

test('link by address: the Player\'s own file, whatever the timing', () => {
  const s = build([
    ['p', 0, report('a', { src: 'https://cdn.test/v2.mp4#t=3', stream: false, event: 'loadstart' }), 1000],
    ['p', 0, report('b', { event: 'loadstart' }), 1000],
    ['h', 0, 'https://cdn.test/v2.mp4', 1100],
  ]);
  const links = linkVideos([page, media(1), media(2)], s[TAB], 2000);
  assert.equal(links.get(media(2).mediaUrl).player.id, 'a');
  assert.equal(links.get(media(2).mediaUrl).how, 'address');
  assert.ok(!links.has(media(1).mediaUrl), 'no hit: no link');
});

test('link by timing: responses while one Player in the frame was busy', () => {
  const s = build([
    ['p', 0, report('a', { event: 'loadstart' }), 1000],
    ['h', 0, media(1).mediaUrl, 1500], // a was setting up
    ['p', 0, report('b', { event: 'loadstart' }), 60000],
    ['h', 0, media(2).mediaUrl, 61000], // b was setting up
  ]);
  const links = linkVideos([page, media(1), media(2)], s[TAB], 70000);
  assert.equal(links.get(media(1).mediaUrl).player.id, 'a');
  assert.equal(links.get(media(2).mediaUrl).player.id, 'b');
  assert.equal(links.get(media(1).mediaUrl).how, 'timing');
});

test('two Players busy at the same moment: no vote, no wrong link', () => {
  const s = build([
    ['p', 0, report('a', { event: 'loadstart' }), 1000],
    ['p', 0, report('b', { event: 'loadstart' }), 1200],
    ['h', 0, media(1).mediaUrl, 1500],
    ['h', 0, media(2).mediaUrl, 1600],
  ]);
  const links = linkVideos([media(1), media(2)], s[TAB], 5000);
  assert.equal(links.size, 0);
});

test('playing breaks the tie: the file fetched while only one plays is its', () => {
  const s = build([
    ['p', 0, report('a', { event: 'loadstart' }), 1000],
    ['p', 0, report('b', { event: 'loadstart' }), 1200],
    ['h', 0, media(1).mediaUrl, 1500], // both busy: no vote
    ['h', 0, media(2).mediaUrl, 1600], // both busy: no vote
    ['p', 0, report('b', { event: 'playing', playing: true }), 30000],
    ['h', 0, media(2).mediaUrl, 31000],
    ['h', 0, media(2).mediaUrl, 33000],
  ]);
  const links = linkVideos([media(1), media(2)], s[TAB], 40000);
  assert.equal(links.get(media(2).mediaUrl).player.id, 'b');
  assert.ok(!links.has(media(1).mediaUrl));
});

test('a tie in votes links nothing', () => {
  const s = build([
    ['p', 0, report('a', { event: 'loadstart' }), 1000],
    ['h', 0, media(1).mediaUrl, 1500], // a
    ['p', 0, report('b', { event: 'loadstart' }), 60000],
    ['h', 0, media(1).mediaUrl, 61000], // b
  ]);
  assert.equal(linkVideos([media(1)], s[TAB], 70000).size, 0);
});

test('timing only counts Players in the frame the responses came from', () => {
  const s = build([
    ['p', 2, report('framed', { event: 'loadstart' }), 1000],
    ['p', 0, report('top', { event: 'loadstart' }), 1000],
    ['h', 2, media(1).mediaUrl, 1500],
  ]);
  assert.equal(linkVideos([media(1)], s[TAB], 5000).get(media(1).mediaUrl).player.id, 'framed');
});

test('a Player linked by address isn\'t also a candidate for timing', () => {
  const s = build([
    ['p', 0, report('a', { src: 'https://cdn.test/v1.mp4', stream: false, event: 'loadstart' }), 1000],
    ['h', 0, media(1).mediaUrl, 1100],
    ['h', 0, media(2).mediaUrl, 1200], // a was busy, but it plays v1
  ]);
  const links = linkVideos([media(1), media(2)], s[TAB], 5000);
  assert.equal(links.get(media(1).mediaUrl).player.id, 'a');
  assert.ok(!links.has(media(2).mediaUrl));
});

test('page player (YouTube): the page entry gets the main frame stream Player that played last', () => {
  const s = build([['p', 0, report('yt', { event: 'playing', playing: true }), 1000], ['p', 1, report('ad', { event: 'playing', playing: true }), 2000]]);
  const links = linkVideos([page], s[TAB], 3000, { pagePlayer: true });
  assert.equal(links.get(`page:${PAGE}`).player.id, 'yt');
  assert.equal(linkVideos([page], s[TAB], 3000).size, 0, 'only for a page that plays an unlisted stream');
});

test('current Player: the one playing that started last, else the one played last', () => {
  assert.equal(currentPlayer(undefined), null);
  let s = build([['p', 0, report('a'), 1000]]);
  assert.equal(currentPlayer(s[TAB]), null, 'never played');
  s = build([
    ['p', 0, report('a', { event: 'playing', playing: true }), 1000],
    ['p', 0, report('b', { event: 'playing', playing: true }), 2000],
  ]);
  assert.deepEqual([currentPlayer(s[TAB]).player.id, currentPlayer(s[TAB]).when], ['b', 'now']);
  s = playerReported(s, TAB, 0, report('b', { event: 'pause' }), 3000);
  assert.deepEqual([currentPlayer(s[TAB]).player.id, currentPlayer(s[TAB]).when], ['a', 'now'], 'a still plays');
  s = playerReported(s, TAB, 0, report('a', { event: 'pause' }), 4000);
  assert.deepEqual([currentPlayer(s[TAB]).player.id, currentPlayer(s[TAB]).when], ['b', 'last'], 'b started last');
});

test('withPlayers: the video playing now first and marked, others in the order spotted', () => {
  const s = build([
    ['p', 0, report('a', { src: media(1).mediaUrl, stream: false, thumb: THUMB, duration: 61 }), 1000],
    ['p', 0, report('b', { src: media(3).mediaUrl, stream: false, poster: 'https://cdn.test/p3.jpg', height: 480 }), 1000],
    ['p', 0, report('b', { src: media(3).mediaUrl, stream: false, poster: 'https://cdn.test/p3.jpg', event: 'playing', playing: true, height: 480 }), 2000],
  ]);
  const { videos, unmatched } = withPlayers([page, media(1), media(2), media(3)], s[TAB], 3000);
  assert.deepEqual(videos.map((v) => v.mediaUrl), [media(3).mediaUrl, null, media(1).mediaUrl, media(2).mediaUrl]);
  assert.equal(videos[0].seen.pinned, 'now');
  assert.equal(videos[0].seen.poster, 'https://cdn.test/p3.jpg');
  assert.equal(videos[2].seen.pinned, null);
  assert.equal(videos[2].seen.thumb, THUMB);
  assert.equal(videos[3].seen, null);
  assert.equal(unmatched, null);
});

test('withPlayers: the Player playing now matches no row → nothing pinned, said so', () => {
  const s = build([['p', 0, report('a', { event: 'playing', playing: true }), 1000]]);
  const { videos, unmatched } = withPlayers([page, media(1)], s[TAB], 2000);
  assert.deepEqual(videos.map((v) => v.mediaUrl), [null, media(1).mediaUrl]);
  assert.equal(unmatched, 'now');
  assert.equal(withPlayers([media(1)], undefined, 1).unmatched, null);
});

test('withPlayers: a Player with two rows (picture and sound files) pins both, in the order spotted', () => {
  const s = build([
    ['p', 0, report('a', { event: 'loadstart' }), 1000],
    ['h', 0, media(1).mediaUrl, 1100],
    ['h', 0, media(2).mediaUrl, 1200],
    ['p', 0, report('a', { event: 'playing', playing: true }), 2000],
    ['p', 0, report('a', { event: 'pause' }), 5000],
  ]);
  const { videos } = withPlayers([media(3), media(1), media(2)], s[TAB], 9000);
  assert.deepEqual(videos.map((v) => [v.mediaUrl, v.seen?.pinned ?? null]), [
    [media(1).mediaUrl, 'last'], [media(2).mediaUrl, 'last'], [media(3).mediaUrl, null],
  ]);
});

test('lengthText', () => {
  assert.equal(lengthText(null), '');
  assert.equal(lengthText(0), '');
  assert.equal(lengthText(NaN), '');
  assert.equal(lengthText(5.4), '0:05');
  assert.equal(lengthText(204), '3:24');
  assert.equal(lengthText(3730), '1:02:10');
  assert.equal(lengthText('live'), 'Live');
});

test('rowFacts: the Player\'s frame, else its poster, else the Formats\' picture; lengths likewise', () => {
  const formats = { body: { durationSeconds: 90, thumbnail: 'https://i.test/t.jpg' } };
  assert.deepEqual(rowFacts({ seen: { thumb: THUMB, poster: 'https://p.test/p.jpg', duration: 61, height: 720, pinned: 'now', how: 'address' } }, formats),
    { picture: THUMB, length: '1:01', quality: '720p', pinned: 'now' });
  assert.equal(rowFacts({ seen: { thumb: THUMB, duration: 61, height: 720, pinned: null, how: 'timing' } }, formats).quality, '',
    'a file linked by timing may be the sound or another quality, so no height');
  assert.equal(rowFacts({ kind: 'hls', seen: { duration: 61, height: 720, pinned: null, how: 'timing' } }, formats).quality, '720p',
    'a playlist is the whole video');
  assert.equal(rowFacts({ seen: { thumb: '', poster: 'https://p.test/p.jpg', duration: null, height: 0, pinned: null } }, formats).picture, 'https://p.test/p.jpg');
  assert.deepEqual(rowFacts({ seen: null }, formats), { picture: 'https://i.test/t.jpg', length: '1:30', quality: '', pinned: null });
  assert.equal(rowFacts({ seen: null }, { body: { thumbnail: 'javascript:x' } }).picture, '', 'Formats\' picture only http(s)');
  assert.deepEqual(rowFacts({ seen: null }, undefined), { picture: '', length: '', quality: '', pinned: null });
});

test('the video playing now is prepared first', () => {
  const s = build([
    ['p', 0, report('a', { src: media(5).mediaUrl, stream: false, event: 'playing', playing: true }), 1000],
  ]);
  const videos = [page, media(1), media(2), media(3), media(4), media(5)];
  assert.deepEqual(toPrepare(pinnedFirst(videos, s[TAB], 2000)).map(entryKey), [5, 1, 2].map((n) => media(n).mediaUrl));
  assert.ok(pinnedFirst(videos, s[TAB], 2000).every((v) => !('seen' in v)));
});

test('one response while another video plays is not enough to link it (a feed fetches ahead)', () => {
  const at = 100000;
  const s = build([
    ['p', 0, report('a', { event: 'playing', playing: true }), at],
    ['h', 0, media(3).mediaUrl, at + 2000],
  ]);
  assert.equal(linkVideos([media(3)], s[TAB], at + 4000).size, 0);
  const more = build([
    ['p', 0, report('a', { event: 'playing', playing: true }), at],
    ['h', 0, media(3).mediaUrl, at + 2000],
    ['h', 0, media(3).mediaUrl, at + 4000],
  ]);
  assert.equal(linkVideos([media(3)], more[TAB], at + 5000).get(media(3).mediaUrl)?.player.id, 'a', 'two responses while it plays link it');
  const setUp = build([
    ['p', 0, report('b', { event: 'loadstart' }), at],
    ['h', 0, media(4).mediaUrl, at + 500],
  ]);
  assert.equal(linkVideos([media(4)], setUp[TAB], at + 1000).get(media(4).mediaUrl)?.player.id, 'b', 'one response as its source is set is enough');
});

test('a Player linked by address still keeps another file from being given to its neighbour', () => {
  const at = 100000;
  const s = build([
    ['p', 0, report('a', { src: media(1).mediaUrl, stream: false, event: 'playing', playing: true }), at],
    ['p', 0, report('b', { event: 'loadstart' }), at - 3000],
    ['h', 0, media(2).mediaUrl, at + 1000],
    ['h', 0, media(2).mediaUrl, at + 3000],
  ]);
  const links = linkVideos([media(1), media(2)], s[TAB], at + 4000);
  assert.equal(links.get(media(1).mediaUrl)?.player.id, 'a');
  assert.equal(links.has(media(2).mediaUrl), false, '"a" was busy too, so the file could be its own');
});

test('a Player playing is never the one dropped, and pictures keep to their room, newest first', () => {
  const big = `data:image/jpeg;base64,${'A'.repeat(39000)}`;
  let s = playerReported({}, TAB, 0, report('playing', { event: 'playing', playing: true, thumb: big }), 0);
  for (let i = 0; i < MAX_PLAYERS + 5; i++) s = playerReported(s, TAB, 0, report(`p${i}`, { thumb: big }), 1000 + i);
  const players = s[TAB].players;
  assert.equal(Object.keys(players).length, MAX_PLAYERS);
  assert.ok(players.playing, 'the playing one stays');
  assert.equal(players.playing.thumb, big, 'and keeps its picture');
  const kept = Object.values(players).filter((p) => p.thumb);
  assert.equal(kept.length, Math.floor(PICTURE_ROOM / big.length));
  assert.equal(players[`p${MAX_PLAYERS + 4}`].thumb, big, 'the newest keeps its picture');
  assert.equal(players[`p${MAX_PLAYERS - 20}`].thumb, '', 'an older one gives its picture up');
  let small = {};
  for (let i = 0; i < MAX_PLAYERS; i++) small = playerReported(small, TAB, 0, report(`p${i}`, { thumb: THUMB }), 1000 + i);
  assert.ok(Object.values(small[TAB].players).every((p) => p.thumb === THUMB), 'usual pictures all fit');
});
