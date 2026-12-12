// Real-Chrome check for start on demand: Chrome for Testing + the real Extension + the App built from source,
// which Chrome starts through the Native Host. Linux only (the Native Host manifest goes in the test profile).
// Env: E2E_ROOT (work folder), APP_EXE (the App's built exe, e.g. app/DownloadManager.App/bin/Release/net10.0/DownloadManager.App),
// CHROME (chrome binary), EXT (extension folder). Run under xvfb-run.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = process.env.E2E_ROOT ?? '/tmp/start-e2e';
const APP_EXE = process.env.APP_EXE;
const CHROME = process.env.CHROME;
const EXT = process.env.EXT ?? path.resolve(import.meta.dirname, '../../../extension');
const APPDATA = `${ROOT}/appdata`, DL = `${ROOT}/app-downloads`, CHROME_DL = `${ROOT}/chrome-downloads`, PROFILE = `${ROOT}/profile`;
const HOSTS = `${PROFILE}/NativeMessagingHosts`, MANIFEST = `${HOSTS}/com.itjustwork.downloadmanager.json`;
const SETTINGS = `${APPDATA}/settings.json`;
const PORT = 5193, SITE = 8795, SITE_URL = `http://127.0.0.1:${SITE}`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

fs.rmSync(ROOT, { recursive: true, force: true });
for (const d of [APPDATA, DL, CHROME_DL, `${PROFILE}/Default`]) fs.mkdirSync(d, { recursive: true });
execFileSync('ffmpeg', ['-v', 'error', '-f', 'lavfi', '-i', 'testsrc=duration=3:size=320x240:rate=25', '-f', 'lavfi', '-i', 'sine=duration=3',
  '-c:v', 'libx264', '-c:a', 'aac', '-movflags', '+faststart', `${ROOT}/clip.mp4`]);
fs.writeFileSync(`${ROOT}/report.bin`, Buffer.alloc(3 * 1024 * 1024, 7));
const writeSettings = (extra = {}) => {
  const old = fs.existsSync(SETTINGS) ? JSON.parse(fs.readFileSync(SETTINGS, 'utf8')) : {};
  fs.writeFileSync(SETTINGS, JSON.stringify({ ...old, DownloadFolder: DL, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg', ...extra }));
};
writeSettings();

// The App and the Native Host Chrome starts find the same settings and profile through the environment.
const env = { ...process.env, SettingsPath: SETTINGS, ChromeHostsDir: HOSTS };

// Site: a page with a video and a download link.
const site = http.createServer((req, res) => {
  if (req.url === '/') {
    res.setHeader('Content-Type', 'text/html');
    return res.end('<title>Video page</title><video src="/clip.mp4" autoplay muted></video><a id="report" href="/dl/report.bin">report</a>');
  }
  const file = req.url === '/clip.mp4' ? 'clip.mp4' : req.url.startsWith('/dl/') ? path.basename(req.url) : null;
  if (!file) { res.statusCode = 404; return res.end(); }
  const data = fs.readFileSync(`${ROOT}/${file}`);
  res.setHeader('Content-Type', file.endsWith('.mp4') ? 'video/mp4' : 'application/octet-stream');
  if (file.endsWith('.bin')) res.setHeader('Content-Disposition', `attachment; filename="${file}"`);
  res.setHeader('Accept-Ranges', 'bytes');
  const m = /bytes=(\d+)-(\d*)/.exec(req.headers.range ?? '');
  if (m) {
    const start = Number(m[1]), end = m[2] ? Number(m[2]) : data.length - 1;
    res.statusCode = 206;
    res.setHeader('Content-Range', `bytes ${start}-${end}/${data.length}`);
    return res.end(data.subarray(start, end + 1));
  }
  res.end(data);
}).listen(SITE, '127.0.0.1');

const appAnswers = async () => { try { await fetch(`http://127.0.0.1:${PORT}/api/health`, { signal: AbortSignal.timeout(1000) }); return true; } catch { return false; } };
const appPids = () => { try { return execFileSync('pgrep', ['-f', `^${APP_EXE}$`]).toString().trim().split('\n').filter(Boolean); } catch { return []; } };
const hostPids = () => { try { return execFileSync('pgrep', ['-f', `^${APP_EXE} chrome-extension://`]).toString().trim().split('\n').filter(Boolean); } catch { return []; } };
async function stopApp() {
  for (const pid of appPids()) try { process.kill(Number(pid), 'SIGTERM'); } catch {}
  for (let i = 0; i < 50 && (await appAnswers()); i++) await sleep(200);
  for (const pid of appPids()) try { process.kill(Number(pid), 'SIGKILL'); } catch {}
  await sleep(300);
}
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(150); }
  console.log('timeout waiting for', what); return null;
}

// 1. First start by hand (as after updating): the App registers itself with Chrome.
const first = spawn(APP_EXE, [], { cwd: path.dirname(APP_EXE), env, stdio: ['ignore', 'ignore', 'pipe'] });
first.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
await waitFor(appAnswers, 'App by hand');
const token = JSON.parse(fs.readFileSync(SETTINGS, 'utf8')).Token;
const manifest0 = JSON.parse(fs.readFileSync(MANIFEST, 'utf8'));
check('1 started by hand, the App registers its exe with Chrome', manifest0.path === APP_EXE && manifest0.type === 'stdio' && manifest0.allowed_origins.length === 0, JSON.stringify(manifest0));

fs.writeFileSync(`${PROFILE}/Default/Preferences`, JSON.stringify({ download: { default_directory: CHROME_DL, prompt_for_download: false, directory_upgrade: true }, profile: { exit_type: 'Normal' } }));
const chromeProc = spawn(CHROME, [`--user-data-dir=${PROFILE}`, '--remote-debugging-port=9336', '--no-first-run', '--no-default-browser-check',
  '--no-sandbox', `--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, 'about:blank'], { env, stdio: 'ignore' });
process.on('exit', () => { for (const p of [chromeProc]) try { p.kill('SIGKILL'); } catch {} for (const pid of appPids()) try { process.kill(Number(pid), 'SIGKILL'); } catch {} site.close(); });

let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9336', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
const health = () => worker.evaluate(() => chrome.storage.session.get('health')).then((h) => h.health);

// 2. Pairing teaches the App this Extension's id.
await worker.evaluate(async ([token, port]) => chrome.storage.local.set({ token, port }), [token, PORT]);
check('2 paired', !!(await waitFor(async () => (await health()) === 'paired', 'paired', 10000)));
const learned = await waitFor(() => JSON.parse(fs.readFileSync(MANIFEST, 'utf8')).allowed_origins.includes(`chrome-extension://${extId}/`), 'id learned', 10000);
check('2 pairing lets this Extension start the App (its id is in allowed_origins)', !!learned, fs.readFileSync(MANIFEST, 'utf8'));

const page = await ctx.newPage();
await page.goto(SITE_URL + '/');
const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u + '/*' }))[0]?.id, SITE_URL);
const badge = () => worker.evaluate((id) => chrome.action.getBadgeText({ tabId: id }), tabId);
await waitFor(async () => Number(await badge()) > 0, 'video detected', 10000);
worker.on('console', (m) => { if (m.type() !== 'log') console.log('[worker]', m.text()); });

async function openPopup() {
  const popup = await ctx.newPage();
  await popup.addInitScript((id) => { chrome.tabs.query = async () => [{ id }]; }, tabId);
  await popup.goto(`chrome-extension://${extId}/src/popup.html`);
  return popup;
}
const rows = async () => (await (await fetch(`http://127.0.0.1:${PORT}/api/downloads`, { headers: { 'X-Token': token } })).json());

// 3. App closed: opening the popup starts it.
await stopApp();
await worker.evaluate(() => chrome.alarms.get('health')).then(() => sleep(100));
check('3 App stopped', !(await appAnswers()) && appPids().length === 0);
const t0 = Date.now();
const popup = await openPopup();
const starting = await popup.waitForSelector('#status.starting', { timeout: 5000 }).catch(() => null);
check('3 popup shows "Starting the App…" with a spinner', !!starting && /Starting the App/.test(await starting.innerText()) && (await popup.locator('#status .spinner').count()) === 1);
await popup.screenshot({ path: `${ROOT}/popup-starting.png` });
const startedOk = await popup.waitForSelector('#status', { state: 'hidden', timeout: 40000 }).then(() => true).catch(() => false);
const startMs = Date.now() - t0;
check('3 the App starts and the popup shows the tab\'s video', startedOk && (await appAnswers()) && (await popup.locator('#videos li').count()) > 0, `${startMs} ms, ${await popup.locator('#videos li').count()} entries`);
await popup.screenshot({ path: `${ROOT}/popup-started.png` });
check('3 health is paired again', (await health()) === 'paired');
await popup.locator('#videos li').first().click();
const picker = await popup.waitForSelector('form button[value="download"]', { timeout: 60000 }).catch(() => null);
check('3 Formats come from the started App', !!picker);
await popup.close();

// 4. The App outlives the Native Host, in its own session, with the usual working folder (web page served).
await sleep(3000);
const [pid] = appPids();
const stat = pid ? fs.readFileSync(`/proc/${pid}/stat`, 'utf8').split(') ')[1].split(' ') : [];
const cwd = pid ? fs.readlinkSync(`/proc/${pid}/cwd`) : '';
check('4 one App, the Native Host gone', appPids().length === 1 && hostPids().length === 0, `app=${appPids()} host=${hostPids()}`);
check('4 the App runs in its own session (setsid), in its project folder', stat[3] === pid && cwd === path.resolve(path.dirname(APP_EXE), '../../..'), `sid=${stat[3]} pid=${pid} cwd=${cwd}`);
const listPage = await fetch(`http://127.0.0.1:${PORT}/`).then((r) => r.text());
check('4 its web page is served (found wwwroot)', listPage.includes('dm-token'));

// 5. App closed: a Chrome download link starts it, and it takes the download over.
await stopApp();
await page.click('#report');
const taken = await waitFor(async () => (await appAnswers()) && (await rows()).find((d) => d.title === 'report.bin'), 'report taken over', 40000);
check('5 a download link starts the App and the App takes it', !!taken);
// Chrome's copy goes once the App has answered (a moment after the row exists).
const chromeCopies = () => worker.evaluate(() => chrome.downloads.search({}).then((l) => l.filter((i) => i.url.includes('report.bin') && i.state !== 'interrupted')));
const gone = await waitFor(async () => (await chromeCopies()).length === 0, 'Chrome copy removed', 10000);
check('5 Chrome kept no copy', !!gone, JSON.stringify((await chromeCopies()).map((i) => i.state)));

// 6. App closed, a video page open: the health alarm and Prepared Formats don't start it.
await stopApp();
await page.reload();
await sleep(36000); // the health alarm runs every 30 s
check('6 a page with a video doesn\'t start the App (only using the Extension does)', !(await appAnswers()) && (await health()) === 'offline');

// 7. App closed: "Open download list" (shortcut, settings page) starts it, and the list opens.
const options = await ctx.newPage();
await options.goto(`chrome-extension://${extId}/src/options.html`);
const before = ctx.pages().length;
await options.click('#open-list');
const listTab = await waitFor(() => ctx.pages().find((p) => p.url().startsWith(`http://127.0.0.1:${PORT}/`)), 'list tab', 40000);
await listTab?.waitForLoadState().catch(() => {});
check('7 Open download list starts the App and opens the list', !!listTab && (await listTab.title()) === 'Download Manager', listTab && (await listTab.title()));
await listTab?.close();

// 8. Both at once (popup + a download): one start, one App.
await stopApp();
const [p8] = await Promise.all([openPopup(), page.click('#report')]);
await waitFor(appAnswers, 'App after both', 40000);
await sleep(2000);
check('8 popup and a download at once: one App', appPids().length === 1, `pids=${appPids()}`);
await p8.close();

// 9. The App can't start (yt-dlp missing): the popup says why.
await stopApp();
writeSettings({ YtDlpPath: '/nowhere/yt-dlp' });
const p9 = await openPopup();
const why = await p9.waitForSelector('#status.offline', { timeout: 40000 }).catch(() => null);
const whyText = why ? await why.innerText() : '';
check('9 the App can\'t start: the popup gives the reason', /could not start/.test(whyText) && /yt-dlp not found/.test(whyText), whyText);
await p9.screenshot({ path: `${ROOT}/popup-failed.png` });
await p9.close();
writeSettings({ YtDlpPath: 'yt-dlp' });

// 10. Not set up (never registered / manifest gone): the popup says to start it once by hand.
fs.renameSync(MANIFEST, `${MANIFEST}.off`);
const p10 = await openPopup();
const setup = await p10.waitForSelector('#status.offline', { timeout: 40000 }).catch(() => null);
const setupText = setup ? await setup.innerText() : '';
check('10 not set up: "Start it once yourself"', /Start it once yourself/.test(setupText), setupText);
await p10.screenshot({ path: `${ROOT}/popup-not-set-up.png` });
await p10.close();
fs.renameSync(`${MANIFEST}.off`, MANIFEST);

const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
await browser.close().catch(() => {});
process.exit(failed.length ? 1 : 0);
