import { test } from 'node:test';
import assert from 'node:assert/strict';
import { noteSentHeaders, sentHeadersFor, playerHeaders, HEADER_MEMORY_MS } from './player.js';

const sent = (requestId, headers) => ({ requestId, requestHeaders: Object.entries(headers).map(([name, value]) => ({ name, value })) });

test('the Referer and Origin Chrome sent are read back when the response starts', () => {
  const m = new Map();
  noteSentHeaders(m, sent('7', { Referer: 'https://player.example/e/abc', Origin: 'https://player.example', Accept: '*/*' }), 1000);
  assert.deepEqual(sentHeadersFor(m, { requestId: '7', initiator: 'https://other.example' }), {
    referrer: 'https://player.example/e/abc',
    origin: 'https://player.example',
  });
});

test('without remembered headers, the initiator (the player frame) is the Referer', () => {
  assert.deepEqual(sentHeadersFor(new Map(), { requestId: '9', initiator: 'https://player.example' }), {
    referrer: 'https://player.example/',
    origin: null,
  });
  assert.deepEqual(sentHeadersFor(new Map(), { requestId: '9', initiator: 'null' }), { referrer: null, origin: null });
  assert.deepEqual(sentHeadersFor(new Map(), { requestId: '9' }), { referrer: null, origin: null });
});

test('an opaque "null" Origin is not passed on', () => {
  const m = new Map();
  noteSentHeaders(m, sent('1', { Origin: 'null' }), 0);
  assert.equal(sentHeadersFor(m, { requestId: '1' }).origin, null);
});

test('requests without Referer or Origin are not remembered, old ones are forgotten', () => {
  const m = new Map();
  noteSentHeaders(m, sent('1', { Accept: '*/*' }), 0);
  assert.equal(m.size, 0);
  noteSentHeaders(m, sent('2', { Referer: 'https://a.example/' }), 0);
  noteSentHeaders(m, sent('3', { Referer: 'https://b.example/' }), HEADER_MEMORY_MS + 1);
  assert.deepEqual([...m.keys()], ['3']);
});

test('the memory stays bounded', () => {
  const m = new Map();
  for (let i = 0; i < 2000; i++) noteSentHeaders(m, sent(String(i), { Referer: 'https://a.example/' }), 0);
  assert.ok(m.size <= 500);
  assert.ok(m.has('1999'));
});

test('player headers go with media entries only', () => {
  const video = { mediaUrl: 'https://cdn.example/x/master.m3u8', referrer: 'https://player.example/e/abc', origin: 'https://player.example' };
  assert.deepEqual(playerHeaders(video, { cookies: 'a=1', userAgent: 'UA' }), {
    referrer: 'https://player.example/e/abc',
    origin: 'https://player.example',
    userAgent: 'UA',
    cookies: 'a=1',
  });
  assert.deepEqual(playerHeaders({ mediaUrl: null, referrer: 'x' }, { cookies: 'a=1', userAgent: 'UA' }), {});
  assert.deepEqual(playerHeaders({ mediaUrl: 'https://cdn.example/a.mp4' }, {}), {});
});
