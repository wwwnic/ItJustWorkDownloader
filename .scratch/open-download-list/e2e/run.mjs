// Real-Chrome check for "Open download list" (popup button, Settings link, shortcut).
// Since the side panel (.scratch/side-panel), these open Chrome's side panel instead of a tab; the tab described here
// is what "Open in a tab" in the panel opens, and the fallback where Chrome has no side panel. The side panel's own
// check is .scratch/side-panel/e2e/run.mjs.
// Env: APP_BIN (published App), CHROME (Chrome for Testing binary), EXT (extension folder), ROOT (scratch dir).
// With DISPLAY set Chrome runs visibly (e.g. under xvfb-run); with XDOTOOL too, the real Alt+Shift+L press is checked.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';

const ROOT = process.env.ROOT ?? '/tmp/open-list-e2e';
const APP_BIN = process.env.APP_BIN;
const CHROME = process.env.CHROME;
const EXT = process.env.EXT;
const APPDATA = `${ROOT}/appdata`;
const PORT = 5193;
const LIST = `http://127.0.0.1:${PORT}/`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

for (const d of [APPDATA, `${ROOT}/profile`, `${ROOT}/dl`]) fs.rmSync(d, { recursive: true, force: true });
fs.mkdirSync(APPDATA, { recursive: true });
fs.writeFileSync(`${APPDATA}/settings.json`, JSON.stringify({ DownloadFolder: `${ROOT}/dl`, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg' }));

let app;
function startApp() {
  app = spawn(APP_BIN, [`--SettingsPath=${APPDATA}/settings.json`, '--LoginStart=off'], { cwd: APP_BIN.replace(/\/[^/]+$/, ''), stdio: ['ignore', 'ignore', 'pipe'] });
  app.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
}
async function waitApp() { for (let i = 0; i < 100; i++) { try { await fetch(`${LIST}api/health`); return; } catch { await sleep(200); } } throw new Error('App did not start'); }
async function stopApp() { app.kill('SIGTERM'); for (let i = 0; i < 50; i++) { try { await fetch(`${LIST}api/health`); await sleep(200); } catch { return; } } }
startApp();
await waitApp();
const token = JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Token;

const chromeProc = spawn(CHROME, [
  `--user-data-dir=${ROOT}/profile`, '--remote-debugging-port=9334', '--no-first-run', '--no-default-browser-check', '--no-sandbox', ...(process.env.DISPLAY ? [] : ['--headless=new']),
  `--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, 'about:blank'], { stdio: 'ignore' });
process.on('exit', () => { for (const p of [app, chromeProc]) try { p.kill('SIGKILL'); } catch {} });
let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9334', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
await worker.evaluate(async ([token, port]) => chrome.storage.local.set({ token, port }), [token, PORT]);
await sleep(1000);

const listTabs = () => worker.evaluate((list) => chrome.tabs.query({}).then((ts) => ts.filter((t) => (t.pendingUrl || t.url).startsWith(list))), LIST);
async function waitFor(fn, what, ms = 15000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(200); }
  console.log('timeout waiting for', what); return null;
}
const listPage = () => ctx.pages().find((p) => p.url().startsWith(LIST));

// Shortcut registered
const cmds = await worker.evaluate(() => chrome.commands.getAll());
const cmd = cmds.find((c) => c.name === 'open-download-list');
check('shortcut Alt+Shift+L assigned', cmd?.shortcut === 'Alt+Shift+L', `shortcut="${cmd?.shortcut}"`);

// 1. popup button opens the list in a new tab, with the token, and the list loads
const popup = await ctx.newPage();
await popup.goto(`chrome-extension://${extId}/src/popup.html`);
const btn = popup.locator('#open-list');
check('popup shows "Open download list"', (await btn.textContent())?.trim() === 'Open download list');
check('button tooltip names the shortcut', (await btn.getAttribute('title')) === 'Shortcut: Alt+Shift+L', `title=${await btn.getAttribute('title')}`);
await popup.screenshot({ path: `${ROOT}/popup.png` });
await btn.click();
const opened = await waitFor(async () => (await listTabs()).find((t) => t.status === 'complete'), 'list tab');
check('click opens a tab on the list', !!opened);
const page = await waitFor(listPage, 'list page');
await page.waitForLoadState('load');
const meta = await page.evaluate(() => document.querySelector('meta[name="dm-token"]')?.content);
check('the opened page carries the token', meta === token, meta === '__DM_TOKEN__' ? 'placeholder' : '');
check('the opened page is the App page', (await page.title()) === 'Download Manager', await page.title());
const apiOk = await page.evaluate(async (t) => (await fetch('/api/downloads', { headers: { 'X-Token': t } })).status, meta);
check('the page can call the API with its token', apiOk === 200, `status=${apiOk}`);
await sleep(1500);
const bodyText = await page.evaluate(() => document.body.innerText);
check('the list shows no error', !/token|unauthori[sz]ed|offline|error/i.test(bodyText), JSON.stringify(bodyText.slice(0, 120)));
await page.screenshot({ path: `${ROOT}/list.png` });

// 2. second click reuses the tab (the popup closes itself after opening the list)
check('popup closed itself after opening the list', popup.isClosed());
const openPopup = async () => { const p = await ctx.newPage(); await p.goto(`chrome-extension://${extId}/src/popup.html`); return p; };
await (await openPopup()).locator('#open-list').click();
await sleep(1500);
const tabs2 = await listTabs();
check('second click reuses the open list tab', tabs2.length === 1, `tabs=${tabs2.length}`);
check('the list tab is brought to the front', tabs2[0]?.active === true);

// 3. Settings page link also reuses it
const opts = await ctx.newPage();
await opts.goto(`chrome-extension://${extId}/src/options.html`);
await sleep(800);
check('Settings shows the shortcut', (await opts.locator('#shortcut-note').textContent()).includes('Alt+Shift+L'));
await opts.locator('#open-list').click();
await sleep(1500);
const tabs3 = await listTabs();
check('Settings link brings the same list tab forward', tabs3.length === 1 && tabs3[0].active === true, `tabs=${tabs3.length}`);

// 4. App stopped: popup says so and opens nothing
await stopApp();
await opts.bringToFront();
const popup2 = await ctx.newPage();
await popup2.goto(`chrome-extension://${extId}/src/popup.html`);
await popup2.locator('#open-list').click();
await sleep(2500);
const status = await popup2.locator('#status');
const statusText = (await status.isVisible()) ? await status.textContent() : '';
check('offline: popup says the App is not running', /isn't running/.test(statusText), JSON.stringify(statusText));
check('offline: button usable again', await popup2.locator('#open-list').isEnabled());
check('offline: no extra tab opened', (await listTabs()).length === 1);
await popup2.screenshot({ path: `${ROOT}/popup-offline.png` });

// 5. list tab now shows Chrome's error page; App restarted; click reloads it into the list
await page.reload().catch(() => {});
await sleep(800);
const errTitle = await page.title();
startApp();
await waitApp();
await (await openPopup()).locator('#open-list').click();
const back = await waitFor(async () => (await listTabs()).find((t) => t.status === 'complete' && t.title === 'Download Manager'), 'list tab back');
check('a list tab stuck on an error page is reloaded into the list', !!back, `error title was "${errTitle}"`);
check('still only one list tab', (await listTabs()).length === 1);
const meta2 = await waitFor(async () => listPage()?.evaluate(() => document.querySelector('meta[name="dm-token"]')?.content).catch(() => null), 'meta after reload');
check('the reloaded page carries the token', meta2 === token);

// 6. Closing the tab: next click opens a fresh one
await listPage().close();
await (await openPopup()).locator('#open-list').click();
check('after closing the list tab, a new one opens', !!(await waitFor(async () => (await listTabs()).find((t) => t.status === 'complete'), 'new list tab')));

// 7. Real keyboard shortcut (only with a display and xdotool): brings the list tab forward from another tab.
if (process.env.DISPLAY && process.env.XDOTOOL) {
  const other = await ctx.newPage();
  await other.goto('about:blank');
  await other.bringToFront();
  await sleep(500);
  const before = (await listTabs())[0];
  // Chrome's top-level windows: their names end with the browser name.
  const wins = execFileSync(process.env.XDOTOOL, ['search', '--name', 'Chrom']).toString().trim().split('\n');
  execFileSync(process.env.XDOTOOL, ['windowfocus', '--sync', wins.at(-1)]);
  execFileSync(process.env.XDOTOOL, ['key', 'alt+shift+l']);
  const front = await waitFor(async () => (await listTabs()).find((t) => t.active), 'list tab via shortcut', 8000);
  check('Alt+Shift+L brings the list tab forward', !!front && front.id === before?.id && (await listTabs()).length === 1);
}

const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
process.exit(failed.length ? 1 : 0);
