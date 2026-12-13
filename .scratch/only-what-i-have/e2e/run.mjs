// Real-Chrome check for the "already downloaded" check following your deletes (only-what-i-have): Chrome for Testing
// + the real Extension + the App. The test site is already-downloaded's.
// Env: E2E_ROOT (work folder), APP_OUT (published App), CHROME (chrome binary), EXT (extension folder).
// Run under xvfb-run (Chrome with a display, so downloads and notifications behave as on a desktop).
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import crypto from 'node:crypto';
import path from 'node:path';

const ROOT = process.env.E2E_ROOT ?? '/tmp/only-e2e';
const APP_OUT = process.env.APP_OUT ?? '/home/user/app-out';
const CHROME = process.env.CHROME;
const EXT = process.env.EXT ?? path.resolve(import.meta.dirname, '../../../extension');
const APPDATA = `${ROOT}/appdata`, DL = `${ROOT}/app-downloads`, CHROME_DL = `${ROOT}/chrome-downloads`;
const PORT = 5179, SITE = 8790, SITE_URL = `http://127.0.0.1:${SITE}`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const sha = (b) => crypto.createHash('sha256').update(b).digest('hex');

fs.rmSync(ROOT, { recursive: true, force: true });
for (const d of [APPDATA, DL, CHROME_DL, `${ROOT}/profile/Default`]) fs.mkdirSync(d, { recursive: true });
execFileSync('ffmpeg', ['-v', 'error', '-f', 'lavfi', '-i', 'testsrc=duration=4:size=320x240:rate=25', '-f', 'lavfi', '-i', 'sine=duration=4',
  '-c:v', 'libx264', '-c:a', 'aac', '-movflags', '+faststart', `${ROOT}/clip.mp4`]);
fs.writeFileSync(`${APPDATA}/settings.json`, JSON.stringify({ DownloadFolder: DL, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg' }));

const app = spawn(`${APP_OUT}/DownloadManager.App`, [`--SettingsPath=${APPDATA}/settings.json`, `--LoginStart=off`], { cwd: APP_OUT, stdio: ['ignore', 'ignore', 'pipe'] });
app.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
const site = spawn('node', [path.join(import.meta.dirname, '../../already-downloaded/e2e/server.mjs'), String(SITE), ROOT], { stdio: 'inherit' });
fs.writeFileSync(`${ROOT}/profile/Default/Preferences`, JSON.stringify({ download: { default_directory: CHROME_DL, prompt_for_download: false, directory_upgrade: true }, profile: { exit_type: 'Normal' } }));
const chromeProc = spawn(CHROME, [`--user-data-dir=${ROOT}/profile`, '--remote-debugging-port=9334', '--no-first-run', '--no-default-browser-check',
  '--no-sandbox', `--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, 'about:blank'], { stdio: 'ignore' });
process.on('exit', () => { for (const p of [app, site, chromeProc]) try { p.kill('SIGKILL'); } catch {} });

for (let i = 0; i < 100; i++) { try { await fetch(`http://127.0.0.1:${PORT}/api/health`); break; } catch { await sleep(200); } }
await sleep(300);
const token = JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Token;
const api = (p, init = {}) => fetch(`http://127.0.0.1:${PORT}/api${p}`, { ...init, headers: { 'X-Token': token, 'Content-Type': 'application/json', ...(init.headers ?? {}) } });
const list = async () => (await api('/downloads')).json();
const rows = async (title) => (await list()).filter((d) => d.title.startsWith(title));

let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9334', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
await worker.evaluate(async ([token, port]) => chrome.storage.local.set({ token, port }), [token, PORT]);
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(150); }
  console.log('timeout waiting for', what); return null;
}
check('paired', !!(await waitFor(async () => (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'paired', 'paired', 10000)));

const page = await ctx.newPage();
await page.goto(SITE_URL + '/');
const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u + '/*' }))[0]?.id, SITE_URL);
const chromeItems = (name) => worker.evaluate((n) => chrome.downloads.search({}).then((l) => l.filter((i) => i.url.includes(n))), name);
const notes = () => worker.evaluate(() => chrome.notifications.getAll()).then(Object.keys);
const badge = () => worker.evaluate((id) => chrome.action.getBadgeText({ tabId: id }), tabId);
const watchBadge = async (ms) => { const seen = []; const end = Date.now() + ms; while (Date.now() < end) { const b = await badge(); if (seen.at(-1) !== b) seen.push(b); await sleep(50); } return seen; };

// A. Clicking a download link again (unsure it started): one Download in the App, no Chrome download,
// an "Already downloaded" notification. (A real double click starts only one Chrome download in Chrome 160.)
const badgesA = watchBadge(13000);
await page.dblclick('#report');
await sleep(400);
await page.click('#report');
const first = await waitFor(async () => (await rows('report')).length > 0, 'report in the App');
await sleep(3000);
const reportRows = await rows('report');
check('A clicked again: one Download in the App', reportRows.length === 1, reportRows.map((r) => `${r.title} ${r.state}`).join(', '));
check('A clicked again: Chrome kept no copy', (await chromeItems('report.bin')).length === 0);
const notesA = await notes();
check('A clicked again: the second click shows "Already downloaded" (stays until closed)', notesA.some((n) => n.startsWith('already-')), JSON.stringify(notesA));
check('A clicked again: the first shows "Taken over by the App"', notesA.some((n) => n.startsWith('captured-')));
const seenA = await badgesA;
check('A icon flashes ✓ then ! then goes back', seenA.includes('✓') && seenA.includes('!') && seenA.at(-1) !== '!' && seenA.at(-1) !== '✓', JSON.stringify(seenA));
const done = await waitFor(async () => { const [d] = await rows('report'); return d?.state === 'Done' ? d : null; }, 'report Done');
check('A the one Download is Done and byte-identical', !!done && sha(fs.readFileSync(done.filePath)) === sha(fs.readFileSync(`${ROOT}/served_report.bin`)));
const pending = (await worker.evaluate(() => chrome.storage.session.get(null).then((all) => Object.entries(all).filter(([k]) => k.startsWith('already-')))));
const [[, pendingBody] = []] = pending;
check('A the request is kept for Download anyway (link, final address, cookie)', !!pendingBody
  && pendingBody.linkUrl === `${SITE_URL}/dl/report.bin` && /\/cdn\/\d+\/report\.bin$/.test(pendingBody.url) && pendingBody.cookies === 'session=xyz', JSON.stringify(pendingBody && { ...pendingBody, userAgent: undefined }));
await worker.evaluate(() => chrome.notifications.getAll().then((n) => Promise.all(Object.keys(n).map((id) => chrome.notifications.clear(id)))));
await sleep(500);
check('A closing the notification forgets the kept request', (await worker.evaluate(() => chrome.storage.session.get(null).then((all) => Object.entries(all).filter(([k]) => k.startsWith('already-'))))).length === 0);

// B. Later, the row still listed (Done, file on disk): the same link again -> warned, nothing downloaded, Chrome keeps no copy.
const hitsBefore = (await (await fetch(`${SITE_URL}/hits`)).json())['report.bin'];
await page.click('#report');
const warned = await waitFor(async () => (await notes()).find((n) => n.startsWith('already-')), 'already notification');
check('B still listed, same link later: "Already downloaded"', !!warned);
await sleep(1000);
check('B nothing added to the list', (await rows('report')).length === 1);
check('B Chrome kept no copy', (await chromeItems('report.bin')).length === 0);
const hitsAfter = (await (await fetch(`${SITE_URL}/hits`)).json())['report.bin'];
check('B no download: only Chrome\'s own start reached the file', hitsAfter - hitsBefore <= 1, `requests=${hitsAfter - hitsBefore}`);
const why = await (await api('/downloads/file', { method: 'POST', body: JSON.stringify({ url: `${SITE_URL}/cdn/999/report.bin`, linkUrl: `${SITE_URL}/dl/report.bin` }) })).json();
check('B the App says "You already have this", with the date and the file', why.message === 'You already have this' && why.previous?.fileExists === true
  && why.previous?.inList === true && !!why.previous?.downloadedAt && why.download?.id === done.id, JSON.stringify({ message: why.message, previous: why.previous }));
// Download anyway: what the notification's button sends (the kept request, with force).
// (Service workers can't import(): sent from an extension page, with the Extension's own api.js.)
const extPage = await ctx.newPage();
await extPage.goto(`chrome-extension://${extId}/src/options.html`);
const anyway = await extPage.evaluate(async (id) => {
  const { [id]: body } = await chrome.storage.session.get(id);
  const { createFileDownload } = await import('/src/api.js');
  return createFileDownload({ ...body, force: true });
}, warned);
await extPage.close();
check('B Download anyway: the App takes it', anyway.status === 201, `status=${anyway.status} ${anyway.body?.title}`);
const again = await waitFor(async () => (await rows('report')).find((d) => d.title === 'report (1).bin' && d.state === 'Done'), 'report again Done');
check('B Download anyway: Done, as "report (1).bin" next to the first', !!again && sha(fs.readFileSync(again.filePath)) === sha(fs.readFileSync(`${ROOT}/served_report.bin`)), again?.title);
await worker.evaluate(() => chrome.notifications.getAll().then((n) => Promise.all(Object.keys(n).map((id) => chrome.notifications.clear(id)))));

// E. Both rows deleted from the list (files kept on disk): the App forgets them, the same link is taken over again.
for (const d of await rows('report')) await api(`/downloads/${d.id}`, { method: 'DELETE' });
check('E the files stay on disk', fs.existsSync(done.filePath) && fs.existsSync(again.filePath));
await page.click('#report');
const retaken = await waitFor(async () => { const [d] = await rows('report'); return d?.state === 'Done' ? d : null; }, 'report taken again');
await sleep(1000);
check('E deleted rows: the same link downloads again, no warning', !!retaken && !(await notes()).some((n) => n.startsWith('already-')), retaken?.title);
check('E Chrome kept no copy', (await chromeItems('report.bin')).length === 0);
await worker.evaluate(() => chrome.notifications.getAll().then((n) => Promise.all(Object.keys(n).map((id) => chrome.notifications.clear(id)))));

// F. The row stays listed but its file was deleted outside the App (Explorer): you no longer have it, no warning.
fs.rmSync(retaken.filePath);
await page.click('#report');
const fresh = await waitFor(async () => (await rows('report')).filter((d) => d.state === 'Done').length === 2, 'second report row');
await sleep(1000);
check('F file deleted on disk, row still listed: downloads again, no warning', !!fresh && !(await notes()).some((n) => n.startsWith('already-')),
  (await rows('report')).map((d) => `${d.title} ${d.state}`).join(', '));
await worker.evaluate(() => chrome.notifications.getAll().then((n) => Promise.all(Object.keys(n).map((id) => chrome.notifications.clear(id)))));

// C. Another file still downloads normally (no false alarm), with the ✓ sign.
const badgesC = watchBadge(5000);
await page.click('#notes');
const notesRow = await waitFor(async () => { const [d] = await rows('notes'); return d?.state === 'Done' ? d : null; }, 'notes Done');
check('C another link is not a duplicate and downloads', !!notesRow);
check('C ✓ on the icon', (await badgesC).includes('✓'));

// D. Popup: Download a Detected Video twice → "Added to your downloads", then the warning with Download anyway / Watch it.
await page.reload();
await waitFor(async () => (await badge()) !== '', 'video detected', 10000);
const popup = await ctx.newPage();
await popup.addInitScript((id) => { chrome.tabs.query = async () => [{ id }]; }, tabId);
await popup.goto(`chrome-extension://${extId}/src/popup.html`);
await popup.locator('#videos li').first().click();
await popup.waitForSelector('form button[value="download"]', { timeout: 120000 });
await popup.click('form button[value="download"]');
const added = await popup.waitForSelector('.note.ok.added', { timeout: 20000 }).catch(() => null);
check('D popup: "Added to your downloads" with Open download list', !!added && (await popup.locator('#format-panel button:has-text("Open download list")').count()) === 1,
  await popup.locator('#format-panel').innerText().catch(() => ''));
await popup.screenshot({ path: `${ROOT}/popup-added.png` });
await popup.locator('#videos li').first().click();
await popup.waitForSelector('form button[value="download"]', { timeout: 120000 });
await popup.click('form button[value="download"]');
const warn = await popup.waitForSelector('.note.warn', { timeout: 20000 }).catch(() => null);
const warnText = warn ? await warn.innerText() : '';
check('D popup: second Download warns "added a moment ago" or "You downloaded it a moment ago"', /a moment ago/.test(warnText), warnText);
check('D popup: Download anyway and Watch it offered', (await popup.locator('button:has-text("Download anyway")').count()) === 1 && (await popup.locator('button:has-text("Watch it")').count()) === 1);
await popup.screenshot({ path: `${ROOT}/popup-duplicate.png` });
check('D popup: still one video row', (await list()).filter((d) => d.kind === 'Video').length === 1);
await popup.click('button:has-text("Download anyway")');
const forced = await popup.waitForSelector('.note.ok.added', { timeout: 20000 }).catch(() => null);
check('D popup: Download anyway adds a second one', !!forced && (await list()).filter((d) => d.kind === 'Video').length === 2);
// G. Popup after deleting the video rows (files kept): the same video is added again, no warning.
for (const d of (await list()).filter((d) => d.kind === 'Video')) await api(`/downloads/${d.id}`, { method: 'DELETE' });
await popup.locator('#videos li').first().click();
await popup.waitForSelector('form button[value="download"]', { timeout: 120000 });
await popup.click('form button[value="download"]');
const readded = await popup.waitForSelector('.note.ok.added', { timeout: 20000 }).catch(() => null);
check('G popup: deleted video rows, Download adds it again without a warning', !!readded && (await popup.locator('.note.warn').count()) === 0
  && (await list()).filter((d) => d.kind === 'Video').length === 1);
const openTabs = ctx.pages().length;
await popup.click('#format-panel button:has-text("Open download list")');
// The side panel (side-panel feature) opens when Chrome counts the click as a user gesture, and the popup closes;
// otherwise the list opens in a tab.
const listTab = await waitFor(async () => popup.isClosed() || ctx.pages().find((p) => p.url().startsWith(`http://127.0.0.1:${PORT}/`)), 'list panel or tab', 5000);
check('D popup: Open download list opens the list (side panel or tab)', !!listTab, `popup closed=${popup.isClosed()} pages ${openTabs} -> ${ctx.pages().length}`);

await browser.close().catch(() => {});
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
process.exit(failed.length ? 1 : 0);
