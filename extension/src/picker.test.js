import { test } from 'node:test';
import assert from 'node:assert/strict';
import { savedSource, savedDetails, createBody, formatsOutcome, createOutcome, listText, sizeText, playOutcome, duplicateText } from './picker.js';

test('the list names a media entry by its page title, with the file name as detail', () => {
  const video = { mediaUrl: 'https://cdn.example/master.m3u8', kind: 'hls', label: 'master.m3u8', pageTitle: ' My film ' };
  assert.deepEqual(listText(video), { name: 'My film', detail: 'Stream · master.m3u8' });
  assert.deepEqual(listText({ ...video, kind: 'mkv', label: 'a.mkv' }), { name: 'My film', detail: 'File · a.mkv' });
  assert.equal(listText({ ...video, pageTitle: '' }).name, 'master.m3u8');
});

test('the list names the page entry by its label', () => {
  assert.deepEqual(listText({ mediaUrl: null, kind: 'page', label: 'My film' }), { name: 'My film', detail: 'From the page address' });
});

test('approximate size: human text, empty when unknown', () => {
  assert.equal(sizeText(null), '');
  assert.equal(sizeText(252182), '~246 KB');
  assert.equal(sizeText(52_428_800), '~50 MB');
  assert.equal(sizeText(1_610_612_736), '~1.5 GB');
});

const listed = (source, sourceUrl) => ({
  title: 'Me at the zoo',
  formats: [
    { id: '395+251', label: '240p (mp4)', approxSizeBytes: 475960 },
    { id: '251', label: 'Audio only (webm)', approxSizeBytes: 252182 },
  ],
  source,
  sourceUrl,
});

test('Create Download sends only the URL that yielded the Formats: page', () => {
  const body = createBody(listed('page', 'https://site/watch'), listed().formats[0], false);
  assert.deepEqual(body, {
    pageUrl: 'https://site/watch',
    formatId: '395+251',
    formatLabel: '240p (mp4)',
    sourceSizeBytes: 475960,
    sizeIsExact: false,
    title: 'Me at the zoo',
    force: false,
  });
});

test('List Formats 200: Formats to pick from', () => {
  const body = listed('page', 'https://site/watch');
  assert.deepEqual(formatsOutcome({ status: 200, body }), { kind: 'formats', listed: body });
});

test('List Formats 422: not supported, with the App message', () => {
  const body = { error: 'not_supported', message: 'Video not supported: [generic] v: HTTP Error 403: Forbidden' };
  assert.deepEqual(formatsOutcome({ status: 422, body }), {
    kind: 'not-supported',
    message: 'Video not supported: [generic] v: HTTP Error 403: Forbidden',
  });
});

test('List Formats 200 with no Formats: not supported', () => {
  const body = { ...listed('page', 'https://site/watch'), formats: [] };
  assert.equal(formatsOutcome({ status: 200, body }).kind, 'not-supported');
});

test('wrong token: points to Settings', () => {
  assert.equal(formatsOutcome({ status: 401 }).kind, 'error');
  assert.match(formatsOutcome({ status: 401 }).message, /token/i);
  assert.match(createOutcome({ status: 401 }).message, /token/i);
});

test('App unreachable: says App offline', () => {
  const out = formatsOutcome({ error: new TypeError('Failed to fetch') });
  assert.equal(out.kind, 'error');
  assert.match(out.message, /offline/i);
});

test('App too slow: says it timed out', () => {
  const error = Object.assign(new Error('aborted'), { name: 'AbortError' });
  assert.match(formatsOutcome({ error }).message, /too long/i);
});

test('other App error: shows its message', () => {
  const out = createOutcome({ status: 400, body: { error: 'bad_request', message: 'formatId is required' } });
  assert.deepEqual(out, { kind: 'error', message: 'formatId is required' });
});

test('Create Download 201: accepted', () => {
  const download = { id: 'd1', title: 'Me at the zoo', state: 'Downloading' };
  assert.deepEqual(createOutcome({ status: 201, body: download }), { kind: 'created', download });
});

test('Create Download 409: duplicate warning with the existing Download', () => {
  const existing = { id: 'd0', title: 'Me at the zoo', state: 'Done' };
  const body = { error: 'duplicate', message: 'This video is already in the Download List', download: existing };
  assert.deepEqual(createOutcome({ status: 409, body }), {
    kind: 'duplicate',
    message: 'This video is already in the Download List',
    download: existing,
    previous: null,
  });
});

const NOW = Date.parse('2026-12-12T21:00:00Z');

test('duplicateText: a moment ago, still downloading (the double click)', () => {
  const previous = { downloadedAt: '2026-12-12T20:59:58Z', fileExists: false, inList: true };
  assert.equal(duplicateText(previous, { state: 'Downloading' }, NOW, 'en-GB'),
    "It's already in your download list (Downloading), added a moment ago.");
});

test('duplicateText: Done and still in the list (weeks ago, a moment ago, no date)', () => {
  const previous = { downloadedAt: '2026-12-01T10:00:00Z', fileExists: true, inList: true };
  assert.equal(duplicateText(previous, { state: 'Done' }, NOW, 'en-GB'), 'You already have this. You downloaded it on 1 Dec 2026.');
  assert.equal(duplicateText({ ...previous, downloadedAt: '2026-12-12T20:59:58Z' }, { state: 'Done' }, NOW, 'en-GB'),
    'You already have this. You downloaded it a moment ago.');
  assert.equal(duplicateText({ ...previous, downloadedAt: 'garbage' }, { state: 'Done' }, NOW), 'You already have this.');
});

test('duplicateText: still Paused or Failed says so, so you resume or retry it', () => {
  const previous = { downloadedAt: '2026-10-03T12:00:00Z', fileExists: false, inList: true };
  assert.equal(duplicateText(previous, { state: 'Failed' }, NOW, 'en-GB'),
    "It's already in your download list (Failed), added on 3 Oct 2026.");
});

test('duplicateText: an older App that still remembers deleted rows keeps its wording', () => {
  const previous = { downloadedAt: '2026-10-03T12:00:00Z', fileExists: false, inList: false };
  assert.equal(duplicateText(previous, null, NOW, 'en-GB'), 'You downloaded this on 3 Oct 2026. The file is no longer there.');
});

test('duplicateText: an older App without previous', () => {
  assert.equal(duplicateText(null, { state: 'Done' }, NOW), 'This is already in your download list.');
});

test('Create Download sends only the URL that yielded the Formats: media fallback', () => {
  const body = createBody(listed('media', 'https://cdn/v.m3u8'), listed().formats[1], true);
  assert.deepEqual(body, {
    mediaUrl: 'https://cdn/v.m3u8',
    formatId: '251',
    formatLabel: 'Audio only (webm)',
    sourceSizeBytes: 252182,
    sizeIsExact: false,
    title: 'Me at the zoo',
    force: true,
  });
});

test('embedded media keeps the catalog page separate from the player and stream', () => {
  const pageUrl = 'https://catalog.example/series?ep=2#watch';
  const mediaUrl = 'https://cdn.example/video.m3u8';
  const referrer = 'https://player.example/embed/2';
  const result = formatsOutcome({ status: 200, body: listed('media', mediaUrl) }, { pageUrl });
  const body = createBody(result.listed, result.listed.formats[0], false, { referrer });
  assert.equal(body.watchPageUrl, pageUrl);
  assert.equal(body.mediaUrl, mediaUrl);
  assert.equal(body.referrer, referrer);
  assert.equal(body.pageUrl, undefined);
});

test('Formats from the media URL take the page title, not the playlist file name', () => {
  const body = { ...listed('media', 'https://cdn/hls/index.m3u8'), title: 'index' };
  assert.equal(formatsOutcome({ status: 200, body }, { pageTitle: 'My trip - Videos' }).listed.title, 'My trip - Videos');
  assert.equal(createBody(formatsOutcome({ status: 200, body }, { pageTitle: 'My trip - Videos' }).listed, body.formats[0], false).title, 'My trip - Videos');
});

test('Formats from the page, or with no page title, keep the App title', () => {
  const fromPage = listed('page', 'https://site/watch');
  assert.equal(formatsOutcome({ status: 200, body: fromPage }, { pageTitle: 'Site - Watch' }).listed.title, 'Me at the zoo');
  const fromMedia = { ...listed('media', 'https://cdn/v.m3u8'), title: 'v' };
  assert.equal(formatsOutcome({ status: 200, body: fromMedia }, { pageTitle: '  ' }).listed.title, 'v');
  assert.equal(formatsOutcome({ status: 200, body: fromMedia }).listed.title, 'v');
});

test('Create Download carries the player headers when it works from the media URL, never from the page URL', () => {
  const headers = { referrer: 'https://player.example/e/abc', origin: 'https://player.example', userAgent: 'UA', cookies: 'a=1' };
  const media = createBody(listed('media', 'https://cdn/v.m3u8'), listed().formats[0], false, headers);
  assert.equal(media.referrer, 'https://player.example/e/abc');
  assert.equal(media.origin, 'https://player.example');
  assert.equal(media.userAgent, 'UA');
  assert.equal(media.cookies, 'a=1');
  const page = createBody(listed('page', 'https://site/watch'), listed().formats[0], false, headers);
  assert.equal(page.referrer, undefined);
  assert.equal(page.cookies, undefined);
});

test('only the selected format supplies the duplicate hints, including when forced', () => {
  const listing = listed('page', 'https://example.com/story');
  const chosen = { ...listing.formats[0], approxSizeBytes: 123456, durationSeconds: 97.5 };
  const body = createBody(listing, chosen, false);
  assert.equal(body.sourceSizeBytes, 123456);
  assert.equal(body.sizeIsExact, false);
  assert.equal(body.durationSeconds, 97.5);
  assert.equal(createBody(listing, { ...chosen, sizeIsExact: true }, true).sizeIsExact, true);
});

test('a probable duplicate is worded as a reminder and identifies the previous video', () => {
  const previous = { possible: true, title: 'A walk', downloadedAt: '2026-10-03T12:00:00Z' };
  const row = { state: 'Done', formatLabel: '720p', durationSeconds: 91, sourceSizeBytes: 1048576 };
  const text = duplicateText(previous, row, NOW, 'en-GB');
  assert.match(text, /may already have.*A walk.*720p.*1:31.*~1 MB/);
  assert.doesNotMatch(duplicateText(previous, { ...row, sizeIsExact: true }, NOW), /~/);
});

test('Play 200: VLC is starting', () => {
  assert.equal(playOutcome({ status: 200, body: { playUrl: 'http://127.0.0.1:5179/play/k/1/index.m3u8' } }).kind, 'playing');
});

test('Play 422 vlc_not_found: the link to copy', () => {
  const body = { error: 'vlc_not_found', message: 'VLC was not found.', playUrl: 'http://127.0.0.1:5179/play/k/1/file/a.mp4' };
  assert.deepEqual(playOutcome({ status: 422, body }), { kind: 'link', message: 'VLC was not found.', url: body.playUrl });
});

test('Play 500 play_failed: the link to copy too', () => {
  const body = { error: 'play_failed', message: 'Could not start VLC: boom', playUrl: 'http://127.0.0.1:5179/play/k/1/t0.mp4' };
  assert.equal(playOutcome({ status: 500, body }).kind, 'link');
});

test('Play 409 not_playable_yet: says it can be watched once downloaded', () => {
  const body = { error: 'not_playable_yet', message: 'This video can be watched once it is downloaded' };
  assert.deepEqual(playOutcome({ status: 409, body }), { kind: 'not-yet', message: body.message });
});

test('Play: other failures as for Create', () => {
  assert.equal(playOutcome({ status: 409, body: { error: 'not_playable', message: 'Not a video' } }).message, 'Not a video');
  assert.equal(playOutcome({ status: 401 }).kind, 'error');
  const timedOut = playOutcome({ error: Object.assign(new Error('x'), { name: 'AbortError' }) });
  assert.match(timedOut.message, /keeps downloading/);
  const confirmed = playOutcome({ error: { name: 'AbortError' } }, true);
  assert.match(confirmed.message, /Try Watch again/);
  assert.doesNotMatch(confirmed.message, /keeps downloading/);
});

test('saved copies use the specific detected address and show the stored watch status', () => {
  const pageUrl = 'https://example.org/videos';
  const mediaUrl = 'https://example.org/video.mp4';
  assert.equal(savedSource({ pageUrl }), pageUrl);
  assert.equal(savedSource({ pageUrl, mediaUrl }), mediaUrl);
  const d = { createdAt: '2026-01-02T12:00:00Z', formatLabel: '1080p', totalBytes: 1024 };
  assert.match(savedDetails(d), /^1080p · 1 KB · .+ · Unwatched$/);
  assert.match(savedDetails({ ...d, resumeSeconds: 125 }), /In progress · 2:05$/);
  assert.match(savedDetails({ ...d, watchedAt: d.createdAt }), / · Watched$/);
});
