import test from 'node:test';
import assert from 'node:assert/strict';
import { showCaptureNotice, showPickerNotice, renderCaptureNotice } from './captureNotice.js';
import { createOutcome } from './picker.js';
import { fileBody } from './capture.js';

test('video picker confirms accepted downloads on the original YouTube tab only', async () => {
  const tab = { id: 17, url: 'https://www.youtube.com/watch?v=example' };
  const scripts = [];
  let captureNotice = true;
  const browser = {
    storage: { local: { get: async () => ({ captureNotice }) } },
    scripting: { executeScript: async script => { scripts.push(script); return [{ result: true }]; } },
  };
  const body = { title: 'Example video', state: 'Downloading' };
  const accepted = createOutcome({ status: 201, body });
  assert.equal(await showPickerNotice(accepted, tab, browser), true);
  await showPickerNotice(createOutcome({ status: 409, body: { error: 'duplicate' } }), tab, browser);
  await showPickerNotice(createOutcome({ status: 500 }), tab, browser);
  await showPickerNotice(accepted, { ...tab, incognito: true }, browser);
  captureNotice = false;
  assert.equal(await showPickerNotice(accepted, tab, browser), false);
  assert.deepEqual(scripts, [{
    target: { tabId: 17 },
    func: renderCaptureNotice,
    args: ['https://www.youtube.com', body.title, false],
  }]);
});

const source = 'https://files.example/download';
const download = { title: 'clip.mp4', state: 'Waiting', mediaUrl: 'https://private.example/' };

async function injections(tab, settings = {}, referrer = source) {
  const scripts = [];
  await showCaptureNotice(download, referrer, {
    storage: { local: { get: async () => settings } },
    tabs: { query: async query => {
      assert.deepEqual(query, { active: true, lastFocusedWindow: true });
      return [tab];
    } },
    scripting: { executeScript: async script => { scripts.push(script); return [{ result: true }]; } },
  });
  return scripts;
}

test('only a confirmed render suppresses the fallback', async () => {
  const tab = { id: 3, url: source };
  for (const result of [false, undefined, true]) {
    const browser = {
      storage: { local: { get: async () => ({}) } },
      tabs: { query: async () => [tab] },
      scripting: { executeScript: async () => [{ result }] },
    };
    assert.equal(await showCaptureNotice(download, source, browser), result === true);
    assert.equal(await showPickerNotice({ kind: 'created', download }, tab, browser), result === true);
  }
});

test('a confirmation targets the active page and sends only the display data', async () => {
  assert.deepEqual(await injections({ id: 3, url: source }), [{
    target: { tabId: 3 },
    func: renderCaptureNotice,
    args: ['https://files.example', 'clip.mp4', true],
  }]);
});

test('switching sites or missing a referrer keeps the filename private', async () => {
  const tab = { id: 4, url: 'https://other.example/' };
  for (const referrer of [source, '', 'https://other.example.evil/']) {
    const [script] = await injections(tab, {}, referrer);
    assert.deepEqual(script.args, ['https://other.example', '', true]);
  }
});

test('Download anyway keeps the original referrer for same-site filenames only', async () => {
  const body = fileBody({ url: 'https://cdn.example/clip.mp4', referrer: source }, [], 'test');
  const [same] = await injections({ id: 3, url: source }, {}, body.referrer);
  const [other] = await injections({ id: 4, url: 'https://other.example/' }, {}, body.referrer);
  assert.equal(same.args[1], download.title);
  assert.equal(other.args[1], '');
});

test('skip private, missing and browser tabs and honor the opt-out', async () => {
  const tab = { id: 5, url: source };
  for (const target of [undefined, { ...tab, incognito: true }, { ...tab, url: 'chrome://settings/' }])
    assert.deepEqual(await injections(target), []);
  assert.deepEqual(await injections(tab, { captureNotice: false }), []);
});
