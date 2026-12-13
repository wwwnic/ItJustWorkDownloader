// Real yt-dlp + ffmpeg + Chrome for Testing against the local "hosting site" (server.mjs).
//   node run.mjs   (App published to /home/claude/app-out, Chrome for Testing in /home/claude/chrome, media in /home/claude/e2e-hp/media)
// Part 1 calls the App's API like the popup would; part 2 drives the real Extension and popup in Chrome.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = '/home/claude/e2e-hp';
const APPDATA = `${ROOT}/appdata`;
const DL = `${ROOT}/app-downloads`;
const PORT = 5179;
const CHROME = '/home/claude/chrome/chrome/linux-160.0.8195.19/chrome-linux64/chrome';
const EXTENSION = path.resolve(HERE, '../../../extension');
const BLOG = 'http://127.0.0.1:8770';
const CDN = 'http://127.0.0.1:8772';
const PLAYER_REFERER = 'http://localhost:8771/';

const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

for (const d of [APPDATA, DL, `${ROOT}/profile`]) fs.rmSync(d, { recursive: true, force: true });
fs.mkdirSync(APPDATA, { recursive: true });
fs.writeFileSync(`${APPDATA}/settings.json`, JSON.stringify({ DownloadFolder: DL, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg' }));

const site = spawn('node', [`${HERE}/server.mjs`, `${ROOT}/media`], { stdio: 'inherit' });
const app = spawn('/home/claude/app-out/DownloadManager.App', [`--SettingsPath=${APPDATA}/settings.json`, '--LoginStart=off'], { cwd: '/home/claude/app-out', stdio: ['ignore', 'ignore', 'pipe'] });
app.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
let chromeProc;
process.on('exit', () => { for (const p of [app, site, chromeProc]) try { p?.kill('SIGKILL'); } catch {} });

for (let i = 0; i < 100; i++) { try { await fetch(`http://127.0.0.1:${PORT}/api/health`); break; } catch { await sleep(200); } }
await sleep(500);
const token = JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Token;
const api = (p, init = {}) => fetch(`http://127.0.0.1:${PORT}/api${p}`, { ...init, headers: { 'X-Token': token, 'Content-Type': 'application/json', ...(init.headers ?? {}) } });
const post = async (p, body) => { const r = await api(p, { method: 'POST', body: JSON.stringify(body) }); return { status: r.status, body: await r.json().catch(() => null) }; };
const cdnLog = async () => (await fetch(`${CDN}/log`)).json();

async function waitFor(fn, what, ms = 60000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(300); }
  console.log('timeout waiting for', what); return null;
}
const settled = (id) => waitFor(async () => {
  const d = (await (await api('/downloads')).json()).find((x) => x.id === id);
  return d && !['Waiting', 'Downloading'].includes(d.state) ? d : null;
}, `download ${id}`, 120000);

/** ffprobe: container, streams, duration; plus a full decode that must print no error. */
function probe(file) {
  const out = JSON.parse(execFileSync('ffprobe', ['-v', 'error', '-show_entries', 'format=format_name,duration:stream=codec_type', '-of', 'json', file]));
  const decodeErrors = execFileSync('ffmpeg', ['-v', 'error', '-i', file, '-f', 'null', '-'], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
  return { format: out.format.format_name, duration: Number(out.format.duration), streams: out.streams.map((s) => s.codec_type).sort().join('+'), decodeErrors };
}
function checkFile(label, d, ext) {
  check(`${label} Done`, d?.state === 'Done', d ? `${d.state} ${d.errorMessage ?? ''}` : '');
  if (d?.state !== 'Done') return;
  check(`${label} file is .${ext}`, d.filePath.endsWith('.' + ext), d.filePath);
  const p = probe(d.filePath);
  check(`${label} plays: video+audio, ~10 s, no decode error`, p.streams === 'audio+video' && Math.abs(p.duration - 10) < 0.6 && p.decodeErrors === '', JSON.stringify(p));
}

// ---------- Part 1: App API with real yt-dlp ----------
const headers = { referrer: PLAYER_REFERER, origin: 'http://localhost:8771', userAgent: 'Mozilla/5.0 TestPlayer Chrome/160', cookies: 'cdnsess=api456' };
const cases = [
  ['API HLS', `${CDN}/hls/index.m3u8`, 'mp4'],
  ['API DASH', `${CDN}/dash/manifest.mpd`, 'mp4'],
  ['API MP4 behind redirect', `${CDN}/get_video?id=42&token=abc`, 'mp4'],
];
const bare = await post('/formats', { mediaUrl: cases[0][1] });
check('API without player headers is refused (as before)', bare.status === 422, `${bare.status} ${bare.body?.message ?? ''}`);
for (const [label, mediaUrl, ext] of cases) {
  const f = await post('/formats', { pageUrl: `${BLOG}/post/hls`, mediaUrl, ...headers });
  check(`${label} Formats listed from the media URL`, f.status === 200 && f.body?.source === 'media', `${f.status} ${JSON.stringify(f.body?.formats?.map((x) => x.label) ?? f.body)}`);
  if (f.status !== 200) continue;
  const c = await post('/downloads', { mediaUrl, formatId: f.body.formats[0].id, formatLabel: f.body.formats[0].label, title: label, ...headers });
  check(`${label} accepted`, c.status === 201, String(c.status));
  if (c.status === 201) checkFile(label, await settled(c.body.id), ext);
}
const apiReqs = (await cdnLog()).filter((r) => !r.browser && r.ua?.includes('TestPlayer'));
check('API every CDN request carried the Referer, Origin and user agent', apiReqs.length > 0 && apiReqs.every((r) => r.referer === PLAYER_REFERER && r.origin === 'http://localhost:8771' && r.status !== 403), `${apiReqs.length} requests`);
check('API cookie reached the CDN', apiReqs.some((r) => r.cookie?.includes('cdnsess=api456')));

// A raw MPEG-TS result is remuxed to MP4 (served straight, no player headers needed by yt-dlp here)
const ts = `${ROOT}/media/hls/seg000.ts`;
fs.copyFileSync(ts, `${ROOT}/media/raw.ts`);
const fts = await post('/formats', { mediaUrl: `${CDN}/raw.ts`, ...headers });
if (fts.status === 200) {
  const c = await post('/downloads', { mediaUrl: `${CDN}/raw.ts`, formatId: fts.body.formats[0].id, title: 'Raw TS', ...headers });
  const d = await settled(c.body.id);
  check('API raw .ts remuxed to .mp4', d?.state === 'Done' && d.filePath.endsWith('.mp4') && probe(d.filePath).format.includes('mp4'), d?.filePath ?? '');
  check('API no .ts left next to it', !fs.readdirSync(DL).some((n) => n.startsWith('Raw TS') && n.endsWith('.ts')));
} else check('API raw .ts listed', false, JSON.stringify(fts));

// ---------- Part 2: real Chrome, real Extension, real popup ----------
const part2From = (await cdnLog()).length;
fs.mkdirSync(`${ROOT}/profile/Default`, { recursive: true });
fs.writeFileSync(`${ROOT}/profile/Default/Preferences`, JSON.stringify({ profile: { exit_type: 'Normal' } }));
chromeProc = spawn(CHROME, [
  `--user-data-dir=${ROOT}/profile`, '--remote-debugging-port=9334', '--no-first-run', '--no-default-browser-check', '--no-sandbox',
  '--autoplay-policy=no-user-gesture-required', `--disable-extensions-except=${EXTENSION}`, `--load-extension=${EXTENSION}`, 'about:blank'], { stdio: 'ignore' });
let browser;
for (let i = 0; i < 60 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9334', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
await worker.evaluate(async ([t, p]) => chrome.storage.local.set({ token: t, port: p }), [token, PORT]);
await sleep(1500);
check('Chrome extension paired', (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'paired');

for (const [kind, label] of [['hls', 'hls'], ['dash', 'dash'], ['mp4', 'mp4']]) {
  const tab = await ctx.newPage();
  await tab.goto(`${BLOG}/post/${kind}`);
  const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u }))[0]?.id, `${BLOG}/post/${kind}`);
  const spotted = await waitFor(async () => {
    const { tabs = {} } = await worker.evaluate(() => chrome.storage.session.get('tabs'));
    return tabs[tabId]?.videos?.find((v) => v.kind === label);
  }, `${kind} spotted`, 30000);
  check(`Chrome ${kind}: player stream spotted in the iframe`, !!spotted, spotted ? spotted.mediaUrl : '');
  if (!spotted) { await tab.close(); continue; }
  check(`Chrome ${kind}: Referer of the player kept`, spotted.referrer === PLAYER_REFERER, `referrer=${spotted.referrer} origin=${spotted.origin}`);

  // The real popup, told that the blog tab is the active one.
  const popup = await ctx.newPage();
  await popup.addInitScript((id) => { chrome.tabs.query = async () => [{ id }]; }, tabId);
  await popup.goto(`chrome-extension://${extId}/src/popup.html`);
  const before = (await (await api('/downloads')).json()).length;
  await popup.locator('#videos li', { hasText: label }).filter({ has: popup.locator('.kind', { hasText: label }) }).first().click();
  const picker = await popup.waitForSelector('form button[type=submit]', { timeout: 120000 }).catch(() => null);
  check(`Chrome ${kind}: popup lists Formats`, !!picker, picker ? '' : await popup.locator('#format-panel').innerText().catch(() => ''));
  if (picker) {
    await picker.click();
    // Part 1 already fetched this media URL: the duplicate warning shows; "Download anyway" goes on.
    const again = await popup.waitForSelector('.note.ok, button:has-text("Download anyway")', { timeout: 20000 }).catch(() => null);
    if (again && (await again.innerText()).includes('Download anyway')) await again.click();
    const accepted = await popup.waitForSelector('.note.ok', { timeout: 20000 }).catch(() => null);
    check(`Chrome ${kind}: Download accepted`, !!accepted, accepted ? await accepted.innerText() : await popup.locator('#format-panel').innerText());
    const d = await waitFor(async () => { const l = await (await api('/downloads')).json(); return l.length > before ? l[0] : null; }, 'new download');
    if (d) checkFile(`Chrome ${kind}`, await settled(d.id), 'mp4');
  }
  await popup.close();
  await tab.close();
}
const chromeReqs = (await cdnLog()).slice(part2From).filter((r) => !r.browser);
check('Chrome: every App request carried the player Referer and Chrome UA', chromeReqs.length > 0 && chromeReqs.every((r) => r.referer === PLAYER_REFERER && r.ua?.includes('Chrome/160') && r.status !== 403), `${chromeReqs.length} requests`);
check('Chrome: the cookie Chrome has for the CDN reached it', chromeReqs.some((r) => r.cookie?.includes('cdnsess=blog123')));

const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
await browser.close().catch(() => {});
process.exit(failed.length ? 1 : 0);
