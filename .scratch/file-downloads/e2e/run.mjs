// Real-Chrome check for Captured Downloads. Spawns the App and the test site, drives Chrome for Testing.
import { chromium } from 'playwright-core';
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import crypto from 'node:crypto';

const ROOT = '/home/claude/e2e';
const APPDATA = `${ROOT}/appdata`;
const DL = `${ROOT}/app-downloads`;
const CHROME_DL = `${ROOT}/chrome-downloads`;
const PORT = 5179, SITE = 8765;
const SITE_URL = `http://127.0.0.1:${SITE}`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const sha = (b) => crypto.createHash('sha256').update(b).digest('hex');

for (const d of [APPDATA, DL, CHROME_DL, `${ROOT}/profile`]) fs.rmSync(d, { recursive: true, force: true });
fs.mkdirSync(APPDATA, { recursive: true });
fs.writeFileSync(`${APPDATA}/settings.json`, JSON.stringify({ DownloadFolder: DL, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg' }));

let app;
function startApp() {
  app = spawn('/home/claude/app-out/DownloadManager.App', [`--SettingsPath=${APPDATA}/settings.json`, '--LoginStart=off'], { cwd: '/home/claude/app-out', stdio: ['ignore', 'pipe', 'pipe'] });
  app.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
}
async function waitApp() { for (let i = 0; i < 100; i++) { try { await fetch(`http://127.0.0.1:${PORT}/api/health`); return; } catch { await sleep(200); } } throw new Error('App did not start'); }
const site = spawn('node', [`${ROOT}/server.mjs`, String(SITE)], { stdio: 'inherit' });
startApp();
await waitApp();
await sleep(500);
const token = JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Token;
const api = async (path, init = {}) => fetch(`http://127.0.0.1:${PORT}/api${path}`, { ...init, headers: { 'X-Token': token, ...(init.headers ?? {}) } });
const list = async () => (await api('/downloads')).json();
const stats = async () => (await fetch(`${SITE_URL}/stats`)).json();

fs.mkdirSync(`${ROOT}/profile/Default`, { recursive: true });
fs.writeFileSync(`${ROOT}/profile/Default/Preferences`, JSON.stringify({ download: { default_directory: CHROME_DL, prompt_for_download: false, directory_upgrade: true }, profile: { exit_type: 'Normal' } }));
const chromeProc = spawn('/home/claude/chrome/chrome/linux-160.0.8195.19/chrome-linux64/chrome', [
  `--user-data-dir=${ROOT}/profile`, '--remote-debugging-port=9333', '--no-first-run', '--no-default-browser-check', '--no-sandbox',
  '--disable-extensions-except=/home/claude/itjustworkdownloader/extension', '--load-extension=/home/claude/itjustworkdownloader/extension',
  'about:blank'], { stdio: 'ignore' });
process.on('exit', () => { for (const p of [app, site, chromeProc]) try { p.kill('SIGKILL'); } catch {} });
let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9333', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
await worker.evaluate(async ([token, port]) => chrome.storage.local.set({ token, port }), [token, PORT]);
await sleep(1500);
check('paired', (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'paired');

const page = await ctx.newPage();
await page.goto(SITE_URL + '/');
await sleep(1500);

async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(250); }
  console.log('timeout waiting for', what); return null;
}
const appEntry = (name) => list().then((l) => l.find((d) => d.title === name));
const chromeItems = () => worker.evaluate(() => chrome.downloads.search({}));

// A. ranges → 8 connections in the App
await page.click('#big');
const big = await waitFor(() => appEntry('big.bin'), 'big in App');
check('A captured into the App list', !!big, big ? `kind=${big.kind}` : '');
const bigRunning = await waitFor(async () => { const d = await appEntry('big.bin'); return d?.formatLabel === '8 connections' && d.state === 'Downloading' ? d : null; }, 'big 8 connections');
check('A shows 8 connections while downloading', !!bigRunning);
const bigDone = await waitFor(async () => { const d = await appEntry('big.bin'); return d?.state === 'Done' ? d : null; }, 'big done', 60000);
check('A Done', !!bigDone);
if (bigDone) check('A file byte-identical', sha(fs.readFileSync(bigDone.filePath)) === sha(fs.readFileSync(`${ROOT}/served_ranges_big.bin`)));
const sBig = (await stats())['/ranges/big.bin'];
check('A server saw 8 connections at once', sBig.maxInFlight === 8, `max=${sBig.maxInFlight}`);
check('A cookie, referrer and Chrome UA sent by the App', sBig.requests.filter((r) => r.range).every((r) => r.cookie?.includes('session=xyz') && r.referer === SITE_URL + '/' && r.ua?.includes('Chrome/160')));
check('A Chrome entry erased', !(await chromeItems()).some((i) => i.url.includes('/ranges/')));
const notes = await worker.evaluate(() => chrome.notifications.getAll());
check('A notification shown', Object.keys(notes).some((k) => k.startsWith('captured-')), JSON.stringify(Object.keys(notes)));

// B. no ranges → 1 connection
await page.click('#plain');
const plain = await waitFor(async () => { const d = await appEntry('plain.bin'); return d?.state === 'Done' ? d : null; }, 'plain done');
check('B no-range file Done over 1 connection', plain?.formatLabel === '1 connection');
if (plain) check('B file byte-identical', sha(fs.readFileSync(plain.filePath)) === sha(fs.readFileSync(`${ROOT}/served_norange_plain.bin`)));

// C. cookie-protected file
await page.click('#secret');
const secret = await waitFor(async () => { const d = await appEntry('secret.bin'); return d?.state === 'Done' ? d : null; }, 'secret done');
check('C cookie-protected file Done in the App', !!secret);

// D. App refuses (422) -> Chrome keeps its own download (same name, not restarted, not in the App)
await page.click('#picky');
const picky = await waitFor(async () => (await chromeItems()).find((i) => i.url.includes('/picky/') && i.state === 'complete'), 'picky in Chrome');
check('D Chrome keeps the download the App refused', !!picky && !picky.byExtensionId, picky ? `file=${picky.filename}` : '');
check('D same file name as Chrome chose', !!picky?.filename.endsWith('picky.bin'));
check('D not in the App list', !(await appEntry('picky.bin')));
check('D one Chrome download, not restarted', (await chromeItems()).filter((i) => i.url.includes('/picky/')).length === 1);
if (picky) check('D Chrome file byte-identical', sha(fs.readFileSync(picky.filename)) === sha(fs.readFileSync(`${ROOT}/served_picky_picky.bin`)));

// H. form POST download stays in Chrome (the App could only GET it)
await page.click('#export');
const exp = await waitFor(async () => (await chromeItems()).find((i) => i.url.includes('/export/') && i.state === 'complete'), 'export in Chrome');
check('H form POST download stays in Chrome', !!exp && !exp.byExtensionId);
if (exp) check('H Chrome got the real file', sha(fs.readFileSync(exp.filename)) === sha(fs.readFileSync(`${ROOT}/served_export_report.bin`)));
check('H App never asked for it', (await stats())['/export/report.bin'].requests.every((r) => r.method === 'POST'));
check('H not in the App list', !(await appEntry('report.bin')));
await page.goto(SITE_URL + '/');
await sleep(500);

// E. switch off → Chrome keeps it
await worker.evaluate(() => chrome.storage.local.set({ captureEnabled: false }));
await page.click('#off');
const off = await waitFor(async () => (await chromeItems()).find((i) => i.url.includes('/off/') && i.state === 'complete'), 'off in Chrome');
check('E switch off: Chrome keeps the download', !!off && !off.byExtensionId);
check('E not in the App list', !(await appEntry('chrome.bin')));
await worker.evaluate(() => chrome.storage.local.set({ captureEnabled: true }));

// Popup switch reflects storage
const popup = await ctx.newPage();
await popup.goto(`chrome-extension://${extId}/src/popup.html`);
await sleep(500);
check('Popup switch shown and on', await popup.isChecked('#capture'));
await popup.uncheck('#capture');
await sleep(200);
check('Popup switch saves off', (await worker.evaluate(() => chrome.storage.local.get('captureEnabled'))).captureEnabled === false);
await popup.check('#capture');
await sleep(200);
await popup.screenshot({ path: `${ROOT}/popup.png` });
await popup.close();

// Detected Videos still work
const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u + '/*' }))[0]?.id, SITE_URL);
const badge = await worker.evaluate((id) => chrome.action.getBadgeText({ tabId: id }), tabId);
check('Detected Videos badge still counts the page video', badge !== '' && badge !== 'off' && badge !== 'key', `badge=${badge}`);

// Web page shows File Downloads
const web = await ctx.newPage();
await web.goto(`http://127.0.0.1:${PORT}/`);
await web.waitForSelector('td.title');
const rows = await web.locator('tbody tr').count();
const fileIcons = await web.locator('span.kind[title="File"]').count();
check('Web page lists File Downloads with the file icon', fileIcons >= 3, `rows=${rows} fileIcons=${fileIcons}`);
await web.screenshot({ path: `${ROOT}/web.png`, fullPage: true });
await web.close();

// F. App offline → Chrome keeps it
app.kill('SIGTERM');
await new Promise((r) => app.once('exit', r));
await worker.evaluate(() => chrome.storage.local.set({ port: 5179 + 0 })).catch(() => {});
await worker.evaluate(async () => { const { port } = await chrome.storage.local.get('port'); await chrome.storage.local.set({ port: port }); });
// force a health refresh: change then restore the port
await worker.evaluate(async () => { const { port } = await chrome.storage.local.get('port'); await chrome.storage.local.set({ port: port + 1 }); await chrome.storage.local.set({ port }); });
await waitFor(async () => (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'offline', 'offline health', 10000);
await page.click('#offline');
const offline = await waitFor(async () => (await chromeItems()).find((i) => i.url.includes('/offline/') && i.state === 'complete'), 'offline in Chrome');
check('F App offline: Chrome keeps the download', !!offline && !offline.byExtensionId);

// G. App closed while a Captured Download runs → resumes after restart (Segments)
startApp();
await waitApp();
await worker.evaluate(async () => { const { port } = await chrome.storage.local.get('port'); await chrome.storage.local.set({ port: port + 1 }); await chrome.storage.local.set({ port }); });
await waitFor(async () => (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'paired', 'paired again', 10000);
const before = list().then((l) => l.length);
await page.click('#big2'); // another file: #big again would now be "already downloaded" (already-downloaded 01)
const big2 = await waitFor(async () => (await list()).find((d) => d.title === 'big2.bin' && d.downloadedBytes > 2 * 1024 * 1024), 'big2 progress');
app.kill('SIGTERM');
await new Promise((r) => app.once('exit', r));
startApp();
await waitApp();
const paused = (await list()).find((d) => d.id === big2?.id);
check('G after App restart the Captured Download is Paused', paused?.state === 'Paused', paused?.state);
await api(`/downloads/${big2.id}/resume`, { method: 'POST' });
const big2Done = await waitFor(async () => { const d = (await list()).find((x) => x.id === big2.id); return d?.state === 'Done' ? d : null; }, 'big2 done', 60000);
check('G resumed and Done, byte-identical', !!big2Done && sha(fs.readFileSync(big2Done.filePath)) === sha(fs.readFileSync(`${ROOT}/served_ranges_big2.bin`)));

await browser.close().catch(() => {}); chromeProc.kill();
app.kill('SIGTERM');
site.kill();
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
await sleep(500); process.exit(failed.length ? 1 : 0);
