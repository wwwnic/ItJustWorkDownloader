import { test } from 'node:test';
import assert from 'node:assert/strict';
import { healthFromResponse, badgeFor } from './health.js';

test('App answers OK: paired', () => {
  assert.equal(healthFromResponse({ status: 200 }), 'paired');
});

test('App rejects the token: bad-token (App is running)', () => {
  assert.equal(healthFromResponse({ status: 401 }), 'bad-token');
});

test('App unreachable or timed out: offline', () => {
  assert.equal(healthFromResponse({ error: new TypeError('Failed to fetch') }), 'offline');
  assert.equal(healthFromResponse({ status: 500 }), 'offline');
});

test('no token saved yet: unpaired, without asking the App', () => {
  assert.equal(healthFromResponse({ noToken: true }), 'unpaired');
});

test('badge shows the Detected Video count when paired', () => {
  assert.deepEqual(badgeFor('paired', 3), { text: '3', color: '#1a73e8' });
  assert.deepEqual(badgeFor('paired', 0), { text: '', color: '#1a73e8' });
});

test('badge shows "off" when the App is offline', () => {
  assert.deepEqual(badgeFor('offline', 3), { text: 'off', color: '#777777' });
});

test('badge shows "key" when the token is wrong or missing', () => {
  assert.deepEqual(badgeFor('bad-token', 3), { text: 'key', color: '#d93025' });
  assert.deepEqual(badgeFor('unpaired', 0), { text: 'key', color: '#d93025' });
});

test('paired with Formats ready for one of the videos: green badge, same count', () => {
  assert.deepEqual(badgeFor('paired', 3, 1), { text: '3', color: '#188038' });
  assert.deepEqual(badgeFor('paired', 3, 0), { text: '3', color: '#1a73e8' });
  assert.deepEqual(badgeFor('offline', 3, 2), { text: 'off', color: '#777777' });
});
