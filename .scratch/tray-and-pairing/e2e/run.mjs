// Real-Chrome check for automatic pairing: Chrome for Testing + the real Extension (fixed id from its key) + the
// App built from source. Linux only (the Native Host manifest goes in the test profile). Nothing is typed: the
// Extension gets the token through the Native Host.
// Env: E2E_ROOT (work folder), APP_EXE (the App's built exe), CHROME (chrome binary), EXT (extension folder).
// Run under xvfb-run.
import { chromium } from 'playwright-core';
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = process.env.E2E_ROOT ?? '/tmp/pair-e2e';
const APP_EXE = process.env.APP_EXE;
const CHROME = process.env.CHROME;
const EXT = process.env.EXT ?? path.resolve(import.meta.dirname, '../../../extension');
const APPDATA = `${ROOT}/appdata`, DL = `${ROOT}/app-downloads`, PROFILE = `${ROOT}/profile`;
const HOSTS = `${PROFILE}/NativeMessagingHosts`, MANIFEST = `${HOSTS}/com.itjustwork.downloadmanager.json`;
const SETTINGS = `${APPDATA}/settings.json`, LOG = `${APPDATA}/logs/app.log`;
const BUILT_IN_ID = 'hnpnenekjhbndncnjlblfndiincggdai';
const PORT = 5194;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

fs.rmSync(ROOT, { recursive: true, force: true });
for (const d of [APPDATA, DL, `${PROFILE}/Default`]) fs.mkdirSync(d, { recursive: true });
fs.writeFileSync(SETTINGS, JSON.stringify({ DownloadFolder: DL, Port: PORT, YtDlpPath: 'yt-dlp', FfmpegPath: 'ffmpeg' }));

// The App and the Native Host Chrome starts find the same settings and profile through the environment.
const env = { ...process.env, SettingsPath: SETTINGS, ChromeHostsDir: HOSTS, Tray: 'off', LoginStart: 'off' };

const appAnswers = async () => { try { return (await fetch(`http://127.0.0.1:${PORT}/api/health`, { signal: AbortSignal.timeout(1000) })).status > 0; } catch { return false; } };
const appPids = () => { try { return execFileSync('pgrep', ['-f', `^${APP_EXE}( --StartedBy=[a-z]+)?$`]).toString().trim().split('\n').filter(Boolean); } catch { return []; } };
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(150); }
  console.log('timeout waiting for', what); return null;
}
const token = () => JSON.parse(fs.readFileSync(SETTINGS, 'utf8')).Token;
async function quitApp() {
  const r = await fetch(`http://127.0.0.1:${PORT}/api/app/quit`, { method: 'POST', headers: { 'X-Token': token() } });
  await waitFor(async () => appPids().length === 0, 'App gone', 15000);
  return r.status;
}

// 1. First start by hand: the App makes its token and registers with Chrome, our Extension's id already allowed.
const first = spawn(APP_EXE, ['--StartedBy=launcher'], { cwd: path.dirname(APP_EXE), env, stdio: 'ignore' });
await waitFor(appAnswers, 'App by hand');
const manifest0 = JSON.parse(fs.readFileSync(MANIFEST, 'utf8'));
check('1 the App allows our Extension before any pairing', JSON.stringify(manifest0.allowed_origins) === JSON.stringify([`chrome-extension://${BUILT_IN_ID}/`]), JSON.stringify(manifest0.allowed_origins));

// 2. The quit endpoint stops it (as the tray's Quit and the build script do).
check('2 the quit endpoint stops the App', (await quitApp()) === 202 && appPids().length === 0 && first.exitCode === 0, `exit ${first.exitCode}`);

// 3. Chrome with the Extension, App not running: the Extension pairs itself on install.
fs.writeFileSync(`${PROFILE}/Default/Preferences`, JSON.stringify({ profile: { exit_type: 'Normal' } }));
const chromeProc = spawn(CHROME, [`--user-data-dir=${PROFILE}`, '--remote-debugging-port=9337', '--no-first-run', '--no-default-browser-check',
  '--no-sandbox', `--disable-extensions-except=${EXT}`, `--load-extension=${EXT}`, 'about:blank'], { env, stdio: 'ignore' });
process.on('exit', () => { try { chromeProc.kill('SIGKILL'); } catch {} for (const pid of appPids()) try { process.kill(Number(pid), 'SIGKILL'); } catch {} });

let browser;
for (let i = 0; i < 50 && !browser; i++) { try { browser = await chromium.connectOverCDP('http://127.0.0.1:9337', { noDefaults: true }); } catch { await sleep(300); } }
const ctx = browser.contexts()[0];
const isExt = (w) => w.url().startsWith('chrome-extension://') && w.url().endsWith('/src/background.js');
let worker = ctx.serviceWorkers().find(isExt);
while (!worker) worker = await ctx.waitForEvent('serviceworker').then((w) => (isExt(w) ? w : null));
worker.on('console', (m) => { if (m.type() !== 'log') console.log('[worker]', m.text()); });
const extId = worker.url().split('/')[2];
check('3 the loaded Extension has the fixed id', extId === BUILT_IN_ID, extId);
const stored = () => worker.evaluate(() => chrome.storage.local.get(['token', 'port', 'pairedBy']));
const paired = await waitFor(async () => (await stored()).token === token(), 'auto pair', 15000);
const s3 = await stored();
check('3 it paired by itself: same token, port, pairedBy auto', !!paired && s3.port === PORT && s3.pairedBy === 'auto', JSON.stringify({ port: s3.port, pairedBy: s3.pairedBy }));
check('3 pairing did not start the App', appPids().length === 0);

// 4. Opening the popup starts the App (start on demand), already paired.
const health = () => worker.evaluate(() => chrome.storage.session.get('health')).then((h) => h.health);
const popup = await ctx.newPage();
await popup.goto(`chrome-extension://${extId}/src/popup.html`);
const ok = await waitFor(async () => (await health()) === 'paired', 'paired health', 45000);
check('4 the popup starts the App and Health is paired', !!ok && (await appAnswers()));
const startedBy = appPids().length ? fs.readFileSync(`/proc/${appPids()[0]}/cmdline`, 'utf8').split('\0').filter(Boolean) : [];
check('4 Chrome started it with --StartedBy=chrome', startedBy.includes('--StartedBy=chrome'), JSON.stringify(startedBy.slice(1)));
await popup.close();

// 5. A wrong token (e.g. pasted by hand): the next need for the App pairs again.
await worker.evaluate(() => chrome.storage.local.set({ token: 'wrong-token', pairedBy: 'manual' }));
await waitFor(async () => (await health()) === 'bad-token', 'bad-token', 10000);
// Same path as the popup and the side panel (a message from the worker to itself isn't delivered).
const page = await ctx.newPage();
await page.goto(`chrome-extension://${extId}/src/options.html`);
const reply = await page.evaluate(() => chrome.runtime.sendMessage({ type: 'start-app' }));
const s5 = await stored();
check('5 a refused token is replaced by pairing again', reply.health === 'paired' && reply.pair?.kind === 'paired' && s5.token === token() && s5.pairedBy === 'auto', JSON.stringify({ health: reply.health, pair: reply.pair?.kind }));

// 6. Settings page: "Pair with the App" button and its status line.
await page.reload();
await page.waitForFunction(() => /automatically/.test(document.getElementById('pairing').textContent), null, { timeout: 15000 }).catch(() => {});
await worker.evaluate(() => chrome.storage.local.remove(['token', 'pairedBy']));
await page.reload();
await page.waitForFunction(() => /Not paired/.test(document.getElementById('pairing').textContent), null, { timeout: 15000 }).catch(() => {});
await page.click('#pair');
await page.waitForFunction(() => !document.getElementById('pair').disabled, null, { timeout: 15000 }).catch(() => {});
const line = await page.locator('#pairing').innerText();
check('6 the Settings page pairs with one button', /Paired with the App \(automatically\)/.test(line) && (await stored()).token === token(), line);
await page.screenshot({ path: `${ROOT}/options.png` });

// 7. The App's page shows the token hidden, with Copy; the side panel page never gets it.
const app = await ctx.newPage();
await app.goto(`http://127.0.0.1:${PORT}/`);
await app.getByRole('button', { name: /Settings/ }).click();
const field = app.getByLabel('Pairing token');
check('7 the App page shows the token hidden', (await field.inputValue()) !== token() && /^•+$/.test(await field.inputValue()));
await app.getByRole('button', { name: 'Show' }).click();
check('7 Show reveals the same token the Extension got', (await field.inputValue()) === token());
await app.screenshot({ path: `${ROOT}/app-settings.png` });
const panelHtml = await (await fetch(`http://127.0.0.1:${PORT}/panel`)).text();
check('7 the side panel page carries no token', !panelHtml.includes(token()));

// 8. The log never has the token.
await quitApp();
const log = fs.readFileSync(LOG, 'utf8');
check('8 the log file exists and never holds the token', log.length > 0 && !log.includes(token()) && !log.includes('wrong-token'), `${log.split('\n').length} lines`);

await browser.close().catch(() => {});
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
process.exit(failed.length ? 1 : 0);
