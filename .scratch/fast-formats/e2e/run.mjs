// Real Chrome for Testing + the real Extension and popup against the delayed video site (server.mjs) and a running App.
//   node run.mjs new   this repo's Extension, App on 5191 (checks + timings)
//   node run.mjs old   an older Extension (OLD_EXTENSION, default /home/user/work/old/extension), App on 5190 (timings only)
// Needs: node server.mjs <media> 150 1500 on 8781; the App(s) running with token testtoken123; yt-dlp and ffmpeg.
// Timings: from the click on a Detected Video in the popup to the picker (or a message) showing, measured in the popup.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const MODE = process.argv[2] === 'old' ? 'old' : 'new';
const EXTENSION = MODE === 'old' ? process.env.OLD_EXTENSION ?? '/home/user/work/old/extension' : path.resolve(HERE, '../../../extension');
const PORT = MODE === 'old' ? 5190 : 5191;
const TOKEN = 'testtoken123';
const CHROME = process.env.CHROME ?? '/home/user/chrome/chrome/linux-160.0.8195.19/chrome-linux64/chrome';
const PROFILE = `/tmp/ff-profile-${MODE}`;
const SITE = 'http://127.0.0.1:8781';
const GREEN = [24, 128, 56, 255];

const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(150); }
  console.log('timeout waiting for', what); return null;
}
const api = async (p, init = {}) => (await fetch(`http://127.0.0.1:${PORT}/api${p}`, { ...init, headers: { 'X-Token': TOKEN, 'Content-Type': 'application/json' } })).json();

fs.rmSync(PROFILE, { recursive: true, force: true });
fs.mkdirSync(`${PROFILE}/Default`, { recursive: true });
fs.writeFileSync(`${PROFILE}/Default/Preferences`, JSON.stringify({ profile: { exit_type: 'Normal' } }));
const chromeProc = spawn(CHROME, [
  `--user-data-dir=${PROFILE}`, '--remote-debugging-port=9341', '--headless=new', '--no-first-run', '--no-default-browser-check',
  '--no-sandbox', '--no-proxy-server', '--autoplay-policy=no-user-gesture-required', '--host-resolver-rules=MAP rr1.googlevideo.com 127.0.0.1:8781',
  `--disable-extensions-except=${EXTENSION}`, `--load-extension=${EXTENSION}`, 'about:blank'], { stdio: 'ignore' });
process.on('exit', () => { try { chromeProc.kill('SIGKILL'); } catch {} });

let browser;
for (let i = 0; i < 60 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9341', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];

// The popup opened as a page: told which tab is "active", and watched (click → picker time, spinner, own fetches).
await ctx.addInitScript(() => {
  if (location.protocol !== 'chrome-extension:' || !location.pathname.endsWith('/popup.html')) return;
  const id = Number(new URLSearchParams(location.hash.slice(1)).get('tab'));
  const query = chrome.tabs.query.bind(chrome.tabs);
  chrome.tabs.query = async (o) => (o?.active ? [{ id }] : query(o));
  const m = (window.__m = { loading: false, clickAt: null, readyAt: null, fetches: 0 });
  const f = window.fetch;
  window.fetch = (u, i) => { if (String(u).includes('/formats')) m.fetches++; return f(u, i); };
  document.addEventListener('click', (e) => {
    if (e.target.closest?.('#videos li')) Object.assign(m, { clickAt: performance.now(), loading: false, readyAt: null });
  }, true);
  new MutationObserver(() => {
    const p = document.getElementById('format-panel');
    if (!p || m.clickAt == null) return;
    if (p.querySelector('.loading')) m.loading = true;
    if (m.readyAt == null && p.querySelector('form, .note')) m.readyAt = performance.now();
  }).observe(document, { subtree: true, childList: true });
});

/** Records the worker's List Formats requests (body, start, end, aborted). Again after a worker restart. */
async function watchWorker() {
  worker = ctx.serviceWorkers().find(isExt) ?? worker;
  await worker.evaluate(() => {
    if (self.__calls) return;
    self.__calls = [];
    const f = self.fetch;
    self.fetch = (u, i) => {
      if (!String(u).includes('/formats')) return f(u, i);
      const rec = { body: JSON.parse(i.body), start: Date.now(), end: null, aborted: false, status: null };
      self.__calls.push(rec);
      i.signal?.addEventListener('abort', () => { rec.aborted = true; });
      return f(u, i).then((r) => { rec.status = r.status; return r; }).finally(() => { rec.end = Date.now(); });
    };
  });
}
const calls = async () => worker.evaluate(() => self.__calls ?? []);

await worker.evaluate(async ([t, p]) => chrome.storage.local.set({ token: t, port: p }), [TOKEN, PORT]);
check('Extension paired', !!(await waitFor(async () => (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'paired', 'paired', 10000)));
await watchWorker();

async function openTab(url) {
  const page = await ctx.newPage();
  await page.goto(url);
  const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u }))[0]?.id, url);
  return { page, tabId };
}
const tabState = async (tabId) => (await worker.evaluate(() => chrome.storage.session.get('tabs'))).tabs?.[tabId];
const preparedOf = async (tabId) => (await worker.evaluate(() => chrome.storage.session.get('prepared'))).prepared?.[tabId] ?? {};
const spotted = (tabId, n = 1) => waitFor(async () => { const v = (await tabState(tabId))?.videos ?? []; return v.length >= n ? v : null; }, 'video spotted');
const badgeColor = (tabId) => worker.evaluate((id) => chrome.action.getBadgeBackgroundColor({ tabId: id }), tabId);

async function openPopup(tabId) {
  const url = `chrome-extension://${extId}/src/popup.html#tab=${tabId}`;
  const opened = ctx.waitForEvent('page', { predicate: (p) => p.url() === url });
  await worker.evaluate((u) => chrome.windows.create({ url: u, focused: false, width: 400, height: 600 }), url);
  const popup = await opened;
  await popup.waitForSelector('#videos li');
  return popup;
}

/** Clicks the popup entry matching `which` ('page' or a part of its media URL); returns the time to the picker. */
async function clickEntry(popup, which) {
  const li = which === 'page'
    ? popup.locator('#videos li', { has: popup.locator('.kind', { hasText: 'page' }) }).first()
    : popup.locator(`#videos li[title*="${which}"]`).first();
  await li.click();
  await popup.waitForFunction(() => window.__m.readyAt != null, null, { timeout: 120000 });
  const m = await popup.evaluate(() => window.__m);
  return { ms: Math.round(m.readyAt - m.clickAt), loading: m.loading, fetches: m.fetches, text: (await popup.locator('#format-panel').innerText()).slice(0, 120) };
}

const CASES = [
  { name: 'plain mp4', page: '/w/plain', entry: 'moovend.mp4' },
  { name: 'hls ts', page: '/w/ts', entry: 'index.m3u8' },
  { name: 'hls master', page: '/w/fm', entry: 'master.m3u8' },
  { name: 'hosting player', page: '/w/host', entry: 'master.m3u8' },
  { name: 'youtube-style page', page: '/w/yt', entry: 'page' },
];
const timings = [];

for (const c of CASES) {
  for (const wait of [4000, 0]) {
    const { page, tabId } = await openTab(`${SITE}${c.page}?w=${wait}`);
    if (c.entry === 'page') await sleep(1000); // the stream starts; nothing is listed for it
    else await spotted(tabId);
    await sleep(wait);
    const before = (await calls()).length;
    const prep = await preparedOf(tabId);
    const color = await badgeColor(tabId);
    const popup = await openPopup(tabId);
    if (MODE === 'new' && wait && c.name === 'hls master') {
      const line = await popup.locator('#videos li[title*="master.m3u8"] .detail').innerText();
      check('Popup list shows the best quality once ready', line === 'Stream · master.m3u8 · up to 720p', line);
    }
    const t = await clickEntry(popup, c.entry);
    timings.push({ mode: MODE, case: c.name, openedAfterMs: wait, ...t });
    console.log(`TIME ${MODE} ${c.name} popup opened ${wait / 1000}s after the video was found: ${t.ms} ms${t.loading ? ' (spinner)' : ''} — ${t.text.replace(/\n/g, ' | ')}`);
    if (MODE === 'new') {
      const states = Object.values(prep).map((p) => p.state);
      if (wait) {
        check(`${c.name}: prepared in the background before the popup opened`, states.includes('ready') || (c.entry === 'page' && states.includes('unsupported')), JSON.stringify(states));
        check(`${c.name}: picker drawn at once, no spinner`, !t.loading && t.ms < 300, `${t.ms} ms`);
        if (states.includes('ready')) check(`${c.name}: badge green`, JSON.stringify(color) === JSON.stringify(GREEN), JSON.stringify(color));
      } else {
        // The click asks at once; the preparing that follows must not ask again.
        await sleep(2500);
        const all = (await calls()).slice(before);
        const mine = all.filter((r) => (c.entry === 'page' ? !r.body.mediaUrl : r.body.mediaUrl?.includes(c.entry)));
        check(`${c.name}: click right away: one request, not asked again by the preparing`, t.fetches === 0 && mine.length === 1, `popup fetches ${t.fetches}, requests for it ${mine.length} (all entries ${all.length})`);
      }
    }
    await popup.close();
    await page.close();
  }
}

if (MODE === 'new') {
  // Download from a prepared picker, with real yt-dlp.
  {
    const { page, tabId } = await openTab(`${SITE}/w/fm?dl=1`);
    await spotted(tabId);
    await waitFor(async () => Object.values(await preparedOf(tabId)).some((p) => p.state === 'ready'), 'prepared');
    const popup = await openPopup(tabId);
    await clickEntry(popup, 'master.m3u8');
    const label = await popup.locator('form .format .label').first().innerText();
    const known = new Set((await api('/downloads')).map((d) => d.id));
    await popup.locator('form button[value=download]').click();
    const again = await popup.waitForSelector('.note.ok, button:has-text("Download anyway")', { timeout: 20000 }).catch(() => null);
    if (again && (await again.innerText()).includes('Download anyway')) await again.click();
    const d0 = await waitFor(async () => (await api('/downloads')).find((d) => !known.has(d.id)), 'new download');
    const d = d0 && await waitFor(async () => { const x = (await api('/downloads')).find((y) => y.id === d0.id); return x && !['Waiting', 'Downloading'].includes(x.state) ? x : null; }, 'download done', 120000);
    let probe = '';
    if (d?.state === 'Done') probe = execFileSync('ffprobe', ['-v', 'error', '-show_entries', 'stream=codec_type:format=duration', '-of', 'csv=p=0', d.filePath], { encoding: 'utf8' }).replace(/\n/g, ' ');
    check('Download from the prepared picker completes with real yt-dlp', d?.state === 'Done' && probe.includes('video') && probe.includes('audio'), `${label} → ${d?.state} ${d?.filePath ?? ''} ${probe}`);
    await popup.close();
    await page.close();
  }

  // A click while the entry is being prepared waits for that request instead of sending a second one.
  {
    const before = (await calls()).length;
    const { page, tabId } = await openTab(`${SITE}/w/yt?join=1`);
    const started = await waitFor(async () => (await calls()).slice(before).find((r) => r.body.pageUrl?.includes('join=1') && r.end == null), 'page entry being prepared');
    const popup = await openPopup(tabId);
    const t = await clickEntry(popup, 'page');
    const mine = (await calls()).slice(before).filter((r) => r.body.pageUrl?.includes('join=1'));
    check('Click during preparing joins the running request', !!started && mine.length === 1 && t.fetches === 0 && t.text.includes('Download'), `${mine.length} requests, ${t.ms} ms to the picker`);
    await popup.close();
    await page.close();
  }

  // Eight videos on one page: three asked, never more than two at once.
  {
    const before = (await calls()).length;
    const { page, tabId } = await openTab(`${SITE}/w/many`);
    await spotted(tabId, 8);
    await sleep(5000);
    const mine = (await calls()).slice(before).filter((r) => r.body.mediaUrl?.includes('moovend.mp4?n='));
    let most = 0;
    for (const a of mine) most = Math.max(most, mine.filter((b) => b.start <= a.start && (b.end ?? Infinity) > a.start).length);
    check('Page with 8 videos: 3 asked in advance', mine.length === 3, mine.map((r) => r.body.mediaUrl.split('?')[1]).join(','));
    check('Page with 8 videos: at most 2 requests at once', most <= 2, `most at once: ${most}`);
    check('Requests send the kind', mine.every((r) => r.body.kind === 'mp4'));
    await page.close();
  }

  // Leaving the page aborts what was being prepared and drops it.
  {
    const before = (await calls()).length;
    const { page, tabId } = await openTab(`${SITE}/w/yt?leave=1`);
    const started = await waitFor(async () => (await calls()).slice(before).find((r) => r.body.pageUrl?.includes('leave=1') && !r.body.mediaUrl), 'page entry asked');
    await page.goto(`${SITE}/w/plain?after=1`);
    await sleep(800);
    const rec = (await calls()).slice(before).find((r) => r.body.pageUrl?.includes('leave=1'));
    const keys = Object.keys(await preparedOf(tabId));
    check('Leaving the page aborts its preparing request', !!started && rec?.aborted === true, JSON.stringify(rec ?? {}));
    check('Leaving the page drops what was prepared for it', !keys.some((k) => k.includes('leave=1')), keys.join(','));
    await page.close();
  }

  // Setting off: nothing is asked in advance.
  {
    await worker.evaluate(() => chrome.storage.local.set({ prepareEnabled: false }));
    const before = (await calls()).length;
    const { page, tabId } = await openTab(`${SITE}/w/ts?off=1`);
    await spotted(tabId);
    await sleep(3500);
    const mine = (await calls()).slice(before);
    check('Setting off: nothing asked in advance', mine.length === 0, `${mine.length} requests`);
    check('Setting off: badge stays blue', JSON.stringify(await badgeColor(tabId)) !== JSON.stringify(GREEN));
    const popup = await openPopup(tabId);
    const t = await clickEntry(popup, 'index.m3u8');
    check('Setting off: a click still lists the Formats', t.text.includes('Download'), `${t.ms} ms`);
    await popup.close();
    await page.close();
    await worker.evaluate(() => chrome.storage.local.set({ prepareEnabled: true }));
  }

  // The settings page shows the switch, on by default.
  {
    const opts = await ctx.newPage();
    await opts.goto(`chrome-extension://${extId}/src/options.html`);
    const box = opts.locator('#prepare');
    check('Settings page: "Prepare video info in advance" switch, on', (await box.isChecked()) && (await opts.locator('label.switch').innerText()).includes('Prepare video info in advance'));
    await opts.close();
  }
}

fs.writeFileSync(`/tmp/ff-timings-${MODE}.json`, JSON.stringify(timings, null, 1));
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
await browser.close().catch(() => {});
process.exit(failed.length ? 1 : 0);
