// Real-Chrome check of the Download List with 5,000 Downloads: Search, scrolling, live updates, select many,
// narrow width. Chrome for Testing + the App built from source, on Linux. No Extension needed: the page is opened
// in a tab, where the App puts the token in it.
// Env: E2E_ROOT (work folder), APP_EXE (the App's built exe), CHROME (chrome binary), WEB (built page folder).
import { chromium } from 'playwright-core';
import { spawn } from 'node:child_process';
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { DatabaseSync } from 'node:sqlite';

const ROOT = process.env.E2E_ROOT ?? '/tmp/list-e2e';
const APP_EXE = process.env.APP_EXE;
const CHROME = process.env.CHROME;
const WEB = process.env.WEB ?? path.resolve(import.meta.dirname, '../../../app/DownloadManager.App/wwwroot');
const APPDATA = `${ROOT}/appdata`, DL = `${ROOT}/app-downloads`;
const SETTINGS = `${APPDATA}/settings.json`, DB = `${APPDATA}/downloads.db`;
const PORT = 5195, FILE_PORT = 5196, COUNT = 5000;
const BASE = `http://127.0.0.1:${PORT}`;
const results = [];
const check = (name, ok, extra = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name} ${extra}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
async function waitFor(fn, what, ms = 30000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(100); }
  console.log('timeout waiting for', what); return null;
}

fs.rmSync(ROOT, { recursive: true, force: true });
for (const d of [APPDATA, DL, `${ROOT}/bin`, `${ROOT}/hosts`]) fs.mkdirSync(d, { recursive: true });
// No video in this check: stand-ins for yt-dlp and ffmpeg that only answer --version / -version.
for (const tool of ['yt-dlp', 'ffmpeg']) fs.writeFileSync(`${ROOT}/bin/${tool}`, '#!/bin/sh\necho 2026.01.01\n', { mode: 0o755 });
fs.writeFileSync(SETTINGS, JSON.stringify({ DownloadFolder: DL, Port: PORT, YtDlpPath: `${ROOT}/bin/yt-dlp`, FfmpegPath: `${ROOT}/bin/ffmpeg` }));
const env = { ...process.env, SettingsPath: SETTINGS, ChromeHostsDir: `${ROOT}/hosts`, Tray: 'off', WebPageDir: WEB, LoginStart: 'off' };
const token = () => JSON.parse(fs.readFileSync(SETTINGS, 'utf8')).Token;
const appAnswers = async () => { try { return (await fetch(`${BASE}/api/health`, { signal: AbortSignal.timeout(1000) })).status > 0; } catch { return false; } };
const api = (p, init = {}) => fetch(`${BASE}/api${p}`, { ...init, headers: { 'X-Token': token(), 'Content-Type': 'application/json', ...init.headers } });
let app;
const startApp = async () => {
  app = spawn(APP_EXE, ['--StartedBy=launcher'], { cwd: path.dirname(APP_EXE), env, stdio: 'ignore' });
  return waitFor(appAnswers, 'App', 60000);
};
const quitApp = async () => { await api('/app/quit', { method: 'POST' }); await waitFor(async () => app.exitCode !== null, 'App gone', 15000); };
process.on('exit', () => { try { app?.kill('SIGKILL'); } catch {} });

// 1. The App makes its database once; then 5,000 Downloads go straight into it, as an older App would have left them
//    (no site / search text: the App fills them at its next start).
await startApp();
await quitApp();
const db = new DatabaseSync(DB);
db.exec('BEGIN');
const insert = db.prepare(`INSERT INTO downloads (page_url, title, format_id, format_label, state, downloaded_bytes, file_path,
  created_at, output_stem, waiting_order, kind) VALUES (?, ?, '18', '360p', ?, 1000, ?, ?, ?, ?, 'Video')`);
const names = ['Concert', 'Épisode', 'Tutorial', 'Documentaire', 'Interview', 'Trailer'];
const t0 = Date.parse('2022-01-01T00:00:00Z');
for (let i = 0; i < COUNT; i++) {
  // The series is spread over the years (one episode every 150 rows), as a real one would be.
  const series = i % 150 === 75 && i / 150 < 30;
  const title = series ? `Great Show S01E${String(Math.floor(i / 150) + 1).padStart(2, '0')}` : `${names[i % names.length]} ${i}`;
  const state = i % 97 === 0 ? 'Failed' : i % 89 === 0 ? 'Paused' : 'Done';
  const stem = `${DL}/stem${i}`;
  insert.run(`https://www.site${i % 60}.com/v/${i}`, title, state, state === 'Done' ? `${stem}.mp4` : null,
    new Date(t0 + i * 3600_000).toISOString().replace('Z', '0000Z'), stem, i + 1);
}
db.exec('COMMIT');
db.close();
await startApp();
const check1 = new DatabaseSync(DB, { readOnly: true });
const unfilled = check1.prepare('SELECT COUNT(*) AS n FROM downloads WHERE search_text IS NULL OR site IS NULL').get().n;
check1.close();
check('1 the App starts on 5,000 older rows and fills their search text and site', unfilled === 0, `${unfilled} left`);
const view = await (await api('/downloads/view?q=great+show+s01')).json();
check('1 the series is found whole through the API', view.total === 30, `total ${view.total}`);

// A slow file server, for a Download that runs during the checks.
const fileServer = http.createServer(async (req, res) => {
  const size = 6 * 1024 * 1024;
  res.writeHead(200, { 'Content-Type': 'application/octet-stream', 'Content-Length': size,
    'Content-Disposition': 'attachment; filename="Live file.bin"' });
  if (req.method === 'HEAD') return res.end();
  for (let sent = 0; sent < size; sent += 256 * 1024) {
    if (!res.write(Buffer.alloc(256 * 1024))) await new Promise((r) => res.once('drain', r));
    await sleep(250);
  }
  res.end();
}).listen(FILE_PORT, '127.0.0.1');

const browser = await chromium.launch({ executablePath: CHROME, headless: true, args: ['--no-sandbox'] });
const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
page.on('pageerror', (e) => console.log('[page error]', e.message));
await page.addInitScript(() => {
  window.__longTasks = [];
  new PerformanceObserver((list) => { for (const e of list.getEntries()) window.__longTasks.push(e.duration); })
    .observe({ type: 'longtask', buffered: true });
});
const rows = () => page.locator('tbody tr').count();
const countLine = () => page.locator('.count-line').innerText().catch(() => '');

// 2. First rows quickly.
let t = Date.now();
await page.goto(`${BASE}/`);
await page.locator('tbody tr').first().waitFor({ timeout: 10000 });
const firstMs = Date.now() - t;
check('2 first rows visible within 1 s', firstMs < 1000, `${firstMs} ms, ${await rows()} rows, "${await countLine()}"`);
check('2 only one page loaded at first', (await rows()) === 50);

// 3. Search for the series: all 30 at once.
await page.locator('.search-box').fill('great show s01');
await waitFor(async () => (await countLine()).startsWith('30 match'), 'search', 5000);
check('3 "great show s01" shows the 30 episodes', (await rows()) === 30 && (await countLine()).startsWith('30 match'), `"${await countLine()}"`);
await page.reload();
await waitFor(async () => (await countLine()).startsWith('30 match'), 'search after reload', 5000);
check('3 reload keeps the search', (await page.locator('.search-box').inputValue()) === 'great show s01' && page.url().includes('q=great'), page.url());

const order = page.getByLabel('Order');
await order.selectOption('name');
await waitFor(async () => (await page.locator('tbody td.title').first().innerText()).includes('S01E01'), 'by name', 5000);
const byName = await page.locator('tbody td.title').evaluateAll((tds) => tds.map((td) => td.innerText.trim()));
check('3 Name A to Z lists the episodes in order', byName.length === 30 && byName.every((t, i) => t.endsWith(`S01E${String(i + 1).padStart(2, '0')}`)) && page.url().includes('sort=name'), `${byName[0]} … ${byName[29]}`);
await order.selectOption('newest');
await waitFor(async () => !page.url().includes('sort=name'), 'newest again', 5000);

// 3b. Search tags: Enter keeps the text as a round tag; tags combine; Backspace or the x removes one.
const box = page.locator('.search-box');
const tags = () => page.locator('.search-field .tag-text').allInnerTexts();
const matchCount = async (n) => !!(await waitFor(async () => (await countLine()).startsWith(`${n} match`), `${n} match`, 5000));
await page.locator('.count-line button', { hasText: 'Clear' }).click();
await waitFor(async () => (await countLine()).startsWith(`${COUNT} Downloads`), 'cleared', 5000);
await box.fill('great show');
await box.press('Enter');
check('3b Enter turns "great show" into a tag and empties the box',
  JSON.stringify(await tags()) === '["great show"]' && (await box.inputValue()) === '' && await matchCount(30), `"${await countLine()}"`);
await box.pressSequentially('e0');
const live = await matchCount(9);
await box.press('Enter');
check('3b a second tag narrows it: great show + e0 → 9 episodes', live && (await tags()).length === 2 && await matchCount(9), `"${await countLine()}"`);
await page.reload();
await waitFor(async () => (await tags()).length === 2, 'tags after reload', 5000);
check('3b reload keeps the tags', JSON.stringify(await tags()) === '["great show","e0"]' && await matchCount(9), page.url());
await box.focus();
await box.press('Backspace');
check('3b Backspace in the empty box removes the last tag', JSON.stringify(await tags()) === '["great show"]' && await matchCount(30));
await page.getByRole('button', { name: 'Remove great show from the search' }).click();
const allBack = await waitFor(async () => (await countLine()).startsWith(`${COUNT} Downloads`), 'all again', 5000);
check('3b the x removes the tag: the whole list again', (await tags()).length === 0 && !!allBack, `"${await countLine()}"`);
check('3b no All sites menu any more', (await page.getByLabel('Site').count()) === 0);
await box.pressSequentially('site7');
check('3b typing a site name finds its Downloads', await matchCount(84), `"${await countLine()}"`);
await box.press('Escape');
await waitFor(async () => (await countLine()).startsWith(`${COUNT} Downloads`), 'escape', 5000);
await box.fill('great show');
await box.press('Enter');
await matchCount(30);
await box.pressSequentially('xy');
await page.locator('.count-line button', { hasText: 'Clear' }).click(); // before the typing's 250 ms ran out
await sleep(800);
check('3b Clear right after typing stays cleared', (await countLine()).startsWith(`${COUNT} Downloads`) && (await tags()).length === 0, `"${await countLine()}"`);

// 4. Scroll to the end: every row once.
await waitFor(async () => (await countLine()).startsWith(`${COUNT} Downloads`), 'cleared', 5000);
await page.evaluate(() => { window.__longTasks.length = 0; });
t = Date.now();
for (let i = 0; i < 400 && (await rows()) < COUNT; i++) {
  await page.mouse.wheel(0, 4000);
  await sleep(40);
}
const scrolledMs = Date.now() - t;
const ids = await page.locator('tbody tr').evaluateAll((trs) => trs.map((tr) => tr.dataset.id));
check('4 scrolling loads every row, none twice', ids.length === COUNT && new Set(ids).size === COUNT, `${ids.length} rows, ${new Set(ids).size} distinct, ${scrolledMs} ms`);
const longest = Math.max(0, ...(await page.evaluate(() => window.__longTasks)));
check('4 no long task over 200 ms while scrolling', longest <= 200, `longest ${Math.round(longest)} ms`);

// 5. A Download added while 5,000 rows are shown: on top while it runs, then into the list, the view not jumping.
await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight / 2));
await sleep(300);
const anchor = () => page.evaluate(() => document.elementFromPoint(400, 450)?.closest('tr')?.dataset.id);
const before = await anchor();
await page.evaluate(() => { window.__longTasks.length = 0; });
const created = await (await api('/downloads/file', { method: 'POST', body: JSON.stringify({ url: `http://127.0.0.1:${FILE_PORT}/live.bin`, fileName: 'Live file.bin' }) })).json();
const firstRowIsLive = async () => (await page.locator('tbody tr').first().getAttribute('data-id')) === String(created.id);
check('5 the new Download shows on top while it runs', !!(await waitFor(firstRowIsLive, 'running row on top', 10000)), `id ${created.id}`);
await sleep(2500);
const longestLive = Math.max(0, ...(await page.evaluate(() => window.__longTasks)));
check('5 live updates with 5,000 rows shown: no long task over 200 ms', longestLive <= 200, `longest ${Math.round(longestLive)} ms`);
const done = await waitFor(async () => {
  const d = (await (await api('/downloads/view?state=Done&limit=1')).json()).items[0];
  return d?.id === created.id;
}, 'file Done', 60000);
await sleep(1500);
const rowState = await page.locator(`tr[data-id="${created.id}"] .state`).innerText().catch(() => null);
const runningNow = (await (await api('/downloads/view/running')).json()).running.length;
const shownOnce = await page.locator(`tr[data-id="${created.id}"]`).count();
// The newest Download: once Done it leaves the Running block and stays first, now as the list's newest row.
check('5 when Done it moves into the list', !!done && rowState === 'Done' && runningNow === 0 && shownOnce === 1 && (await rows()) === COUNT + 1, `state ${rowState}, ${await rows()} rows`);
check('5 the rows in view stayed put', (await anchor()) === before, `${before} → ${await anchor()}`);

// 6. Select all 30 results of the series and delete them.
await page.evaluate(() => window.scrollTo(0, 0));
await page.locator('.search-box').fill('great show s01');
await waitFor(async () => (await countLine()).startsWith('30 match'), 'search again', 5000);
await page.locator('tbody tr').first().locator('td.pick input').click();
await page.locator('.count-line button', { hasText: 'Select all 30 results' }).click();
check('6 select all results: 30 selected', (await page.locator('.selection-bar strong').innerText()) === '30 selected');
await page.locator('.selection-bar button', { hasText: 'Delete (30)' }).click();
await page.locator('.dialog button', { hasText: 'Delete' }).click();
await waitFor(async () => (await countLine()).startsWith('0 match'), 'deleted', 10000);
const left = (await (await api('/downloads/view?q=great+show+s01')).json()).total;
check('6 the 30 episodes are deleted', left === 0 && (await rows()) === 0, `"${await countLine()}"`);

// 7. The side panel's width: everything fits without sideways scrolling.
await page.locator('.count-line button', { hasText: 'Clear' }).click();
await page.setViewportSize({ width: 380, height: 800 });
await sleep(500);
await box.fill('episode');
await box.press('Enter');
await box.fill('49');
await box.press('Enter');
await sleep(500);
const fits = await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth);
const barVisible = await page.locator('.search-box').isVisible();
await page.locator('tbody tr').first().locator('td.pick input').click();
const fixedBar = await page.locator('.selection-bar').evaluate((el) => getComputedStyle(el).position);
check('7 at 380 px the page fits, search visible, selection bar at the bottom', fits && barVisible && fixedBar === 'fixed', `fits ${fits}, bar ${fixedBar}`);
await page.screenshot({ path: `${ROOT}/narrow.png` });
await page.locator('.search-field .tag button').first().click();
await page.locator('.search-field .tag button').first().click();
await page.setViewportSize({ width: 1280, height: 900 });
await page.locator('.search-box').fill('concert');
await sleep(800);
await page.screenshot({ path: `${ROOT}/wide.png` });
for (const width of [1000, 900]) {
  await page.setViewportSize({ width, height: 700 });
  await sleep(300);
  const fitsAt = await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth);
  const titleWidth = await page.locator('tbody td.title').first().evaluate((td) => td.getBoundingClientRect().width);
  check(`7 at ${width} px the page fits and titles have room`, fitsAt && titleWidth >= 150, `title ${Math.round(titleWidth)} px`);
  await page.screenshot({ path: `${ROOT}/width-${width}.png` });
}

await browser.close();
fileServer.close();
await quitApp();
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} passed`);
process.exit(failed.length ? 1 : 0);
