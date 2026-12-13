import { test } from 'node:test';
import assert from 'node:assert/strict';
import { pairOutcome, autoPair, newPort, makeEnsureApp, PAIR_RETRY_MS, PAIR_NOT_SET_UP_TEXT } from './pairing.js';
import { HOST_NAME, startApp } from './launch.js';

test('a paired reply gives the token and port', () => {
  assert.deepEqual(pairOutcome({ reply: { status: 'paired', token: 'tok', port: 5179 } }), { kind: 'paired', token: 'tok', port: 5179 });
});

test('a Native Host Chrome does not know, or does not let this Extension use, is not set up', () => {
  for (const message of ['Specified native messaging host not found.', 'Access to the specified native messaging host is forbidden.'])
    assert.deepEqual(pairOutcome({ error: new Error(message) }), { kind: 'not-set-up', message: PAIR_NOT_SET_UP_TEXT });
});

test('a refusal from the App passes on its text; a broken reply fails', () => {
  assert.deepEqual(pairOutcome({ reply: { status: 'failed', message: "The App hasn't run yet." } }), { kind: 'failed', message: "The App hasn't run yet." });
  for (const reply of [undefined, { status: 'paired', port: 5179 }, { status: 'paired', token: 'tok', port: 0 }, { status: 'paired', token: 'tok', port: '5179' }])
    assert.equal(pairOutcome({ reply }).kind, 'failed');
  assert.match(pairOutcome({ error: new Error('Native host has exited.') }).message, /Native host has exited/);
});

function fakeChrome(reply) {
  const sent = [];
  const saved = {};
  return {
    sent,
    saved,
    runtime: { sendNativeMessage: async (host, msg) => { sent.push([host, msg]); return typeof reply === 'function' ? reply() : reply; } },
    storage: { local: { set: async (o) => Object.assign(saved, o) } },
  };
}

test('autoPair asks the Native Host by name, saves the token and port, and does not hand the token back', async () => {
  const chromeApi = fakeChrome({ status: 'paired', token: 'secret', port: 5200 });
  const out = await autoPair({ chromeApi });
  assert.deepEqual(out, { kind: 'paired', port: 5200 });
  assert.deepEqual(chromeApi.sent, [[HOST_NAME, { type: 'pair' }]]);
  assert.deepEqual(chromeApi.saved, { token: 'secret', port: 5200, pairedBy: 'auto' });
});

test('autoPair saves nothing when it does not pair, never throws, and gives up after its timeout', async () => {
  const refused = fakeChrome({ status: 'failed', message: 'no' });
  assert.equal((await autoPair({ chromeApi: refused })).kind, 'failed');
  assert.deepEqual(refused.saved, {});

  const missing = fakeChrome(() => { throw new Error('Specified native messaging host not found.'); });
  assert.equal((await autoPair({ chromeApi: missing })).kind, 'not-set-up');

  const silent = fakeChrome(() => new Promise(() => {}));
  const out = await autoPair({ chromeApi: silent, timeoutMs: 20 });
  assert.equal(out.kind, 'failed');
  assert.match(out.message, /no answer in time/);
});

test('a port from the Native Host is adopted only when it is valid and different', () => {
  assert.equal(newPort(5200, 5179), 5200);
  assert.equal(newPort(5179, 5179), null);
  assert.equal(newPort(undefined, 5179), null);
  assert.equal(newPort(70000, 5179), null);
});

test('startApp passes on the port of the App it started', async () => {
  const chromeApi = { runtime: { sendNativeMessage: async () => ({ status: 'started', port: 5200 }) } };
  assert.deepEqual(await startApp({ chromeApi }), { kind: 'started', port: 5200 });
});

/** ensureApp with scripted Health answers; records the steps. */
function scripted(healths, { pair = { kind: 'paired', port: 1 }, start = { kind: 'started' }, clock = { t: 1000 } } = {}) {
  const steps = [];
  const queue = [...healths];
  const ensure = makeEnsureApp({
    refreshHealth: async () => { const h = queue.shift() ?? 'paired'; steps.push(`health:${h}`); return h; },
    pair: async () => { steps.push('pair'); return pair; },
    start: async () => { steps.push('start'); return start; },
    now: () => clock.t,
  });
  return { ensure, steps, clock, queue };
}

test('paired and answering: nothing else happens', async () => {
  const { ensure, steps } = scripted(['paired']);
  assert.deepEqual(await ensure(), { health: 'paired' });
  assert.deepEqual(steps, ['health:paired']);
});

test('not paired and App offline: pair first, then start', async () => {
  const { ensure, steps } = scripted(['unpaired', 'offline', 'paired']);
  const out = await ensure();
  assert.equal(out.health, 'paired');
  assert.equal(out.pair.kind, 'paired');
  assert.equal(out.start.kind, 'started');
  assert.deepEqual(steps, ['health:unpaired', 'pair', 'health:offline', 'start', 'health:paired']);
});

test('offline with an old token: start, then pair when the started App refuses it', async () => {
  const { ensure, steps } = scripted(['offline', 'bad-token', 'paired']);
  assert.equal((await ensure()).health, 'paired');
  assert.deepEqual(steps, ['health:offline', 'start', 'health:bad-token', 'pair', 'health:paired']);
});

test('a pair that did not work is not tried again by itself for a minute', async () => {
  const failed = { kind: 'not-set-up', message: 'x' };
  const { ensure, steps, clock, queue } = scripted(['unpaired'], { pair: failed });
  const first = await ensure();
  assert.equal(first.health, 'unpaired');
  assert.equal(first.pair, failed);
  assert.deepEqual(steps, ['health:unpaired', 'pair']);

  steps.length = 0;
  queue.push('unpaired');
  clock.t += PAIR_RETRY_MS - 1;
  assert.deepEqual(await ensure(), { health: 'unpaired' });
  assert.deepEqual(steps, ['health:unpaired']);

  steps.length = 0;
  queue.push('unpaired');
  clock.t += 1;
  await ensure();
  assert.deepEqual(steps, ['health:unpaired', 'pair']);
});
