import { test } from 'node:test';
import assert from 'node:assert/strict';
import { listUrl, isListTab, pickListTab, needsReload, appRunning, openList, LIST_TITLE } from './applist.js';

const PORT = 5179;

test('the list lives at the App root on its port', () => {
  assert.equal(listUrl(5179), 'http://127.0.0.1:5179/');
  assert.equal(listUrl(6000), 'http://127.0.0.1:6000/');
});

test('a tab on the App root or index.html, under any loopback name, is the list', () => {
  for (const url of ['http://127.0.0.1:5179/', 'http://localhost:5179/', 'http://[::1]:5179/', 'http://127.0.0.1:5179/index.html', 'http://127.0.0.1:5179/#x'])
    assert.ok(isListTab({ url }, PORT), url);
});

test('other ports, hosts, API or playback paths and odd URLs are not the list', () => {
  for (const url of ['http://127.0.0.1:5180/', 'https://127.0.0.1:5179/', 'http://example.com:5179/', 'http://127.0.0.1:5179/api/health', 'http://127.0.0.1:5179/play/1/k', 'chrome://newtab/', '', undefined])
    assert.ok(!isListTab({ url }, PORT), String(url));
});

test('a tab still loading the list counts by its pending URL', () => {
  assert.ok(isListTab({ url: '', pendingUrl: 'http://127.0.0.1:5179/' }, PORT));
});

test('the list tab in the current window wins, then the most recently used', () => {
  const tabs = [
    { id: 1, windowId: 2, url: 'http://127.0.0.1:5179/', lastAccessed: 300 },
    { id: 2, windowId: 1, url: 'http://127.0.0.1:5179/', lastAccessed: 100 },
    { id: 3, windowId: 1, url: 'http://localhost:5179/', lastAccessed: 200 },
    { id: 4, windowId: 1, url: 'https://example.com/', lastAccessed: 999 },
  ];
  assert.equal(pickListTab(tabs, PORT, 1).id, 3);
  assert.equal(pickListTab(tabs, PORT, 9).id, 1);
  assert.equal(pickListTab([tabs[3]], PORT, 1), null);
});

test('a loaded tab with another title shows an error page and is reloaded', () => {
  assert.ok(!needsReload({ status: 'complete', title: LIST_TITLE }));
  assert.ok(needsReload({ status: 'complete', title: '127.0.0.1' }));
  assert.ok(!needsReload({ status: 'loading', title: '127.0.0.1' }));
});

test('the App counts as running on any HTTP answer, even 401, and offline on a network error', async () => {
  const urls = [];
  assert.equal(await appRunning(PORT, { fetchFn: async (u) => (urls.push(u), { status: 401 }) }), true);
  assert.deepEqual(urls, ['http://127.0.0.1:5179/api/health']);
  assert.equal(await appRunning(PORT, { fetchFn: async () => { throw new TypeError('Failed to fetch'); } }), false);
});

test('the App counts as offline when it does not answer in time', async () => {
  const hang = (_u, { signal }) => new Promise((_, reject) => signal.addEventListener('abort', () => reject(new Error('aborted'))));
  assert.equal(await appRunning(PORT, { fetchFn: hang, timeoutMs: 20 }), false);
});

function fakeChrome(tabs) {
  const calls = [];
  return {
    calls,
    tabs: {
      query: async () => tabs,
      create: async (p) => calls.push(['create', p]),
      update: async (id, p) => calls.push(['update', id, p]),
      reload: async (id) => calls.push(['reload', id]),
    },
    windows: { update: async (id, p) => calls.push(['window', id, p]) },
  };
}
const up = async () => ({ status: 200 });

test('the Side Panel query follows both new and reused list tabs', async () => {
  const query = 'location=5&state=Waiting&tag=music&tag=piano&sort=name';
  const url = listUrl(PORT) + '?' + query;
  const fresh = fakeChrome([]);
  await openList({ chromeApi: fresh, port: PORT, fetchFn: up, query });
  assert.deepEqual(fresh.calls, [['create', { url }]]);
  const existing = fakeChrome([{ id: 1, windowId: 3, url }]);
  await openList({ chromeApi: existing, port: PORT, fetchFn: up, query: '' });
  assert.deepEqual(existing.calls[0], ['update', 1, { active: true, url: listUrl(PORT) }]);
});
const down = async () => { throw new TypeError('Failed to fetch'); };

test('with no list tab open, a new tab opens on the list in the current window', async () => {
  const c = fakeChrome([{ id: 4, windowId: 1, url: 'https://example.com/' }]);
  assert.equal(await openList({ chromeApi: c, port: PORT, windowId: 1, fetchFn: up }), 'opened');
  assert.deepEqual(c.calls, [['create', { url: 'http://127.0.0.1:5179/', windowId: 1 }]]);
});

test('an open list tab is brought forward instead of opening another', async () => {
  const c = fakeChrome([{ id: 3, windowId: 2, url: 'http://127.0.0.1:5179/', status: 'complete', title: LIST_TITLE }]);
  assert.equal(await openList({ chromeApi: c, port: PORT, windowId: 1, fetchFn: up }), 'focused');
  assert.deepEqual(c.calls, [['update', 3, { active: true }], ['window', 2, { focused: true }]]);
});

test('an open list tab stuck on an error page is reloaded when brought forward', async () => {
  const c = fakeChrome([{ id: 3, windowId: 1, url: 'http://127.0.0.1:5179/', status: 'complete', title: '127.0.0.1' }]);
  assert.equal(await openList({ chromeApi: c, port: PORT, windowId: 1, fetchFn: up }), 'focused');
  assert.deepEqual(c.calls, [['update', 3, { active: true }], ['reload', 3], ['window', 1, { focused: true }]]);
});

test('when the App is not running nothing opens', async () => {
  const c = fakeChrome([]);
  assert.equal(await openList({ chromeApi: c, port: PORT, windowId: 1, fetchFn: down }), 'offline');
  assert.deepEqual(c.calls, []);
});
