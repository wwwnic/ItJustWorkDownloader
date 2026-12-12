// Local test site for the real-Chrome check. Usage: node server.mjs <port>
import http from 'node:http';
import crypto from 'node:crypto';
import fs from 'node:fs';

const port = Number(process.argv[2] || 8765);
const MiB = 1024 * 1024;
const files = {
  '/ranges/big.bin': crypto.randomBytes(16 * MiB),
  '/ranges/big2.bin': crypto.randomBytes(16 * MiB),
  '/norange/plain.bin': crypto.randomBytes(3 * MiB),
  '/private/secret.bin': crypto.randomBytes(2 * MiB),
  '/picky/picky.bin': crypto.randomBytes(500_000),
  '/export/report.bin': crypto.randomBytes(200_000),
  '/off/chrome.bin': crypto.randomBytes(300_000),
  '/offline/chrome2.bin': crypto.randomBytes(300_000),
};
for (const [p, b] of Object.entries(files)) fs.writeFileSync('/home/claude/e2e/served' + p.replaceAll('/', '_'), b);
const stats = {}; // path -> { requests: [], inFlight, maxInFlight }
const st = (p) => (stats[p] ??= { requests: [], inFlight: 0, maxInFlight: 0 });

const page = `<!doctype html><html><head><title>Test downloads</title></head><body>
<h1>Downloads</h1>
<a id="big" href="/ranges/big.bin">big (ranges)</a>
<a id="big2" href="/ranges/big2.bin">big2 (ranges)</a>
<a id="plain" href="/norange/plain.bin">plain (no ranges)</a>
<a id="secret" href="/private/secret.bin">secret (cookie)</a>
<a id="picky" href="/picky/picky.bin">picky (refuses the App)</a>
<a id="off" href="/off/chrome.bin">off</a>
<a id="offline" href="/offline/chrome2.bin">offline</a>
<form method="post" action="/export/report.bin"><input type="hidden" name="q" value="1"><button id="export">export (form POST)</button></form>
<video src="/video.mp4" muted autoplay></video>
</body></html>`;

http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://x');
  const p = url.pathname;
  if (p === '/stats') { res.setHeader('content-type', 'application/json'); res.end(JSON.stringify(stats)); return; }
  if (p === '/') { res.setHeader('set-cookie', 'session=xyz; Path=/'); res.setHeader('content-type', 'text/html'); res.end(page); return; }
  if (p === '/video.mp4') {
    const v = fs.readFileSync('/home/claude/e2e/video.mp4');
    res.setHeader('content-type', 'video/mp4'); res.end(v); return;
  }
  const body = files[p];
  if (!body) { res.statusCode = 404; res.end(); return; }
  const s = st(p);
  s.requests.push({ method: req.method, range: req.headers.range ?? null, cookie: req.headers.cookie ?? null, referer: req.headers.referer ?? null, ua: req.headers['user-agent'] ?? null });
  if (p.startsWith('/private/') && !(req.headers.cookie ?? '').includes('session=xyz')) { res.statusCode = 403; res.end('no cookie'); return; }
  if (p.startsWith('/export/') && req.method !== 'POST') { res.setHeader('content-type', 'text/html'); res.end('<p>use the form</p>'); return; }
  if (p.startsWith('/picky/') && req.headers.range) { res.statusCode = 403; res.end('no ranges for you'); return; }
  const name = p.split('/').pop();
  res.setHeader('content-type', 'application/octet-stream');
  res.setHeader('content-disposition', `attachment; filename="${name}"`);
  let from = 0, to = body.length - 1, code = 200;
  const ranges = !p.startsWith('/norange/');
  if (ranges) res.setHeader('accept-ranges', 'bytes');
  const m = ranges && /^bytes=(\d+)-(\d*)$/.exec(req.headers.range ?? '');
  if (m) { from = +m[1]; to = m[2] ? Math.min(+m[2], body.length - 1) : body.length - 1; code = 206; res.setHeader('content-range', `bytes ${from}-${to}/${body.length}`); }
  res.statusCode = code;
  res.setHeader('content-length', to - from + 1);
  const isProbe = req.headers.range === 'bytes=0-0';
  if (!isProbe) { s.inFlight++; s.maxInFlight = Math.max(s.maxInFlight, s.inFlight); }
  const throttle = p.startsWith('/ranges/') ? 1 * MiB : null; // bytes/s per connection
  let pos = from;
  const done = () => { if (!isProbe) s.inFlight--; };
  res.on('close', done);
  while (pos <= to && !res.destroyed) {
    const n = Math.min(64 * 1024, to - pos + 1);
    if (!res.write(body.subarray(pos, pos + n))) await new Promise((r) => res.once('drain', r));
    pos += n;
    if (throttle) await new Promise((r) => setTimeout(r, (n / throttle) * 1000));
  }
  res.end();
}).listen(port, '127.0.0.1', () => console.log('test site on', port));
