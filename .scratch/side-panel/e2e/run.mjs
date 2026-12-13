// Real-Chrome check for the download list in Chrome's side panel: Chrome for Testing + the real Extension + the
// App built from source (started on demand through the Native Host). Linux. Run under xvfb-run.
// Env: E2E_ROOT (work folder), APP_EXE (built exe, e.g. app/DownloadManager.App/bin/Release/net10.0/DownloadManager.App),
// CHROME (chrome binary), EXT (extension folder), XDOTOOL (optional: the real Alt+Shift+L press). The web page must be built (web: npm run build).
// The side panel isn't a Playwright page: it and its frame are reached over CDP (/json/list + WebSocket).
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = process.env.E2E_ROOT ?? '/tmp/side-panel-e2e';
const APP_EXE = process.env.APP_EXE;
const CHROME = process.env.CHROME;
const EXT = process.env.EXT ?? path.resolve(import.meta.dirname, '../../../extension');
const APP_DIR = path.resolve(path.dirname(APP_EXE), '../../..'); // the project folder, which holds wwwroot
const APPDATA = `${ROOT}/appdata`, DL = `${ROOT}/app-downloads`, PROFILE = `${ROOT}/profile`;
const HOSTS = `${PROFILE}/NativeMessagingHosts`, MANIFEST = `${HOSTS}/com.itjustwork.downloadmanager.json`;
const SETTINGS = `${APPDATA}/settings.json`;
const PORT = 5197, SITE = 8797, CDP = 9338, SITE_URL = `http://127.0.0.1:${SITE}`, APP = `http://127.0.0.1:${PORT}`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

fs.rmSync(ROOT, { recursive: true, force: true });
for (const d of [APPDATA, DL, `${PROFILE}/Default`]) fs.mkdirSync(d, { recursive: true });
fs.writeFileSync(SETTINGS, JSON.stringify({ DownloadFolder: DL, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg' }));
const env = { ...process.env, SettingsPath: SETTINGS, ChromeHostsDir: HOSTS, LoginStart: 'off' };

// Site: a slow 40 MB file (so a download stays Downloading), and a page that tries to frame the App's pages.
const BIG = 40 * 1024 * 1024;
const site = http.createServer((req, res) => {
  if (req.url === '/frames') {
    res.setHeader('Content-Type', 'text/html');
    return res.end(`<title>Evil</title><iframe id="panel" src="${APP}/panel"></iframe><iframe id="page" src="${APP}/"></iframe>`);
  }
  if (req.url !== '/big.bin') { res.statusCode = 404; return res.end(); }
  const m = /bytes=(\d+)-(\d*)/.exec(req.headers.range ?? '');
  let start = 0, end = BIG - 1;
  res.setHeader('Content-Type', 'application/octet-stream');
  res.setHeader('Accept-Ranges', 'bytes');
  if (m) {
    start = Number(m[1]); end = m[2] ? Number(m[2]) : BIG - 1;
    res.statusCode = 206;
    res.setHeader('Content-Range', `bytes ${start}-${end}/${BIG}`);
  }
  res.setHeader('Content-Length', end - start + 1);
  let pos = start;
  const tick = setInterval(() => {
    if (res.destroyed) return clearInterval(tick);
    const n = Math.min(16 * 1024, end + 1 - pos);
    if (n <= 0) { clearInterval(tick); return res.end(); }
    res.write(Buffer.alloc(n, 1)); pos += n;
  }, 100);
  res.on('close', () => clearInterval(tick));
}).listen(SITE, '127.0.0.1');

const appAnswers = async () => { try { await fetch(`${APP}/api/health`, { signal: AbortSignal.timeout(1000) }); return true; } catch { return false; } };
const appPids = () => { try { return execFileSync('pgrep', ['-f', `^${APP_EXE}$`]).toString().trim().split('\n').filter(Boolean); } catch { return []; } };
async function stopApp() {
  for (const pid of appPids()) try { process.kill(Number(pid), 'SIGTERM'); } catch {}
  for (let i = 0; i < 50 && (await appAnswers()); i++) await sleep(200);
  for (const pid of appPids()) try { process.kill(Number(pid), 'SIGKILL'); } catch {}
  await sleep(300);
}
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await Promise.resolve().then(fn).catch(() => null); if (v) return v; await sleep(150); }
  console.log('timeout waiting for', what); return null;
}

// ---- tiny CDP client for targets Playwright doesn't list (the side panel and its frame) ----
const targets = async () => (await fetch(`http://127.0.0.1:${CDP}/json/list`)).json();
class Target {
  static async find(match) {
    const t = (await targets()).find(match);
    if (!t) return null;
    const ws = new WebSocket(t.webSocketDebuggerUrl);
    await new Promise((ok, fail) => { ws.onopen = ok; ws.onerror = fail; });
    return new Target(ws, t);
  }
  constructor(ws, info) {
    this.ws = ws; this.info = info; this.id = 0; this.waiting = new Map();
    ws.onmessage = (m) => { const d = JSON.parse(m.data); this.waiting.get(d.id)?.(d); this.waiting.delete(d.id); };
  }
  send(method, params = {}) {
    const id = ++this.id;
    this.ws.send(JSON.stringify({ id, method, params }));
    return new Promise((r) => this.waiting.set(id, r));
  }
  async eval(expression) {
    const r = await this.send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (r.result?.exceptionDetails) throw new Error(r.result.exceptionDetails.exception?.description ?? 'eval failed');
    return r.result?.result?.value;
  }
  close() { try { this.ws.close(); } catch {} }
}
const isPanel = (t) => t.type === 'page' && t.url.endsWith('/src/sidepanel.html');
const isPanelFrame = (t) => t.type === 'iframe' && t.url === `${APP}/panel`;
const panel = () => waitFor(() => Target.find(isPanel), 'side panel', 10000);
const panelFrame = () => waitFor(() => Target.find(isPanelFrame), 'side panel frame', 40000);
const panelState = (p) => p.eval(`({ frame: !document.getElementById('frame').hidden, src: document.getElementById('frame').getAttribute('src'),
  text: document.getElementById('message').hidden ? '' : document.getElementById('text').innerText,
  retry: !document.getElementById('retry').hidden, settings: !document.getElementById('settings').hidden })`);

// ---- 1. App started by hand, Chrome with the Extension, paired ----
const first = spawn(APP_EXE, [], { cwd: APP_DIR, env, stdio: ['ignore', 'ignore', 'pipe'] });
first.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
await waitFor(appAnswers, 'App by hand');
const token = JSON.parse(fs.readFileSync(SETTINGS, 'utf8')).Token;

fs.writeFileSync(`${PROFILE}/Default/Preferences`, JSON.stringify({ profile: { exit_type: 'Normal' } }));
const chromeProc = spawn(CHROME, [`--user-data-dir=${PROFILE}`, `--remote-debugging-port=${CDP}`, '--no-first-run', '--no-default-browser-check',
  '--no-sandbox', '--window-size=1400,900', `--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, 'about:blank'], { env, stdio: 'ignore' });
process.on('exit', () => { try { chromeProc.kill('SIGKILL'); } catch {} for (const pid of appPids()) try { process.kill(Number(pid), 'SIGKILL'); } catch {} site.close(); });

let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP(`http://127.0.0.1:${CDP}`, { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
worker.on('console', (m) => { if (m.type() === 'error') console.log('[worker]', m.text()); });
const health = () => worker.evaluate(() => chrome.storage.session.get('health')).then((h) => h.health);
await worker.evaluate(async ([token, port]) => chrome.storage.local.set({ token, port }), [token, PORT]);
check('1 paired', !!(await waitFor(async () => (await health()) === 'paired', 'paired', 10000)));
await waitFor(() => JSON.parse(fs.readFileSync(MANIFEST, 'utf8')).allowed_origins.length > 0, 'id learned', 10000);

const api = (p, init = {}) => fetch(`${APP}/api${p}`, { ...init, headers: { 'X-Token': token, 'Content-Type': 'application/json', ...init.headers } });
const rows = async () => (await api('/downloads')).json();
const created = await api('/downloads/file', { method: 'POST', body: JSON.stringify({ url: `${SITE_URL}/big.bin`, linkUrl: `${SITE_URL}/big.bin`, fileName: 'big.bin', size: BIG }) });
const big = () => rows().then((l) => l.find((d) => d.title === 'big.bin'));
check('1 a slow download is running', created.ok && !!(await waitFor(async () => (await big())?.state === 'Downloading', 'downloading', 15000)), `${created.status}`);

// ---- 2. The popup's "Open download list" opens the real side panel, which shows the list ----
async function openPopup() {
  const popup = await ctx.newPage();
  await popup.goto(`chrome-extension://${extId}/src/popup.html`);
  await popup.waitForTimeout(500); // windowId known
  return popup;
}
const p2 = await openPopup();
await p2.click('#open-list'); // a real click: Chrome counts it as the user's gesture
let sp = await panel();
check('2 Open download list opens Chrome\'s side panel', !!sp);
check('2 the popup closes itself', !!(await waitFor(async () => p2.isClosed(), 'popup closed', 3000)));
let fr = await panelFrame();
const listed = fr && (await waitFor(() => fr.eval(`[...document.querySelectorAll('tbody tr')].some((r) => r.innerText.includes('big.bin'))`), 'row in panel', 15000));
check('2 the panel shows the App\'s list, with the running download', !!listed);
check('2 the panel page came without the token and got it from the panel', fr && (await fr.eval(`document.querySelector('meta[name="dm-token"]').content`)) === '');

// ---- 3. /panel and / against websites ----
const panelRes = await fetch(`${APP}/panel`);
const panelHtml = await panelRes.text();
check('3 /panel carries no token, only extension pages may frame it', !panelHtml.includes(token) && panelRes.headers.get('content-security-policy') === 'frame-ancestors chrome-extension: moz-extension:',
  panelRes.headers.get('content-security-policy'));
const evil = await ctx.newPage();
await evil.goto(`${SITE_URL}/frames`);
await evil.waitForTimeout(1500);
const frameInfo = [];
for (const f of evil.frames().slice(1)) {
  const info = await f.evaluate(() => ({ url: location.href, token: document.querySelector('meta[name="dm-token"]')?.content ?? null, root: document.getElementById('root')?.children.length ?? null })).catch((e) => ({ blocked: String(e).slice(0, 60) }));
  frameInfo.push({ src: f.url(), ...info });
}
console.log('   frames on the website:', JSON.stringify(frameInfo));
const pageFramed = frameInfo.find((f) => f.src === `${APP}/`);
// Chrome replaces the refused /panel frame with its error page; no frame shows the App's list.
check('3 a website can\'t frame /panel (Chrome blocks it)', frameInfo.length === 2 && frameInfo.some((f) => /chrome-error/.test(f.url ?? f.src)) && !frameInfo.some((f) => f.root > 0), JSON.stringify(frameInfo));
const pageBody = await fetch(`${APP}/`, { headers: { 'Sec-Fetch-Site': 'cross-site', 'Sec-Fetch-Mode': 'navigate', 'Sec-Fetch-Dest': 'iframe' } });
check('3 / framed by a website is still refused (403, no token)', pageBody.status === 403 && (!pageFramed || pageFramed.token == null || pageFramed.token === ''), `status=${pageBody.status} ${JSON.stringify(pageFramed)}`);
await evil.close();

// ---- 4. Narrow layout in the panel: cards, no sideways scroll, readable text ----
const layout = await fr.eval(`(() => {
  const texts = [...document.querySelectorAll('tbody td, tbody td *, h1, .settings button')].filter((e) => e.offsetParent && [...e.childNodes].some((n) => n.nodeType === 3 && n.textContent.trim()));
  const sizes = texts.map((e) => parseFloat(getComputedStyle(e).fontSize));
  return { width: innerWidth, scroll: document.documentElement.scrollWidth, client: document.documentElement.clientWidth,
    thead: getComputedStyle(document.querySelector('thead')).display, row: getComputedStyle(document.querySelector('tbody tr')).display,
    minFont: Math.min(...sizes), titleFont: parseFloat(getComputedStyle(document.querySelector('td.title')).fontSize) };
})()`);
check('4 panel: each download is a card (no table header)', layout.thead === 'none' && layout.row === 'flex', JSON.stringify(layout));
check('4 panel: nothing scrolls sideways', layout.scroll <= layout.client, `${layout.scroll} <= ${layout.client}`);
check('4 panel: text at the normal size (title 16 px, nothing under 13 px)', layout.titleFont >= 16 && layout.minFont >= 13, `title=${layout.titleFont} min=${layout.minFont} width=${layout.width}`);
const shot = await sp.send('Page.captureScreenshot', { format: 'png' });
if (shot.result?.data) fs.writeFileSync(`${ROOT}/side-panel.png`, Buffer.from(shot.result.data, 'base64'));

// ---- 5. Buttons work from the panel ----
const clickIn = (target, label) => target.eval(`(() => { const r = [...document.querySelectorAll('tbody tr')].find((r) => r.innerText.includes('big.bin'));
  const b = [...(r?.querySelectorAll('button') ?? [])].find((b) => b.textContent.trim() === ${JSON.stringify(label)}); b?.click(); return !!b; })()`);
check('5 Pause from the panel pauses the download', (await clickIn(fr, 'Pause')) && !!(await waitFor(async () => (await big())?.state === 'Paused', 'paused', 10000)));
check('5 Resume from the panel resumes it', (await clickIn(fr, 'Resume')) && !!(await waitFor(async () => ['Downloading', 'Waiting'].includes((await big())?.state), 'resumed', 10000)));

// ---- 6. "Open in a tab": the full page in a tab, wide layout unchanged ----
await fr.eval(`document.querySelector('.open-tab').click()`);
const tab = await waitFor(async () => ctx.pages().find((p) => p.url().startsWith(`${APP}/`)), 'list tab', 15000);
await tab?.waitForSelector('tbody tr', { timeout: 15000 }).catch(() => {});
const wide = tab && (await tab.evaluate(() => ({ thead: getComputedStyle(document.querySelector('thead')).display, th: parseFloat(getComputedStyle(document.querySelector('th')).fontSize),
  openTab: !!document.querySelector('.open-tab'), width: innerWidth })));
check('6 Open in a tab opens the full page (token page, its own tab)', !!tab && (await tab.title()) === 'Download Manager' && wide?.openTab === false, JSON.stringify(wide));
check('6 a wide tab still shows the table as before', wide?.thead === 'table-header-group' && wide.th === 12.8, JSON.stringify(wide));
await tab?.setViewportSize({ width: 380, height: 800 });
const small = tab && (await tab.evaluate(() => ({ thead: getComputedStyle(document.querySelector('thead')).display, scroll: document.documentElement.scrollWidth, client: document.documentElement.clientWidth })));
check('6 a small window gets the cards too, no sideways scroll', small?.thead === 'none' && small.scroll <= small.client, JSON.stringify(small));
await tab?.screenshot({ path: `${ROOT}/small-window.png` });
await tab?.close();

// ---- 7. The App stops while the panel is open: the panel says so; Try again starts it and the list comes back ----
await stopApp();
const stopped = await waitFor(async () => { const s = await panelState(sp); return !s.frame && /App stopped/.test(s.text) && s.retry && s; }, 'stopped message', 15000);
check('7 App stopped while open: the panel says so, with Start the App', !!stopped, JSON.stringify(stopped ?? await panelState(sp)));
const s7 = await sp.send('Page.captureScreenshot', { format: 'png' });
if (s7.result?.data) fs.writeFileSync(`${ROOT}/side-panel-stopped.png`, Buffer.from(s7.result.data, 'base64'));
await sp.eval(`document.getElementById('retry').click()`);
const back7 = await waitFor(async () => (await appAnswers()) && (await panelState(sp)).frame, 'list back', 45000);
fr?.close(); fr = await panelFrame();
const rows7 = fr && (await waitFor(() => fr.eval(`document.querySelectorAll('tbody tr').length > 0`), 'rows after start', 15000));
check('7 Try again starts the App (Native Host) and the list is back', !!back7 && !!rows7);

// ---- 8. App closed, panel closed: opening the panel starts the App ----
await worker.evaluate(async () => { const w = await chrome.windows.getLastFocused(); await chrome.sidePanel.close?.({ windowId: w.id }); });
await waitFor(async () => !(await targets()).some(isPanel), 'panel closed', 5000);
sp.close(); fr?.close();
await stopApp();
const t8 = Date.now();
const p8 = await openPopup();
await p8.click('#open-list');
sp = await panel();
const startingSeen = sp && (await waitFor(async () => /Starting the App/.test((await panelState(sp)).text), 'starting text', 5000));
fr = await panelFrame();
const rows8 = fr && (await waitFor(() => fr.eval(`document.querySelectorAll('tbody tr').length > 0`), 'rows', 20000));
check('8 App closed: the panel shows "Starting the App…", starts it, then the list', !!startingSeen && !!rows8 && (await appAnswers()), `${Date.now() - t8} ms`);

// ---- 9. Not set up (no Native Host registered): "Start it once yourself", Try again, then the list once it's back ----
await stopApp();
fs.renameSync(MANIFEST, `${MANIFEST}.off`);
await sp.send('Page.reload');
await sleep(500); sp.close(); sp = await panel();
const notSetUp = await waitFor(async () => { const s = await panelState(sp); return /Start it once yourself/.test(s.text) && s.retry && s; }, 'not set up', 45000);
check('9 not set up: the panel says to start it once, with Try again', !!notSetUp, JSON.stringify(notSetUp ?? await panelState(sp)));
fs.renameSync(`${MANIFEST}.off`, MANIFEST);
await sp.eval(`document.getElementById('retry').click()`);
check('9 Try again after that: the list', !!(await waitFor(async () => (await appAnswers()) && (await panelState(sp)).frame, 'list after setup', 45000)));

// ---- 10. Wrong token: the Health text and a Settings button, never the frame ----
await worker.evaluate(() => chrome.storage.local.set({ token: 'wrong' }));
const bad = await waitFor(async () => { const s = await panelState(sp); return !s.frame && s.settings && /rejected the token/.test(s.text) && s; }, 'bad token', 15000);
check('10 wrong token: the panel says so with a Settings button', !!bad, JSON.stringify(bad ?? await panelState(sp)));
await worker.evaluate((t) => chrome.storage.local.set({ token: t }), token);
check('10 token fixed: the list comes back', !!(await waitFor(async () => (await panelState(sp)).frame, 'list after token', 15000)));

// ---- 11. Alt+Shift+L, a real key press (only with a display and xdotool: CDP key events never reach Chrome's shortcuts) ----
if (process.env.DISPLAY && process.env.XDOTOOL) {
  const keyPage = await ctx.newPage();
  await keyPage.goto('about:blank');
  await keyPage.bringToFront();
  await worker.evaluate(async () => { const w = await chrome.windows.getLastFocused(); await chrome.sidePanel.close?.({ windowId: w.id }); });
  await waitFor(async () => !(await targets()).some(isPanel), 'panel closed', 5000);
  await sleep(500);
  const wins = execFileSync(process.env.XDOTOOL, ['search', '--name', 'Chrom']).toString().trim().split('\n');
  execFileSync(process.env.XDOTOOL, ['windowfocus', '--sync', wins.at(-1)]);
  execFileSync(process.env.XDOTOOL, ['key', 'alt+shift+l']);
  const byKey = await waitFor(async () => (await targets()).some(isPanel) && (await targets()).some(isPanelFrame), 'panel by shortcut', 8000);
  check('11 Alt+Shift+L opens the side panel with the list', !!byKey);
} else console.log('SKIP 11 Alt+Shift+L (needs DISPLAY and XDOTOOL)');

console.log(`\n${results.filter((r) => r.ok).length}/${results.length} passed`);
await browser.close().catch(() => {});
process.exit(results.every((r) => r.ok) ? 0 : 1);
