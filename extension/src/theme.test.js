import { test } from 'node:test';
import assert from 'node:assert/strict';
import { knownTheme, themeStep, sentDone } from './theme.js';

test('knownTheme: the three names only', () => {
  assert.equal(knownTheme('dark'), 'dark');
  assert.equal(knownTheme('light'), 'light');
  assert.equal(knownTheme('system'), 'system');
  assert.equal(knownTheme('Dark'), null);
  assert.equal(knownTheme(undefined), null);
});

test('a choice made in the Extension is sent to the App, even if the App has another', () => {
  assert.deepEqual(themeStep({ local: 'dark', pending: true, appTheme: 'light' }), { send: 'dark' });
  assert.deepEqual(themeStep({ local: 'dark', pending: true }), { send: 'dark' });
  assert.deepEqual(themeStep({ local: 'junk', pending: true }), { send: 'system' });
});

test("otherwise the App's choice (made on its page) is copied", () => {
  assert.deepEqual(themeStep({ local: 'system', appTheme: 'dark' }), { adopt: 'dark' });
  assert.deepEqual(themeStep({ appTheme: 'light' }), { adopt: 'light' });
  assert.equal(themeStep({ local: 'dark', appTheme: 'dark' }), null);
});

test('an older App (no theme) or a strange one changes nothing', () => {
  assert.equal(themeStep({ local: 'dark' }), null);
  assert.equal(themeStep({ local: 'dark', appTheme: 'purple' }), null);
  assert.equal(themeStep({}), null);
});

test('sentDone: only the theme that was sent, once the App answered', () => {
  assert.equal(sentDone({ sent: 'dark', now: 'dark', status: 200 }), true);
  assert.equal(sentDone({ sent: 'dark', now: 'light', status: 200 }), false); // changed again meanwhile
  assert.equal(sentDone({ sent: 'dark', now: 'dark', status: 400 }), true);
  assert.equal(sentDone({ sent: 'dark', now: 'dark', status: 500 }), false);
  assert.equal(sentDone({ sent: 'dark', now: 'dark', status: 401 }), false); // token changed: sent again once paired
  assert.equal(sentDone({ sent: 'dark', now: 'dark', status: undefined }), false); // no answer (App stopped)
});
