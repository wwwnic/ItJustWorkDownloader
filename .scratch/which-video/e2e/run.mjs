// Real-Chrome check for which-video: Chrome for Testing + the real Extension + the App, on a local feed of 20 videos
// (site.mjs). Env: E2E_ROOT (work folder), APP_OUT (published App), CHROME (chrome binary), EXT (extension folder).
// Run under xvfb-run.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = process.env.E2E_ROOT ?? '/tmp/which-e2e';
const APP_OUT = process.env.APP_OUT ?? '/home/user/app-out';
const CHROME = process.env.CHROME;
const EXT = process.env.EXT ?? path.resolve(import.meta.dirname, '../../../extension');
const APPDATA = `${ROOT}/appdata`, MEDIA = `${ROOT}/media`;
const PORT = 5181, A = 8793, B = 8794, FEED = `http://127.0.0.1:${A}/feed`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

fs.rmSync(ROOT, { recursive: true, force: true });
for (const d of [APPDATA, MEDIA, `${ROOT}/profile/Default`]) fs.mkdirSync(d, { recursive: true });

// 20 clips, each its own length (5 + n seconds) and colour, so a row's length tells which video it was linked to.
const lengths = {};
const ff = (...args) => execFileSync('ffmpeg', ['-v', 'error', '-y', ...args]);
for (let n = 1; n <= 20; n++) {
  lengths[n] = 5 + n;
  const src = ['-f', 'lavfi', '-i', `testsrc2=size=320x180:rate=25:duration=${lengths[n]}`, '-vf', `hue=h=${n * 18}`];
  const h264 = ['-c:v', 'libx264', '-profile:v', 'baseline', '-level', '3.0', '-pix_fmt', 'yuv420p', '-g', '25', '-an'];
  if (n <= 8 || n === 17 || n === 18) ff(...src, ...h264, '-movflags', '+faststart', `${MEDIA}/plain${n}.mp4`);
  else ff(...src, ...h264, '-movflags', 'frag_keyframe+empty_moov+default_base_moof', `${MEDIA}/frag${n}.mp4`);
}
fs.renameSync(`${MEDIA}/frag19.mp4`, `${MEDIA}/seg19.m4s`);
fs.renameSync(`${MEDIA}/frag20.mp4`, `${MEDIA}/blob20.bin`);
fs.writeFileSync(`${MEDIA}/list19.m3u8`, `#EXTM3U\n#EXT-X-TARGETDURATION:${lengths[19]}\n#EXTINF:${lengths[19]},\nseg19.m4s\n#EXT-X-ENDLIST\n`);
ff('-f', 'lavfi', '-i', 'color=c=orange:size=320x180', '-frames:v', '1', `${MEDIA}/poster18.jpg`);
fs.writeFileSync(`${ROOT}/lengths.json`, JSON.stringify(lengths));

fs.writeFileSync(`${APPDATA}/settings.json`, JSON.stringify({ DownloadFolder: `${ROOT}/dl`, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg' }));
const app = spawn(`${APP_OUT}/DownloadManager.App`, [`--SettingsPath=${APPDATA}/settings.json`, '--LoginStart=off'], { cwd: APP_OUT, stdio: ['ignore', 'ignore', 'pipe'] });
app.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
const site = spawn('node', [path.join(import.meta.dirname, 'site.mjs'), String(A), String(B), ROOT], { stdio: 'inherit' });
fs.writeFileSync(`${ROOT}/profile/Default/Preferences`, JSON.stringify({ profile: { exit_type: 'Normal' } }));
const chromeProc = spawn(CHROME, [`--user-data-dir=${ROOT}/profile`, '--remote-debugging-port=9335', '--no-first-run', '--no-default-browser-check',
  '--no-sandbox', '--autoplay-policy=no-user-gesture-required', `--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, 'about:blank'], { stdio: 'ignore' });
process.on('exit', () => { for (const p of [app, site, chromeProc]) try { p.kill('SIGKILL'); } catch {} });

for (let i = 0; i < 100; i++) { try { await fetch(`http://127.0.0.1:${PORT}/api/health`); break; } catch { await sleep(200); } }
await sleep(300);
const token = JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Token;

let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9335', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
await worker.evaluate(async ([t, p]) => chrome.storage.local.set({ token: t, port: p }), [token, PORT]);
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn().catch(() => null); if (v) return v; await sleep(200); }
  console.log('timeout waiting for', what); return null;
}
check('paired', !!(await waitFor(async () => (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'paired', 'paired', 10000)));

// The popup opened as a page, told which tab is "active".
await ctx.addInitScript(() => {
  if (location.protocol !== 'chrome-extension:' || !location.pathname.endsWith('/popup.html')) return;
  const id = Number(new URLSearchParams(location.hash.slice(1)).get('tab'));
  const query = chrome.tabs.query.bind(chrome.tabs);
  chrome.tabs.query = async (o) => (o?.active ? [{ id }] : query(o));
});
let popupPage = null;
async function popupRows(tabId) {
  if (popupPage) await popupPage.close();
  const url = `chrome-extension://${extId}/src/popup.html#tab=${tabId}`;
  const opened = ctx.waitForEvent('page', { predicate: (p) => p.url() === url });
  await worker.evaluate((u) => chrome.windows.create({ url: u, focused: false, width: 400, height: 900 }), url);
  popupPage = await opened;
  await popupPage.waitForSelector('#videos li');
  await sleep(500);
  const rows = await popupPage.$$eval('#videos li', (lis) => lis.map((li) => ({
    title: li.title.split('\n')[1],
    pinned: li.querySelector('.pinned-label')?.textContent ?? null,
    picture: li.querySelector('.pic img')?.getAttribute('src') ?? '',
    length: li.querySelector('.pic .length')?.textContent ?? '',
    detail: li.querySelector('.detail')?.textContent ?? '',
  })));
  const note = await popupPage.$eval('#unmatched', (n) => (n.hidden ? '' : n.textContent));
  return { rows, note };
}
const file = (r) => (r.title ?? '').split('/').pop();
const row = (rows, name) => rows.find((r) => file(r) === name);
const len = (n) => { const s = lengths[n]; return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`; };

const page = await ctx.newPage();
await page.goto(FEED);
const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u }))[0]?.id, FEED);
const loadedAt = Date.now();
await page.waitForFunction(() => [...document.querySelectorAll('video.mse:not([data-later])')].every((v) => v.dataset.ready), null, { timeout: 20000 });
const inFrames = await waitFor(async () => {
  const s = await worker.evaluate(async (k) => (await chrome.storage.session.get(k))[k], `players:${tabId}`);
  const frames = new Set(Object.values(s?.players ?? {}).map((p) => p.frameId));
  return frames.size >= 3 ? s : null;
}, 'Players from the iframes');
check('Players reported from the page and both iframes', !!inFrames, `players=${Object.keys(inFrames?.players ?? {}).length}`);

// A. Nothing played yet: the plain files are linked by their address (picture, length); the Media Source players that
// set up together are not linked (no wrong picture); nothing is pinned.
await sleep(1500);
let { rows, note } = await popupRows(tabId);
check('A all the videos the page fetched are listed', [1, 2, 3, 4, 5, 6, 7, 8].every((n) => row(rows, `plain${n}.mp4`)) && [9, 10, 11, 12, 13, 14, 15, 16].every((n) => row(rows, `frag${n}.mp4`))
  && row(rows, 'plain17.mp4') && row(rows, 'plain18.mp4'), `rows=${rows.length}`);
const plainOk = [1, 2, 3, 4, 5, 6, 7, 8].filter((n) => { const r = row(rows, `plain${n}.mp4`); return r?.picture.startsWith('data:image/jpeg') && r.length === len(n); });
check('A each plain file row shows a frame and its own length', plainOk.length === 8, `ok=${plainOk.join(',')} e.g. ${JSON.stringify({ ...row(rows, 'plain3.mp4'), picture: row(rows, 'plain3.mp4')?.picture.slice(0, 30) })}`);
const loadedTogether = [9, 10, 11, 12, 13, 14, 15].map((n) => row(rows, `frag${n}.mp4`));
check('A Media Source videos set up together and not played: no picture, no length (not guessed)', loadedTogether.every((r) => r && !r.picture && !r.length),
  JSON.stringify(loadedTogether.map((r) => [file(r), !!r?.picture, r?.length])));
check('A nothing pinned, no note', rows.every((r) => !r.pinned) && !note, note);
check('A the iframe\'s plain file (other site) is linked by address', row(rows, 'plain17.mp4')?.length === len(17));
const r18 = row(rows, 'plain18.mp4');
check('A a video from another site without CORS: its poster, not a frame', r18?.picture === `http://127.0.0.1:${B}/media/poster18.jpg` && r18.length === len(18), JSON.stringify(r18));

// B. Play a Facebook-like Media Source video (it fetches the rest of its file while it plays): it's matched, first, marked.
await sleep(Math.max(0, loadedAt + 16000 - Date.now())); // past the set-up moment of the feed's players
await page.evaluate(() => document.getElementById('v12').play());
await sleep(6000);
({ rows, note } = await popupRows(tabId));
check('B the video playing now is first and marked "Playing now"', file(rows[0]) === 'frag12.mp4' && rows[0].pinned === '▶ Playing now', JSON.stringify(rows.slice(0, 2).map((r) => [file(r), r.pinned])));
check('B its row shows a frame and its own length', rows[0].picture.startsWith('data:image/jpeg') && rows[0].length === len(12), `${rows[0].length} vs ${len(12)}`);
check('B only that one is marked', rows.filter((r) => r.pinned).length === 1);
await popupPage.setViewportSize({ width: 360, height: 820 });
await popupPage.screenshot({ path: `${ROOT}/popup-playing-now.png` });
check('B the other Media Source videos stay unmatched', [9, 10, 11, 13, 14, 15].every((n) => !row(rows, `frag${n}.mp4`)?.picture));
const prepared = (await worker.evaluate(() => chrome.storage.session.get('prepared'))).prepared?.[tabId] ?? {};
check('B the video playing now was prepared', Object.keys(prepared).some((k) => k.endsWith('/frag12.mp4')), JSON.stringify(Object.keys(prepared).map((k) => k.split('/').pop())));

// C. Another video: the pin moves; after a pause it's "Played last".
await page.evaluate(() => { document.getElementById('v12').pause(); document.getElementById('v3').play(); });
await sleep(2500);
({ rows } = await popupRows(tabId));
check('C switching videos moves the pin', file(rows[0]) === 'plain3.mp4' && rows[0].pinned === '▶ Playing now' && !row(rows, 'frag12.mp4').pinned,
  JSON.stringify(rows.slice(0, 2).map((r) => [file(r), r.pinned])));
await page.evaluate(() => document.getElementById('v3').pause());
await sleep(1500);
({ rows } = await popupRows(tabId));
check('C paused: "Played last"', file(rows[0]) === 'plain3.mp4' && rows[0].pinned === 'Played last', JSON.stringify([file(rows[0]), rows[0].pinned]));
check('C frag12 keeps its picture and length after it stopped', row(rows, 'frag12.mp4')?.length === len(12) && !!row(rows, 'frag12.mp4')?.picture);

// D. A Media Source player inside an iframe from another site: matched within its frame.
const f16 = page.frames().find((f) => f.url().includes('n=16'));
await f16.evaluate(() => document.getElementById('v16').play());
await sleep(6000);
({ rows } = await popupRows(tabId));
check('D the iframe\'s player is first, with its frame and length', file(rows[0]) === 'frag16.mp4' && rows[0].pinned === '▶ Playing now'
  && rows[0].picture.startsWith('data:image/jpeg') && rows[0].length === len(16), JSON.stringify({ ...rows[0], picture: rows[0].picture.slice(0, 25) }));
await f16.evaluate(() => document.getElementById('v16').pause());

// E. An HLS-style player set up alone later (playlist fetched once, pieces not listed): matched by the moment it set up.
await page.evaluate(() => window.setUpLater('v19'));
await page.waitForFunction(() => document.getElementById('v19').dataset.ready, null, { timeout: 10000 });
await page.evaluate(() => document.getElementById('v19').play());
await sleep(3000);
({ rows } = await popupRows(tabId));
check('E the playlist\'s row is first, with its frame and length', file(rows[0]) === 'list19.m3u8' && rows[0].pinned === '▶ Playing now'
  && rows[0].picture.startsWith('data:image/jpeg') && rows[0].length === len(19), JSON.stringify({ ...rows[0], picture: rows[0].picture.slice(0, 25) }));
check('E the HLS row\'s detail line shows the quality', /\d+p/.test(rows[0].detail), rows[0].detail);
await page.evaluate(() => document.getElementById('v19').pause());
await sleep(16000); // past v19's set-up moment

// F. A video whose file isn't listed plays: nothing pinned, the popup says so.
await page.evaluate(() => window.setUpLater('v20'));
await page.waitForFunction(() => document.getElementById('v20').dataset.ready, null, { timeout: 10000 });
await page.evaluate(() => document.getElementById('v20').play());
await sleep(5000);
({ rows, note } = await popupRows(tabId));
check('F a playing video with no row: nothing pinned, the popup says so', rows.every((r) => !r.pinned) && note === "The video playing now isn't matched to a row yet.",
  JSON.stringify({ note, first: [file(rows[0]), rows[0].pinned] }));

// G. A click on the pinned row still opens the picker for that video.
await page.evaluate(() => { document.getElementById('v20').pause(); document.getElementById('v7').play(); });
await sleep(2500);
({ rows } = await popupRows(tabId));
await popupPage.locator('#videos li').first().click();
await popupPage.waitForSelector('#format-panel form, #format-panel .note', { timeout: 60000 });
const panel = await popupPage.locator('#format-panel').innerText();
check('G clicking the pinned row opens its Formats', file(rows[0]) === 'plain7.mp4' && /Original \(mp4\)/.test(panel), panel.replace(/\n/g, ' | ').slice(0, 120));

// G2. A feed takes a playing video out of the page: it no longer counts as playing.
await page.evaluate(() => document.getElementById('v7').remove());
await sleep(1500);
({ rows } = await popupRows(tabId));
check('G2 a video taken out of the page while playing: "Played last"', file(rows[0]) === 'plain7.mp4' && rows[0].pinned === 'Played last',
  JSON.stringify([file(rows[0]), rows[0].pinned]));

// G3. A row far down the list: its Formats open right under it, in view, with no scrolling by hand.
({ rows } = await popupRows(tabId));
const far = popupPage.locator('#videos > li:not(.panel-row)').nth(15);
const farName = await far.getAttribute('title');
await far.click();
await popupPage.waitForSelector('#format-panel form, #format-panel .note', { timeout: 60000 });
await sleep(300);
const placed = await popupPage.evaluate(() => {
  const panel = document.getElementById('format-panel');
  const host = panel.closest('li');
  const button = panel.querySelector('button[type=submit]') ?? panel;
  const r = button.getBoundingClientRect();
  return {
    underRow: !!host?.previousElementSibling?.classList.contains('selected'),
    rowTitle: host?.previousElementSibling?.title,
    inView: r.top >= 0 && r.bottom <= window.innerHeight,
    rowsBelow: host ? [...host.parentElement.children].indexOf(host) < host.parentElement.children.length - 1 : false,
  };
});
check('G3 a far row\'s Formats open right under it, Download in view', placed.underRow && placed.rowTitle === farName && placed.inView && placed.rowsBelow,
  JSON.stringify({ ...placed, rowTitle: placed.rowTitle?.split('\n')[0] }));
await popupPage.screenshot({ path: `${ROOT}/popup-options-under-row.png` });

// H. A new page in the tab forgets the Players.
await page.goto(`http://127.0.0.1:${A}/media/poster18.jpg`);
await sleep(1500);
const after = await worker.evaluate(async (k) => (await chrome.storage.session.get(k))[k], `players:${tabId}`);
check('H a new page forgets the tab\'s Players and hits', !after || Object.keys(after.players).length === 0, JSON.stringify(after && Object.keys(after.players)));

// I. The "Download" button on a video, on a feed shaped like Facebook's.
await page.bringToFront();
await page.goto(`http://127.0.0.1:${A}/fb`);
await page.waitForFunction(() => [...document.querySelectorAll('video.mse')].every((v) => v.dataset.ready), null, { timeout: 15000 });
const chosenNow = () => worker.evaluate(async (k) => (await chrome.storage.session.get(k))[k] ?? null, `chosen:${tabId}`);
/** Points at a post's video, then clicks where the button shows (its top right corner). */
async function pressButton(id) {
  const r = await page.evaluate((i) => { const b = document.getElementById(i).getBoundingClientRect(); return { x: b.x, y: b.y, w: b.width, h: b.height }; }, id);
  await page.mouse.move(r.x + r.w / 2, r.y + r.h / 2, { steps: 4 });
  await sleep(300);
  await page.mouse.move(r.x + r.w - 40, r.y + 18, { steps: 3 });
  await sleep(200);
  await page.mouse.click(r.x + r.w - 40, r.y + 18);
}
// The popup that chrome.action.openPopup opens isn't one of Playwright's pages: read it over its own DevTools socket.
/** The open popup as { evaluate(fn), waitFor(fn), close() }, or null when none opened in time. */
async function realPopup(ms = 5000) {
  for (let t = 0; t < ms; t += 250) {
    const list = await (await fetch('http://127.0.0.1:9335/json/list')).json();
    const info = list.find((i) => i.url === `chrome-extension://${extId}/src/popup.html`);
    if (info) {
      const ws = new WebSocket(info.webSocketDebuggerUrl);
      await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
      let id = 0;
      const pending = new Map();
      ws.onmessage = (m) => { const d = JSON.parse(m.data); pending.get(d.id)?.(d); pending.delete(d.id); };
      const send = (method, params) => new Promise((r) => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
      const evaluate = async (fn) => (await send('Runtime.evaluate', { expression: `(${fn})()`, awaitPromise: true, returnByValue: true })).result?.result?.value;
      return {
        evaluate,
        async waitFor(fn, wait = 30000) { for (let w = 0; w < wait; w += 250) { const v = await evaluate(fn); if (v) return v; await sleep(250); } return null; },
        async screenshot(file) { fs.writeFileSync(file, Buffer.from((await send('Page.captureScreenshot', {})).result.data, 'base64')); },
        async close() { await fetch(`http://127.0.0.1:9335/json/close/${info.id}`).catch(() => {}); ws.close(); },
      };
    }
    await sleep(250);
  }
  return null;
}
const clicksBefore = await page.evaluate(() => window.pageClicks);
await pressButton('fb1');
await sleep(800);
const stored1 = await chosenNow();
const opened1 = await realPopup();
check('I the button\'s click doesn\'t reach the page', (await page.evaluate(() => window.pageClicks)) === clicksBefore);
let chosenRow;
if (opened1) {
  chosenRow = await opened1.waitFor(() => document.querySelector('li.chosen') && ({ detail: document.querySelector('li.chosen .detail')?.textContent, title: document.querySelector('li.chosen')?.title }), 10000);
} else chosenRow = stored1 && { detail: stored1.how, title: stored1.pageUrl };
check('I a post\'s video: its own post link, tracking dropped, popup opened with it first',
  !!opened1 && /^Its own link · \/someone\/posts\/pfbid0abc/.test(chosenRow?.detail ?? '') && chosenRow.title.endsWith('\nhttp://127.0.0.1:8793/someone/posts/pfbid0abc'),
  JSON.stringify({ opened: !!opened1, chosenRow, stored1 }));
if (opened1) {
  await opened1.waitFor(() => !!document.querySelector('#format-panel form, #format-panel .note'), 120000);
  const panel1 = await opened1.evaluate(() => document.getElementById('format-panel').innerText);
  const under = await opened1.evaluate(() => document.getElementById('format-panel').closest('li')?.previousElementSibling?.classList.contains('chosen'));
  await opened1.screenshot(`${ROOT}/popup-chosen-on-page.png`);
  check('I its qualities open at once, under it, read by yt-dlp from the post\'s page', under && /Download/.test(panel1) && /Post one/.test(panel1), panel1.replace(/\n/g, ' | ').slice(0, 140));
  await opened1.close();
}
await page.bringToFront();
const targetOf = async (id) => {
  await pressButton(id);
  await sleep(800);
  const p = await realPopup();
  let t = await chosenNow();
  if (p) {
    t = await p.waitFor(() => document.querySelector('li.chosen')?.title.split('\n')[1], 10000);
    await p.close();
    await page.bringToFront();
  }
  return typeof t === 'string' ? t : t?.mediaUrl ?? t?.pageUrl;
};
const reel = await targetOf('fb2');
check('I a reel: its reel link', reel === `http://127.0.0.1:${A}/reel/123456/?s=ifu`, reel);
const both = await targetOf('fb3');
check('I a post with a video link and a post link: the video link', both === `http://127.0.0.1:${A}/page/videos/987/`, both);
const none = await targetOf('fb4');
check('I no link near it: its own file', none === `http://127.0.0.1:${A}/media/plain6.mp4`, none);
await worker.evaluate(() => chrome.storage.local.set({ videoButton: false }));
await sleep(300);
await worker.evaluate(async (k) => chrome.storage.session.remove(k), `chosen:${tabId}`);
const clicksOff = await page.evaluate(() => window.pageClicks);
await pressButton('fb1');
await sleep(800);
check('I turned off in Settings: no button, the page gets its click', !(await chosenNow()) && !(await realPopup(1500))
  && (await page.evaluate(() => window.pageClicks)) === clicksOff + 1);
await worker.evaluate(() => chrome.storage.local.set({ videoButton: true }));

const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
process.exit(failed.length ? 1 : 0);
