// Real-Chrome check for dark-theme: Chrome for Testing + the real Extension + the published App. Every surface in
// both themes: the theme reaches each one, the choice is shared both ways (App page <-> Extension, also while the App
// is stopped), and every text on screen is readable (WCAG contrast: 4.5, or 3 for large text).
// Env: E2E_ROOT (work folder), APP_OUT (published App), CHROME (chrome binary), EXT (extension folder), SHOTS
// (screenshot folder). Run under xvfb-run.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = process.env.E2E_ROOT ?? '/tmp/dark-e2e';
const APP_OUT = process.env.APP_OUT ?? '/home/user/app-out';
const CHROME = process.env.CHROME;
const EXT = process.env.EXT ?? path.resolve(import.meta.dirname, '../../../extension');
const SHOTS = process.env.SHOTS ?? `${ROOT}/shots`;
const APPDATA = `${ROOT}/appdata`, MEDIA = `${ROOT}/media`;
const PORT = 5183, SITE = 8795, CDP = 9337, SITE_URL = `http://127.0.0.1:${SITE}`, APP_URL = `http://127.0.0.1:${PORT}`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

fs.rmSync(ROOT, { recursive: true, force: true });
for (const d of [APPDATA, MEDIA, SHOTS, `${ROOT}/profile/Default`]) fs.mkdirSync(d, { recursive: true });
execFileSync('ffmpeg', ['-v', 'error', '-y', '-f', 'lavfi', '-i', 'testsrc2=size=640x360:rate=25:duration=12', '-c:v', 'libx264',
  '-pix_fmt', 'yuv420p', '-movflags', '+faststart', '-an', `${MEDIA}/clip.mp4`]);

// A yt-dlp that starts but can't download anything: gives a Failed row.
fs.writeFileSync(`${ROOT}/yt-dlp`, '#!/bin/sh\nif [ "$1" = "--version" ]; then echo 2026.01.01; exit 0; fi\necho "ERROR: This video is unavailable" >&2\nexit 1\n', { mode: 0o755 });
fs.writeFileSync(`${APPDATA}/settings.json`, JSON.stringify({ DownloadFolder: `${ROOT}/dl`, Port: PORT, YtDlpPath: `${ROOT}/yt-dlp`, FfmpegPath: 'ffmpeg' }));
let app = null;
function startApp() {
  app = spawn(`${APP_OUT}/DownloadManager.App`, [`--SettingsPath=${APPDATA}/settings.json`, '--LoginStart=off'], { cwd: APP_OUT, stdio: ['ignore', 'ignore', 'pipe'] });
  app.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
}
async function appUp() {
  for (let i = 0; i < 100; i++) { try { await fetch(`${APP_URL}/api/health`); return true; } catch { await sleep(200); } }
  return false;
}
startApp();
const site = spawn('node', [path.join(import.meta.dirname, 'site.mjs'), String(SITE), ROOT], { stdio: 'inherit' });
fs.writeFileSync(`${ROOT}/profile/Default/Preferences`, JSON.stringify({ profile: { exit_type: 'Normal' } }));
const chromeProc = spawn(CHROME, [`--user-data-dir=${ROOT}/profile`, `--remote-debugging-port=${CDP}`, '--no-first-run', '--no-default-browser-check',
  '--no-sandbox', '--autoplay-policy=no-user-gesture-required', `--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, 'about:blank'], { stdio: 'ignore' });
process.on('exit', () => { for (const p of [app, site, chromeProc]) try { p.kill('SIGKILL'); } catch {} });

await appUp();
await sleep(300);
const token = JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Token;
const appApi = async (p, init = {}) => {
  const res = await fetch(`${APP_URL}/api${p}`, { ...init, headers: { 'X-Token': token, 'Content-Type': 'application/json', ...init.headers } });
  return res.status === 204 ? null : res.json();
};
const savedTheme = () => JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Theme;

let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP(`http://127.0.0.1:${CDP}`, { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
const EXT_URL = `chrome-extension://${extId}/src`;
await worker.evaluate(async ([t, p]) => chrome.storage.local.set({ token: t, port: p }), [token, PORT]);
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn().catch(() => null); if (v) return v; await sleep(200); }
  console.log('timeout waiting for', what); return null;
}
const extLocal = (keys) => worker.evaluate((k) => chrome.storage.local.get(k), keys);
const healthNow = async () => (await worker.evaluate(() => chrome.storage.session.get('health'))).health;
check('paired', !!(await waitFor(async () => (await healthNow()) === 'paired', 'paired', 15000)));

// ---- downloads for the list: done, downloading, paused, failed ----
await appApi('/downloads/file', { method: 'POST', body: JSON.stringify({ url: `${SITE_URL}/media/clip.mp4`, fileName: 'Holiday clip.mp4' }) });
const paused = await appApi('/downloads/file', { method: 'POST', body: JSON.stringify({ url: `${SITE_URL}/slow/second.bin`, fileName: 'Paused file.bin' }) });
await appApi('/downloads/file', { method: 'POST', body: JSON.stringify({ url: `${SITE_URL}/slow/big.bin`, fileName: 'Big file downloading.bin' }) });
await appApi('/downloads', { method: 'POST', body: JSON.stringify({ pageUrl: `${SITE_URL}/page`, formatId: 'best', title: 'A video that could not download' }) });
await sleep(1500);
await appApi(`/downloads/${paused.download?.id ?? paused.id}/pause`, { method: 'POST' });
const states = await waitFor(async () => {
  const list = await appApi('/downloads');
  const s = new Set(list.map((d) => d.state));
  return ['Done', 'Downloading', 'Paused', 'Failed'].every((x) => s.has(x)) ? [...s] : null;
}, 'four states', 30000);
check('downloads in four states', !!states, JSON.stringify(states));

// ---- contrast: every visible text against what is really behind it ----
function contrastProblems() {
  const parse = (c) => {
    const m = /rgba?\(([^)]+)\)/.exec(c);
    if (!m) return null;
    const p = m[1].split(/[\s,/]+/).filter(Boolean).map(Number);
    return { r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1 };
  };
  const over = (top, under) => ({ r: top.r * top.a + under.r * (1 - top.a), g: top.g * top.a + under.g * (1 - top.a), b: top.b * top.a + under.b * (1 - top.a), a: 1 });
  const lum = ({ r, g, b }) => {
    const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; };
    return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
  };
  function backgroundOf(el) {
    const layers = [];
    for (let n = el; n; n = n.parentElement) {
      const bg = parse(getComputedStyle(n).backgroundColor);
      if (bg && bg.a > 0) { layers.push(bg); if (bg.a >= 1) break; }
    }
    let base = { r: 255, g: 255, b: 255, a: 1 };
    if (!layers.length || layers[layers.length - 1].a < 1) {
      const dark = getComputedStyle(document.documentElement).colorScheme.includes('dark') && matchMedia('(prefers-color-scheme: dark)').matches;
      base = dark ? { r: 18, g: 18, b: 18, a: 1 } : base;
    }
    return layers.reverse().reduce((acc, l) => over(l, acc), base);
  }
  const out = [];
  for (const el of document.querySelectorAll('body *')) {
    if (el.closest('video, img, svg, script, style, [hidden]')) continue;
    const own = [...el.childNodes].filter((n) => n.nodeType === 3 && n.textContent.trim()).map((n) => n.textContent.trim()).join(' ');
    if (!own || !el.getClientRects().length) continue;
    const cs = getComputedStyle(el);
    if (cs.visibility === 'hidden' || Number(cs.opacity) === 0 || el.closest(':disabled')) continue;
    const fg0 = parse(cs.color);
    if (!fg0) continue;
    const bg = backgroundOf(el);
    const fg = over(fg0, bg);
    const [a, b] = [lum(fg), lum(bg)].sort((x, y) => y - x);
    const ratio = (a + 0.05) / (b + 0.05);
    const size = parseFloat(cs.fontSize), bold = Number(cs.fontWeight) >= 700;
    const need = size >= 24 || (size >= 18.66 && bold) ? 3 : 4.5;
    if (ratio < need) out.push(`${own.slice(0, 40)} ${ratio.toFixed(2)} < ${need} (${cs.color} on rgb(${Math.round(bg.r)},${Math.round(bg.g)},${Math.round(bg.b)}))`);
  }
  return out;
}
async function readable(name, target) {
  const problems = await target.evaluate(contrastProblems);
  check(`readable: ${name}`, problems.length === 0, problems.slice(0, 6).join(' | '));
}
const bgOf = (target, sel = 'body') => target.evaluate((s) => getComputedStyle(document.querySelector(s)).backgroundColor, sel);
const themeAttr = (target) => target.evaluate(() => document.documentElement.dataset.theme);
const shot = async (target, name) => { await target.screenshot({ path: `${SHOTS}/${name}.png` }); };

// ---- 1. The App's page, nothing chosen: follows the system ----
const list = await ctx.newPage();
await list.setViewportSize({ width: 1280, height: 720 });
await list.emulateMedia({ colorScheme: 'dark' });
await list.goto(`${APP_URL}/`);
await list.waitForSelector('tbody tr');
check('page: nothing chosen = system', (await themeAttr(list)) === 'system');
check('page follows a dark system', (await bgOf(list)) === 'rgb(21, 23, 27)', await bgOf(list));
await list.emulateMedia({ colorScheme: 'light' });
check('page follows a light system', (await bgOf(list)) === 'rgb(246, 247, 249)', await bgOf(list));
await readable('download list, light', list);
await shot(list, 'list-light');
await list.emulateMedia({ colorScheme: 'dark' });
await readable('download list, dark', list);

// ---- 2. Choosing Dark on the page (system light): saved by the App, copied to the Extension ----
await list.emulateMedia({ colorScheme: 'light' });
await list.click('section.settings > button.link');
await list.selectOption('select.theme', 'dark');
await list.click('.settings form button[type="submit"]');
await waitFor(async () => (await themeAttr(list)) === 'dark', 'page dark');
check('page: Dark chosen shows dark over a light system', (await bgOf(list)) === 'rgb(21, 23, 27)', await bgOf(list));
check('App saved Dark', savedTheme() === 'dark', savedTheme());
await readable('download list with Settings open, dark', list);
await shot(list, 'list-settings-dark');
await list.reload();
await list.waitForSelector('tbody tr');
check('page: Dark kept after reload (from the App, no flash)', (await themeAttr(list)) === 'dark');
// Quick filter chip on + a selected row (selection bar), dark.
await list.click('.chip >> nth=1');
await list.click('tbody tr td.pick input >> nth=0').catch(() => {});
await sleep(400);
await readable('download list, chip on + selection, dark', list);
await shot(list, 'list-dark-selection');
await list.click('.chip >> nth=0');
await list.click('tbody tr td.pick input >> nth=0').catch(() => {});
await list.setViewportSize({ width: 420, height: 900 });
await sleep(400);
await readable('cards (narrow), dark', list);
await shot(list, 'cards-dark');
await list.setViewportSize({ width: 1280, height: 720 });

const extPage = await ctx.newPage();
await extPage.goto(`${EXT_URL}/options.html`); // a page to send messages from
await extPage.evaluate(() => chrome.runtime.sendMessage({ type: 'check-health' }));
check('Extension copied Dark from the App', !!(await waitFor(async () => (await extLocal('theme')).theme === 'dark', 'ext dark', 10000)));

// ---- 3. Popup (opened as a page, told which tab is active), system light but Dark chosen ----
await ctx.addInitScript(() => {
  if (location.protocol !== 'chrome-extension:' || !location.pathname.endsWith('/popup.html')) return;
  const id = Number(new URLSearchParams(location.hash.slice(1)).get('tab'));
  const query = chrome.tabs.query.bind(chrome.tabs);
  chrome.tabs.query = async (o) => (o?.active ? [{ id }] : query(o));
});
const videoPage = await ctx.newPage();
await videoPage.goto(`${SITE_URL}/page`);
await videoPage.waitForFunction(() => document.querySelector('video').currentTime > 0.5);
const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u }))[0]?.id, `${SITE_URL}/page`);
let popup = null;
async function openPopup(scheme) {
  if (popup) await popup.close();
  const url = `${EXT_URL}/popup.html#tab=${tabId}`;
  const opened = ctx.waitForEvent('page', { predicate: (p) => p.url() === url });
  await worker.evaluate((u) => chrome.windows.create({ url: u, focused: false, width: 400, height: 900 }), url);
  popup = await opened;
  await popup.emulateMedia({ colorScheme: scheme });
  await popup.waitForSelector('#videos li');
  return popup;
}
await openPopup('light');
check('popup dark (Dark chosen, system light)', (await bgOf(popup)) === 'rgb(32, 33, 36)', await bgOf(popup));
await popup.click('#videos li >> nth=0');
await popup.waitForSelector('.format, .note', { timeout: 20000 }).catch(() => {});
await sleep(500);
await readable('popup with picker, dark', popup);
await shot(popup.locator('body'), 'popup-dark');

// ---- 4. Options: Light chosen there reaches the App and its page ----
await extPage.emulateMedia({ colorScheme: 'dark' });
await extPage.reload();
await extPage.waitForSelector('input[name="theme"][value="dark"]:checked');
check('options shows Dark chosen', true);
await readable('options, dark', extPage);
await shot(extPage, 'options-dark');
await extPage.check('input[name="theme"][value="light"]');
check('options: Light shows at once over a dark system', !!(await waitFor(async () => (await bgOf(extPage)) === 'rgb(255, 255, 255)', 'options light', 5000)));
check('App got Light from the Extension', !!(await waitFor(async () => savedTheme() === 'light', 'app light', 10000)), savedTheme());
check('Extension: nothing left to send', (await extLocal('themePending')).themePending === false);
await readable('options, light', extPage);
await shot(extPage, 'options-light');
await list.emulateMedia({ colorScheme: 'dark' });
await list.bringToFront();
await list.evaluate(() => window.dispatchEvent(new Event('focus')));
check('open page follows the change when seen again', !!(await waitFor(async () => (await themeAttr(list)) === 'light', 'page light', 5000)));
await list.click('section.settings > button.link');
check("page's Settings list shows the new choice", (await list.inputValue('select.theme')) === 'light', await list.inputValue('select.theme'));
await list.click('section.settings > button.link');
await openPopup('dark');
check('popup light (Light chosen, system dark)', (await bgOf(popup)) === 'rgb(255, 255, 255)', await bgOf(popup));
await popup.click('#videos li >> nth=0');
await popup.waitForSelector('.format, .note', { timeout: 20000 }).catch(() => {});
await sleep(500);
await readable('popup with picker, light', popup);
await shot(popup.locator('body'), 'popup-light');

// ---- 5. Side panel (opened as a page): its frame is the App's page, in the same theme ----
const panel = await ctx.newPage();
await panel.setViewportSize({ width: 420, height: 900 });
await panel.emulateMedia({ colorScheme: 'dark' });
await panel.goto(`${EXT_URL}/sidepanel.html`);
const frameOf = () => panel.frames().find((f) => f.url().startsWith(`${APP_URL}/panel`));
await waitFor(async () => (await frameOf()?.$('tbody tr')) ?? null, 'panel rows', 20000);
check('side panel page light', (await themeAttr(frameOf())) === 'light');
await readable('side panel cards, light', frameOf());
await shot(panel, 'side-panel-light');

// ---- 6. Chosen while the App is stopped: kept, given to the App when it's back ----
app.kill('SIGTERM');
await waitFor(async () => { try { await fetch(`${APP_URL}/api/health`); return false; } catch { return true; } }, 'app stopped', 10000);
await extPage.evaluate(() => chrome.runtime.sendMessage({ type: 'check-health' }));
await waitFor(async () => (await healthNow()) === 'offline', 'offline', 10000);
await extPage.check('input[name="theme"][value="dark"]');
await sleep(800);
check('chosen while stopped: waits to be sent', (await extLocal('themePending')).themePending === true);
await waitFor(async () => (await panel.$('#message:not([hidden])')) ?? null, 'panel message', 10000);
await sleep(300);
check('side panel message dark', (await bgOf(panel)) === 'rgb(21, 23, 27)', await bgOf(panel));
await readable('side panel "App stopped" message, dark', panel);
await shot(panel, 'side-panel-stopped-dark');
startApp();
await appUp();
await extPage.evaluate(() => chrome.runtime.sendMessage({ type: 'check-health' }));
check('App got Dark once back', !!(await waitFor(async () => savedTheme() === 'dark', 'app dark again', 15000)), savedTheme());
check('Extension kept its choice (not overwritten by the App)', (await extLocal('theme')).theme === 'dark');
await panel.click('#retry').catch(() => {});
await waitFor(async () => (await frameOf()?.$('tbody tr')) ?? null, 'panel rows again', 20000);
check('side panel page dark', (await themeAttr(frameOf())) === 'dark');
await readable('side panel cards, dark', frameOf());
await shot(panel, 'side-panel-dark');

// ---- 7. The on-page Download button (same in both themes: it sits on the video) ----
await videoPage.bringToFront();
await videoPage.mouse.move(300, 200);
await videoPage.mouse.move(320, 210);
await sleep(500);
await shot(videoPage, 'video-button');

const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
process.exit(failed.length ? 1 : 0);
