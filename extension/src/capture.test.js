import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  shouldCapture, cookieHeader, baseName, fileBody, captureOutcome, capturedMessage, CAPTURE_DEFAULT,
  notePost, wasPosted, POST_MEMORY_MS,
} from './capture.js';

const ME = 'ext-id';
const item = (over = {}) => ({
  id: 1,
  url: 'https://example.com/get?id=1',
  finalUrl: 'https://cdn.example.com/setup.exe',
  referrer: 'https://example.com/downloads',
  filename: '/home/me/Downloads/setup.exe',
  totalBytes: 1234,
  fileSize: 0,
  incognito: false,
  state: 'in_progress',
  ...over,
});
const ctx = (over = {}) => ({ enabled: true, health: 'paired', extensionId: ME, ...over });

test('a normal http(s) download is captured when on and paired', () => {
  assert.equal(shouldCapture(item(), ctx()), true);
  assert.equal(shouldCapture(item({ url: 'http://example.com/a.zip', finalUrl: '' }), ctx()), true);
});

test('capture is on by default', () => {
  assert.equal(CAPTURE_DEFAULT, true);
  assert.equal(shouldCapture(item(), { health: 'paired', extensionId: ME }), true);
});

test('switch off: Chrome keeps the download', () => {
  assert.equal(shouldCapture(item(), ctx({ enabled: false })), false);
});

test('App offline, unpaired or token rejected: Chrome keeps the download', () => {
  for (const health of ['offline', 'unpaired', 'bad-token']) assert.equal(shouldCapture(item(), ctx({ health })), false);
});

test('blob:, data: and file: downloads stay in Chrome', () => {
  for (const url of ['blob:https://example.com/1234', 'data:text/plain;base64,aGk=', 'file:///tmp/a.txt']) {
    assert.equal(shouldCapture(item({ url, finalUrl: url }), ctx()), false, url);
  }
});

test('incognito downloads stay in Chrome', () => {
  assert.equal(shouldCapture(item({ incognito: true }), ctx()), false);
});

test('a download this Extension started itself is not captured', () => {
  assert.equal(shouldCapture(item({ byExtensionId: ME }), ctx()), false);
  assert.equal(shouldCapture(item({ byExtensionId: 'another-extension' }), ctx()), true);
});

test('finished or interrupted items are left alone', () => {
  assert.equal(shouldCapture(item({ state: 'complete' }), ctx()), false);
  assert.equal(shouldCapture(item({ state: 'interrupted' }), ctx()), false);
});

test('cookie header joins name=value pairs, null when none', () => {
  assert.equal(cookieHeader([{ name: 'session', value: 'abc' }, { name: 'theme', value: 'dark' }]), 'session=abc; theme=dark');
  assert.equal(cookieHeader([]), null);
  assert.equal(cookieHeader(undefined), null);
});

test('base name handles Linux and Windows paths', () => {
  assert.equal(baseName('/home/me/Downloads/setup.exe'), 'setup.exe');
  assert.equal(baseName('C:\\Users\\me\\Downloads\\report.pdf'), 'report.pdf');
  assert.equal(baseName('plain.zip'), 'plain.zip');
  assert.equal(baseName(''), null);
  assert.equal(baseName(undefined), null);
});

test('body carries final URL, page, referrer, cookies, user agent, name and size', () => {
  const body = fileBody(item(), [{ name: 'session', value: 'abc' }], 'Mozilla/5.0 Test');
  assert.deepEqual(body, {
    url: 'https://cdn.example.com/setup.exe',
    linkUrl: 'https://example.com/get?id=1',
    pageUrl: 'https://example.com/downloads',
    referrer: 'https://example.com/downloads',
    cookies: 'session=abc',
    userAgent: 'Mozilla/5.0 Test',
    fileName: 'setup.exe',
    size: 1234,
  });
});

test('body falls back to url, fileSize and nulls', () => {
  const body = fileBody(item({ finalUrl: '', referrer: '', filename: '', totalBytes: -1, fileSize: 99 }), [], '');
  assert.equal(body.url, 'https://example.com/get?id=1');
  assert.equal(body.pageUrl, null);
  assert.equal(body.referrer, null);
  assert.equal(body.cookies, null);
  assert.equal(body.userAgent, null);
  assert.equal(body.fileName, null);
  assert.equal(body.size, 99);
  assert.equal(fileBody(item({ totalBytes: 0, fileSize: 0 }), [], 'x').size, null);
});

test('201: the App has it', () => {
  const out = captureOutcome({ status: 201, body: { id: 3, title: 'setup.exe' } });
  assert.deepEqual(out, { kind: 'created', download: { id: 3, title: 'setup.exe' } });
  assert.equal(capturedMessage(out.download), 'setup.exe is downloading in the App.');
});

test('422, other errors and no answer: Chrome keeps its download', () => {
  assert.deepEqual(captureOutcome({ status: 422, body: { error: 'unreachable', message: 'The server answered 403 Forbidden' } }),
    { kind: 'chrome-keeps', reason: 'The server answered 403 Forbidden' });
  assert.equal(captureOutcome({ status: 401 }).kind, 'chrome-keeps');
  assert.equal(captureOutcome({ status: 500 }).kind, 'chrome-keeps');
  assert.equal(captureOutcome({ error: new Error('timeout') }).kind, 'chrome-keeps');
});

test('a download answering a form POST stays in Chrome (the App can only GET)', () => {
  assert.equal(shouldCapture(item(), ctx({ posted: true })), false);
});

test('form POSTs are remembered for a minute, GETs never', () => {
  const posts = new Map();
  notePost(posts, { method: 'POST', url: 'https://example.com/export', type: 'main_frame' }, 1000);
  notePost(posts, { method: 'GET', url: 'https://example.com/get?id=1', type: 'main_frame' }, 1000);
  assert.equal(wasPosted(posts, 'https://example.com/export', 2000), true);
  assert.equal(wasPosted(posts, 'https://example.com/get?id=1', 2000), false);
  assert.equal(wasPosted(posts, 'https://example.com/export', 1000 + POST_MEMORY_MS + 1), false);
  notePost(posts, { method: 'GET', url: 'https://example.com/other' }, 1000 + POST_MEMORY_MS + 1);
  assert.equal(posts.size, 0); // old entries are forgotten
});

test('body sends the link Chrome started from (the duplicate key), only when it is a web address', () => {
  assert.equal(fileBody(item(), [], '').linkUrl, 'https://example.com/get?id=1');
  assert.equal(fileBody(item({ url: 'blob:https://example.com/1' }), [], '').linkUrl, null);
});

test('409 duplicate: already downloaded, with what the App remembers', () => {
  const previous = { title: 'setup.exe', downloadedAt: '2026-10-03T12:00:00Z', fileExists: true, inList: false };
  assert.deepEqual(captureOutcome({ status: 409, body: { error: 'duplicate', message: 'm', download: null, previous } }),
    { kind: 'duplicate', previous, download: null });
  assert.equal(captureOutcome({ status: 409, body: { error: 'other' } }).kind, 'chrome-keeps');
});
