// Watch while downloading, end to end: real yt-dlp, ffmpeg, VLC (cvlc, dummy outputs) and Chrome for Testing
// against a slow local video site (server.mjs).
//   sh make-media.sh /home/claude/e2e-ww/media && npm install && node run.mjs
// Needs: the App built (dotnet build), cvlc and a user "tester" to run it (VLC refuses root),
// Chrome for Testing in /home/claude/chrome/chrome-linux64.
// Part 1 calls the App's API like the popup does; part 2 drives the real Extension popup in Chrome.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const REPO = path.resolve(HERE, '../../..');
const ROOT = '/home/claude/e2e-ww';
const APPDATA = `${ROOT}/appdata`;
const DL = `${ROOT}/downloads`;
const VLCLOG = `${ROOT}/vlc`;
const PORT = 5185;
const APP = `${REPO}/app/DownloadManager.App/bin/Debug/net10.0/DownloadManager.App`;
const CHROME = '/home/claude/chrome/chrome-linux64/chrome';
const EXTENSION = `${REPO}/extension`;
const SITE = 'http://127.0.0.1:8780';
const CLIP = 60;
// Per connection. Watching needs ~210 KB/s (1.5 Mbit/s picture + sound): a slow site, but one a person can watch.
const RATE = 250_000;

const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

for (const d of [APPDATA, DL, VLCLOG, `${ROOT}/profile`]) fs.rmSync(d, { recursive: true, force: true });
for (const d of [APPDATA, DL, VLCLOG]) fs.mkdirSync(d, { recursive: true });
fs.chmodSync(DL, 0o777); // VLC runs as tester and never writes there, but the App's files must stay readable

// The "VLC" the App starts: cvlc as tester, dummy outputs, 20 s, its log kept per start.
const VLC = `${ROOT}/vlc.sh`;
fs.writeFileSync(VLC, `#!/bin/sh
n=$(date +%s%N)
printf '%s\\n' "$@" > ${VLCLOG}/$n.args
exec sudo -u tester cvlc --intf dummy --vout dummy --aout dummy --run-time 20 --play-and-exit -vv "$@" > ${VLCLOG}/$n.log 2>&1
`, { mode: 0o755 });
fs.writeFileSync(`${APPDATA}/settings.json`, JSON.stringify({
  DownloadFolder: DL, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg', VlcPath: VLC, FileConnections: 8, StreamConnections: 3,
}));

const site = spawn('node', [`${HERE}/server.mjs`, `${ROOT}/media`, String(RATE)], { stdio: 'inherit' });
const app = spawn(APP, [`--SettingsPath=${APPDATA}/settings.json`, '--LoginStart=off'], { cwd: path.dirname(APP), stdio: ['ignore', 'ignore', 'pipe'] });
app.stderr.on('data', (d) => process.stderr.write('[app] ' + d));
let chromeProc;
const children = [];
process.on('exit', () => { for (const p of [app, site, chromeProc, ...children]) try { p?.kill('SIGKILL'); } catch {} });

for (let i = 0; i < 100; i++) { try { await fetch(`http://127.0.0.1:${PORT}/api/health`); break; } catch { await sleep(200); } }
await sleep(500);
const token = JSON.parse(fs.readFileSync(`${APPDATA}/settings.json`, 'utf8')).Token;
const api = (p, init = {}) => fetch(`http://127.0.0.1:${PORT}/api${p}`, { ...init, headers: { 'X-Token': token, 'Content-Type': 'application/json', ...(init.headers ?? {}) } });
const send = async (method, p, body) => { const r = await api(p, { method, body: body && JSON.stringify(body) }); return { status: r.status, body: await r.json().catch(() => null) }; };
const post = (p, body) => send('POST', p, body ?? {});
const download = async (id) => (await (await api('/downloads')).json()).find((x) => x.id === id);
const siteLog = async () => (await fetch(`${SITE}/log`)).json();

async function waitFor(fn, what, ms = 60000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(250); }
  console.log('timeout waiting for', what); return null;
}
const settled = (id) => waitFor(async () => { const d = await download(id); return d && !['Waiting', 'Downloading'].includes(d.state) ? d : null; }, `download ${id}`, 240000);
const vlcStarts = () => fs.readdirSync(VLCLOG).filter((n) => n.endsWith('.log')).sort();

/** What VLC did in one run: which decoders it opened and how far it read, from its -vv log. */
function vlcReport(name) {
  const log = fs.readFileSync(`${VLCLOG}/${name}`, 'utf8');
  const decoders = [...log.matchAll(/using (audio |video )?decoder module "(\w+)"/g)].map((m) => m[2]);
  return {
    video: /looking for video decoder module/.test(log) && /using (video )?decoder module "(avcodec|ffmpeg)"/.test(log),
    audio: /looking for audio decoder module/.test(log) && /using (audio )?decoder module "(faad|avcodec)"/.test(log),
    decoders,
    errors: (log.match(/(main|core) (input|decoder|stream) error: .*/g) ?? []).slice(0, 3),
    log,
  };
}

/** ffprobe streams and duration, plus a full decode that must print nothing. */
function probe(file) {
  const out = JSON.parse(execFileSync('ffprobe', ['-v', 'error', '-show_entries', 'format=format_name,duration:stream=codec_type', '-of', 'json', file]));
  const decodeErrors = execFileSync('ffmpeg', ['-v', 'error', '-i', file, '-f', 'null', '-'], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });
  return { format: out.format.format_name, duration: Number(out.format.duration), streams: out.streams.map((s) => s.codec_type).sort().join('+'), decodeErrors };
}
function checkFile(label, d) {
  check(`${label}: Done`, d?.state === 'Done', d ? `${d.state} ${d.errorMessage ?? ''}` : '');
  if (d?.state !== 'Done') return;
  const p = probe(d.filePath);
  check(`${label}: final file has video+audio, ~${CLIP} s, no decode error`, p.streams === 'audio+video' && Math.abs(p.duration - CLIP) < 1 && p.decodeErrors === '', `${path.basename(d.filePath)} ${JSON.stringify({ ...p, decodeErrors: p.decodeErrors.slice(0, 200) })}`);
}

// ---------- Part 1: the App's API with real yt-dlp, Play starts VLC while it downloads ----------
const cases = [
  ['Plain MP4 (index at the end)', `${SITE}/m/moovend.mp4`, `${SITE}/p/plain`],
  ['HLS TS', `${SITE}/m/ts/index.m3u8`, `${SITE}/p/ts`],
  ['HLS fMP4 with separate sound', `${SITE}/m/fm/master.m3u8`, `${SITE}/p/fm`],
  ['HLS AES-128', `${SITE}/m/enc/index.m3u8`, `${SITE}/p/enc`],
  ['DASH (separate picture and sound)', `${SITE}/m/dash/manifest.mpd`, `${SITE}/p/dash`],
];
const ids = {};
for (const [label, mediaUrl] of cases) {
  const f = await post('/formats', { mediaUrl });
  check(`${label}: Formats listed`, f.status === 200 && f.body?.formats?.length > 0, `${f.status} ${JSON.stringify(f.body?.formats?.map((x) => x.label) ?? f.body)}`);
  if (f.status !== 200) continue;
  const fmt = f.body.formats[0];
  const t0 = Date.now();
  const c = await post('/downloads', { mediaUrl, formatId: fmt.id, formatLabel: fmt.label, title: label.replace(/[()]/g, ''), force: true });
  check(`${label}: accepted`, c.status === 201, `${c.status} ${JSON.stringify(c.body)}`);
  if (c.status !== 201) continue;
  const id = (ids[label] = c.body.id);
  const before = vlcStarts().length;
  const p = await post(`/downloads/${id}/play`);
  const tPlay = (Date.now() - t0) / 1000;
  check(`${label}: Play started VLC while downloading (${tPlay.toFixed(1)} s after Create)`,
    p.status === 200 && p.body?.download?.state === 'Downloading', `${p.status} ${p.body?.playUrl ?? JSON.stringify(p.body)}`);
  if (p.status !== 200) continue;
  const run = await waitFor(() => vlcStarts().length > before && vlcStarts().at(-1), 'VLC start', 5000);
  if (run) {
    const r = await waitFor(() => { const v = vlcReport(run); return v.video && v.audio ? v : null; }, 'VLC decoders', 15000) ?? vlcReport(run);
    const tDecode = (Date.now() - t0) / 1000;
    const args = fs.readFileSync(`${VLCLOG}/${run.replace('.log', '.args')}`, 'utf8').trim().split('\n');
    const d = await download(id);
    check(`${label}: VLC decodes picture and sound (${tDecode.toFixed(1)} s after Create), still downloading`, r.video && r.audio && d.state === 'Downloading',
      `decoders=${r.decoders.join(',')} state=${d.state} buffered=${JSON.stringify(d.buffered)} args=${args.filter((a) => !a.startsWith('--meta')).join(' ')} ${r.errors.join(' | ')}`);
  }
}

// A jump: a second VLC opens the TS stream at 44 s; the App moves its connections there at once.
{
  const label = 'HLS TS';
  const mediaUrl = cases[1][1];
  const f = await post('/formats', { mediaUrl });
  const c = await post('/downloads', { mediaUrl, formatId: f.body.formats[0].id, title: 'Jump test', force: true });
  const id = c.body.id;
  const p = await post(`/downloads/${id}/play`); // first VLC from 0 s, as a person would
  // Jump once the first part is there and VLC is playing, as a person would.
  await waitFor(async () => (await download(id))?.buffered?.[0]?.[1] > 0, 'first part', 30000);
  const from = (await siteLog()).length;
  const tJump = Date.now();
  const jumper = spawn('sudo', ['-u', 'tester', 'cvlc', '--intf', 'dummy', '--vout', 'dummy', '--aout', 'dummy', '--start-time', '44', '--run-time', '12', '--play-and-exit', p.body.playUrl], { stdio: 'ignore' });
  children.push(jumper);
  const s011 = await waitFor(async () => (await siteLog()).slice(from).find((e) => e.path.endsWith('/ts/s011.ts') && e.t >= tJump), 's011 requested', 15000);
  check(`${label} jump to 44 s: the App asks the site for that part within 3 s`, !!s011 && s011.t - tJump < 3000, s011 ? `${s011.t - tJump} ms` : '');
  const holey = await waitFor(async () => { const d = await download(id); return d?.buffered?.length > 1 ? d.buffered : null; }, 'buffer with a hole', 10000);
  check(`${label} jump: the buffer bar shows the jumped-to part apart from the start`, !!holey, JSON.stringify(holey));
  checkFile(`${label} after the jump`, await settled(id));
}

for (const [label] of cases) if (ids[label]) checkFile(label, await settled(ids[label]));

// After a Download is Done, Play opens the finished file (moov at the start now) in VLC.
{
  const label = cases[0][0];
  const before = vlcStarts().length;
  const p = await post(`/downloads/${ids[label]}/play`);
  check(`${label}: Play when Done opens the finished file`, p.status === 200 && /\/file\//.test(p.body?.playUrl ?? ''), `${p.status} ${p.body?.playUrl}`);
  const run = await waitFor(() => vlcStarts().length > before && vlcStarts().at(-1), 'VLC start', 5000);
  if (run) { await sleep(4000); const r = vlcReport(run); check(`${label}: VLC decodes the finished file`, r.video && r.audio, r.decoders.join(',')); }
}

// ---------- Part 2: real Chrome, real Extension, the popup's "Download & watch" ----------
fs.mkdirSync(`${ROOT}/profile/Default`, { recursive: true });
fs.writeFileSync(`${ROOT}/profile/Default/Preferences`, JSON.stringify({ profile: { exit_type: 'Normal' } }));
chromeProc = spawn(CHROME, [
  `--user-data-dir=${ROOT}/profile`, '--remote-debugging-port=9335', '--no-first-run', '--no-default-browser-check', '--no-sandbox', '--headless=new',
  '--autoplay-policy=no-user-gesture-required', `--disable-extensions-except=${EXTENSION}`, `--load-extension=${EXTENSION}`, 'about:blank'], { stdio: 'ignore' });
let browser;
for (let i = 0; i < 60 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9335', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
const extId = worker.url().split('/')[2];
await worker.evaluate(async ([t, p]) => chrome.storage.local.set({ token: t, port: p }), [token, PORT]);
await sleep(1500);
check('Chrome: extension paired', (await worker.evaluate(() => chrome.storage.session.get('health'))).health === 'paired');

/** Opens the page, then the real popup told that page is the active tab, and picks its first Detected Video. */
async function popupFor(kind, label) {
  const tab = await ctx.newPage();
  await tab.goto(`${SITE}/p/${kind}`);
  const tabId = await worker.evaluate(async (u) => (await chrome.tabs.query({ url: u }))[0]?.id, `${SITE}/p/${kind}`);
  const spotted = await waitFor(async () => {
    const { tabs = {} } = await worker.evaluate(() => chrome.storage.session.get('tabs'));
    return tabs[tabId]?.videos?.find((v) => v.kind === label);
  }, `${kind} spotted`, 30000);
  check(`Chrome ${kind}: video spotted on the page`, !!spotted, spotted?.mediaUrl ?? '');
  const popup = await ctx.newPage();
  await popup.addInitScript((id) => { chrome.tabs.query = async () => [{ id }]; }, tabId);
  await popup.goto(`chrome-extension://${extId}/src/popup.html`);
  await popup.locator('#videos li').filter({ has: popup.locator('.kind', { hasText: label }) }).first().click();
  const watch = await popup.waitForSelector('form button:has-text("Download & watch")', { timeout: 120000 }).catch(() => null);
  check(`Chrome ${kind}: popup lists Formats with Download & watch`, !!watch, watch ? '' : await popup.locator('#format-panel').innerText().catch(() => ''));
  return { tab, popup, watch };
}
const panelText = (popup) => popup.locator('#format-panel').innerText().catch(() => '');

{
  const { tab, popup, watch } = await popupFor('ts', 'hls');
  if (watch) {
    const before = vlcStarts().length;
    const t0 = Date.now();
    await watch.click();
    // Part 1 already has this video: the duplicate step offers "Download anyway" and "Watch it".
    const step = await popup.waitForSelector('.note.ok, button:has-text("Download anyway")', { timeout: 20000 }).catch(() => null);
    check('Chrome ts: duplicate step offers Watch it', !!step && (await popup.locator('button:has-text("Watch it")').count()) === 1, await panelText(popup));
    await popup.click('button:has-text("Download anyway")');
    const ok = await popup.waitForSelector('.note.ok', { timeout: 45000 }).catch(() => null);
    const okText = ok ? await ok.innerText() : await panelText(popup);
    check(`Chrome ts: Download & watch says VLC is starting (${((Date.now() - t0) / 1000).toFixed(1)} s)`, /VLC is starting/.test(okText), okText);
    const run = await waitFor(() => vlcStarts().length > before && vlcStarts().at(-1), 'VLC start', 5000);
    if (run) { await sleep(8000); const r = vlcReport(run); check('Chrome ts: VLC decodes picture and sound', r.video && r.audio, r.decoders.join(',')); }
    const latest = (await (await api('/downloads')).json())[0];
    check('Chrome ts: the new Download is going while VLC plays', latest.state === 'Downloading' && latest.title.startsWith('Test clip'), `${latest.title} ${latest.state}`);
  }
  await popup.close();
  await tab.close();
}

// "Watch it" on the duplicate step plays the Download already in the list; with VLC missing, the link to copy.
{
  await send('PUT', '/settings', { vlcPath: '/nowhere/vlc' });
  // The first Download makes it a duplicate if Part 1's (from the media address) did not already.
  let { tab, popup, watch } = await popupFor('plain', 'mp4');
  if (watch) {
    await popup.click('form button[value=download]');
    const step = await popup.waitForSelector('.note.ok, button:has-text("Watch it")', { timeout: 20000 }).catch(() => null);
    if (step && !(await step.innerText()).includes('Watch it')) {
      await popup.close(); await tab.close();
      ({ tab, popup, watch } = await popupFor('plain', 'mp4'));
      await popup.click('form button[value=download]');
    }
    const watchIt = await popup.waitForSelector('button:has-text("Watch it")', { timeout: 20000 }).catch(() => null);
    check('Chrome plain: Download again offers Watch it on the one in the list', !!watchIt, await panelText(popup));
    if (watchIt) {
      await watchIt.click();
      const link = await popup.waitForSelector('input.play-link', { timeout: 45000 }).catch(() => null);
      const url = link ? await link.inputValue() : '';
      check('Chrome plain: Watch it with VLC missing shows the link to copy', /^http:\/\/127\.0\.0\.1:\d+\/play\/[0-9a-f]{32}\/\d+\/file\//.test(url), url || await panelText(popup));
      if (url) {
        const r = await fetch(url, { headers: { Range: 'bytes=0-15' } });
        check('Chrome plain: that link serves the video', r.status === 206, String(r.status));
      }
    }
  }
  await send('PUT', '/settings', { vlcPath: VLC });
  await popup.close();
  await tab.close();
}

const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
await browser.close().catch(() => {});
process.exit(failed.length ? 1 : 0);
