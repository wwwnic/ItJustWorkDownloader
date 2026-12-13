import { test } from 'node:test';
import assert from 'node:assert/strict';
import { startOutcome, startApp, oneAtATime, offlineText, recentlyFailed, downloadStartText, START_RETRY_MS, HOST_NAME, NOT_SET_UP_TEXT } from './launch.js';

test('started and running replies', () => {
  assert.deepEqual(startOutcome({ reply: { status: 'started', port: 5179 } }), { kind: 'started' });
  assert.deepEqual(startOutcome({ reply: { status: 'running', port: 5179 } }), { kind: 'running' });
});

test('a failed start gives the App\'s reason', () => {
  const out = startOutcome({ reply: { status: 'failed', message: 'Cannot start:\n  yt-dlp not found' } });
  assert.equal(out.kind, 'failed');
  assert.match(out.message, /^The App could not start: Cannot start:/);
  assert.match(out.message, /yt-dlp not found/);
});

test('a Native Host Chrome does not know, or does not let this Extension use, is not set up', () => {
  for (const message of ['Specified native messaging host not found.', 'Access to the specified native messaging host is forbidden.'])
    assert.deepEqual(startOutcome({ error: new Error(message) }), { kind: 'not-set-up', message: NOT_SET_UP_TEXT });
});

test('other errors fail with their text', () => {
  const out = startOutcome({ error: new Error('Native host has exited.') });
  assert.equal(out.kind, 'failed');
  assert.match(out.message, /Native host has exited/);
  assert.equal(startOutcome({ reply: undefined }).kind, 'failed');
});

test('startApp asks the Native Host by name to start', async () => {
  const sent = [];
  const chromeApi = { runtime: { sendNativeMessage: async (host, msg) => { sent.push([host, msg]); return { status: 'started' }; } } };
  assert.deepEqual(await startApp({ chromeApi }), { kind: 'started' });
  assert.deepEqual(sent, [[HOST_NAME, { type: 'start' }]]);
});

test('startApp never throws and gives up after its timeout', async () => {
  const rejecting = { runtime: { sendNativeMessage: async () => { throw new Error('Specified native messaging host not found.'); } } };
  assert.equal((await startApp({ chromeApi: rejecting })).kind, 'not-set-up');
  const silent = { runtime: { sendNativeMessage: () => new Promise(() => {}) } };
  const out = await startApp({ chromeApi: silent, timeoutMs: 20 });
  assert.equal(out.kind, 'failed');
  assert.match(out.message, /no answer in time/);
});

test('one start at a time: a second caller waits for the same start, a later one starts again', async () => {
  let calls = 0;
  let finish;
  const start = oneAtATime(() => { calls++; return new Promise((r) => { finish = r; }); });
  const a = start();
  const b = start();
  await Promise.resolve();
  finish('done');
  assert.equal(await a, 'done');
  assert.equal(await b, 'done');
  assert.equal(calls, 1);
  const c = start();
  await Promise.resolve();
  finish('again');
  assert.equal(await c, 'again');
  assert.equal(calls, 2);
});

test('the offline line says why a start failed, else the usual text', () => {
  assert.equal(offlineText({ kind: 'not-set-up', message: NOT_SET_UP_TEXT }, 'usual'), NOT_SET_UP_TEXT);
  assert.equal(offlineText({ kind: 'started' }, 'usual'), 'usual');
  assert.equal(offlineText(undefined, 'usual'), 'usual');
});

test('a stuck App keeps the Native Host\'s text, which says how to end it', () => {
  const message = 'The App is not responding (no answer in 30 seconds). End "DownloadManager.App.exe" in Task Manager (Details tab), then try again.';
  assert.deepEqual(startOutcome({ reply: { status: 'failed', stuck: true, message } }), { kind: 'failed', stuck: true, message });
  assert.equal(offlineText({ kind: 'failed', stuck: true, message }, 'usual'), message);
});

test('after a failed start, downloads go back to Chrome for a minute without trying again', () => {
  const now = 1_000_000;
  assert.equal(recentlyFailed(0, now), false); // no failure yet
  assert.equal(recentlyFailed(now - 10_000, now), true);
  assert.equal(recentlyFailed(now - START_RETRY_MS, now), false);
});

test('a download the App could not take says why once; a missing setup stays quiet as before', () => {
  assert.match(downloadStartText({ kind: 'failed', message: 'The App is not responding.' }), /^The App is not responding\. Chrome keeps this download\.$/);
  assert.equal(downloadStartText({ kind: 'not-set-up', message: NOT_SET_UP_TEXT }), null);
  assert.equal(downloadStartText({ kind: 'started' }), null);
  assert.equal(downloadStartText(undefined), null);
});
