import { test } from 'node:test';
import assert from 'node:assert/strict';
import { panelView, frameMessage, closeListView, openListView, panelUrl, appOrigin, latestWins, stuckText, OLD_APP_TEXT, NOT_BUILT_TEXT, OLD_PAGE_TEXT, NO_LIST_TEXT, STOPPED_TEXT } from './panel.js';
import { OFFLINE_TEXT } from './applist.js';
import { HEALTH_TEXT } from './health.js';
import { NOT_SET_UP_TEXT } from './launch.js';

test('panel URL is the App page without the token, at the App origin', () => {
  assert.equal(appOrigin(5179), 'http://127.0.0.1:5179');
  assert.equal(panelUrl(5179), 'http://127.0.0.1:5179/panel');
});

test('paired: the frame', () => {
  assert.deepEqual(panelView('paired', { kind: 'started' }), { kind: 'frame' });
});

test('offline: the start message and Try again', () => {
  assert.deepEqual(panelView('offline', { kind: 'not-set-up', message: NOT_SET_UP_TEXT }),
    { kind: 'message', text: NOT_SET_UP_TEXT, action: 'retry' });
  assert.deepEqual(panelView('offline', { kind: 'failed', message: 'The App could not start: boom' }),
    { kind: 'message', text: 'The App could not start: boom', action: 'retry' });
  assert.deepEqual(panelView('offline', undefined), { kind: 'message', text: OFFLINE_TEXT, action: 'retry' });
});

test('App stopped while the panel was open', () => {
  assert.deepEqual(panelView('offline', null, { stopped: true }), { kind: 'message', text: STOPPED_TEXT, action: 'retry', label: 'Start the App' });
});

test('not paired or wrong token: the Health text and Settings', () => {
  for (const h of ['unpaired', 'bad-token'])
    assert.deepEqual(panelView(h, undefined), { kind: 'message', text: HEALTH_TEXT[h], action: 'settings' });
});

test('frame messages: only from the frame, at the App origin, known types', () => {
  const frameWindow = {};
  const ev = (data, source = frameWindow, origin = 'http://127.0.0.1:5179') => ({ data, source, origin });
  assert.equal(frameMessage(ev({ type: 'dm-panel-ready' }), frameWindow, 5179), 'ready');
  assert.equal(frameMessage(ev({ type: 'dm-close-panel' }), frameWindow, 5179), 'close-panel');
  assert.equal(frameMessage(ev({ type: 'dm-close-panel' }, {}), frameWindow, 5179), null);
  assert.equal(frameMessage(ev({ type: 'dm-open-tab' }), frameWindow, 5179), 'open-tab');
  assert.equal(frameMessage(ev({ type: 'dm-unreachable' }), frameWindow, 5179), 'unreachable');
  assert.equal(frameMessage(ev({ type: 'dm-panel-ready' }, {}), frameWindow, 5179), null, 'another window');
  assert.equal(frameMessage(ev({ type: 'dm-panel-ready' }, frameWindow, 'https://evil.example'), frameWindow, 5179), null, 'another origin');
  assert.equal(frameMessage(ev({ type: 'dm-panel-ready' }, frameWindow, 'http://127.0.0.1:5180'), frameWindow, 5179), null, 'another port');
  assert.equal(frameMessage(ev({ type: 'dm-token', token: 'x' }), frameWindow, 5179), null, 'unknown type');
  assert.equal(frameMessage(ev(null), frameWindow, 5179), null);
  assert.equal(frameMessage(ev({ type: 'dm-panel-ready' }, null), null, 5179), null, 'no frame yet');
});

test('close targets only the side panel in its own window', async () => {
  const calls = [];
  await closeListView({ windows: { getCurrent: async () => ({ id: 7 }) }, sidePanel: { close: options => calls.push(options) } });
  assert.deepEqual(calls, [{ windowId: 7 }]);
});

test('open: the side panel for that window, called before anything is awaited', async () => {
  const calls = [];
  const chromeApi = { sidePanel: { open: (o) => { calls.push(o); return Promise.resolve(); } } };
  const pending = openListView({ chromeApi, windowId: 7, fallback: () => calls.push('tab') });
  assert.deepEqual(calls, [{ windowId: 7 }], 'open called synchronously (user gesture)');
  assert.equal(await pending, 'panel');
  assert.deepEqual(calls, [{ windowId: 7 }]);
});

test('open: a tab when there is no side panel, no window, or it refuses', async () => {
  let tabs = 0;
  const fallback = async () => { tabs++; };
  assert.equal(await openListView({ chromeApi: {}, windowId: 7, fallback }), 'tab');
  assert.equal(await openListView({ chromeApi: { sidePanel: { open: async () => {} } }, windowId: undefined, fallback }), 'tab');
  const refusing = { sidePanel: { open: async () => { throw new Error('may only be called in response to a user gesture'); } } };
  const warn = console.warn; console.warn = () => {};
  try { assert.equal(await openListView({ chromeApi: refusing, windowId: 7, fallback }), 'tab'); } finally { console.warn = warn; }
  assert.equal(tabs, 3);
});

test('one load at a time: a call during a load makes exactly one more load after it, not lost', async () => {
  const runs = [];
  let release;
  const load = latestWins(async () => {
    runs.push(runs.length);
    if (runs.length === 1) await new Promise((r) => { release = r; });
  });
  const first = load();
  await Promise.resolve();
  load(); load(); // e.g. token then port saved in Settings while the panel was starting the App
  assert.equal(runs.length, 1);
  release();
  await first;
  assert.deepEqual(runs, [0, 1]);
  await load(); // idle again: runs right away
  assert.deepEqual(runs, [0, 1, 2]);
});

test('one load at a time: a load that throws still lets the next one run', async () => {
  let n = 0;
  const load = latestWins(async () => { n += 1; if (n === 1) throw new Error('boom'); });
  const err = console.error; console.error = () => {};
  try { await load(); } finally { console.error = err; }
  await load();
  assert.equal(n, 2);
});

test('blank frame: says why, from the App\'s answer for /panel', () => {
  assert.equal(stuckText(404, ''), OLD_APP_TEXT); // an App from before /panel: no such route
  assert.equal(stuckText(404, 'Web page not built. Run `npm install && npm run build` in /web.'), NOT_BUILT_TEXT);
  assert.equal(stuckText(200, '<html>'), OLD_PAGE_TEXT); // the page never asked for the token: an older web build
  assert.equal(stuckText(0), NO_LIST_TEXT); // the request itself failed
  assert.equal(stuckText(500, 'boom'), `${NO_LIST_TEXT} The App answered 500.`);
});
