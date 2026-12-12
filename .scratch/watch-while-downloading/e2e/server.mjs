// Slow local video site for run.mjs. Every response is paced to RATE bytes/s per connection, so a 60 s clip takes
// longer to download than to start watching, and ranges are honoured (the App's connections each ask a part).
//   node server.mjs <mediaDir> [rateBytesPerSecond]
//   http://127.0.0.1:8780/p/{plain,ts,fm,enc,dash}   a page with a player for each shape
//   http://127.0.0.1:8780/m/...                      the media (paced)
//   GET /log                                         every media request: { t, path, range }
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const MEDIA = path.resolve(process.argv[2] ?? '/home/claude/e2e-ww/media');
const RATE = Number(process.argv[3] ?? 100_000);
const HERE = path.dirname(fileURLToPath(import.meta.url));
const log = [];
const TYPES = {
  '.m3u8': 'application/vnd.apple.mpegurl', '.ts': 'video/mp2t', '.mpd': 'application/dash+xml',
  '.m4s': 'video/iso.segment', '.mp4': 'video/mp4', '.js': 'text/javascript', '.bin': 'application/octet-stream',
};

function paced(res, file, start, end) {
  const chunk = 16 * 1024;
  const fd = fs.openSync(file, 'r');
  let pos = start;
  const began = Date.now();
  const tick = () => {
    if (res.destroyed || pos > end) { fs.closeSync(fd); if (!res.destroyed) res.end(); return; }
    const n = Math.min(chunk, end - pos + 1);
    const buf = Buffer.alloc(n);
    fs.readSync(fd, buf, 0, n, pos);
    pos += n;
    res.write(buf);
    const due = began + ((pos - start) / RATE) * 1000;
    setTimeout(tick, Math.max(0, due - Date.now()));
  };
  res.on('close', () => { pos = end + 1; });
  tick();
}

function sendFile(req, res, file, pace) {
  if (!fs.existsSync(file) || !fs.statSync(file).isFile()) { res.writeHead(404).end(); return; }
  const size = fs.statSync(file).size;
  const type = TYPES[path.extname(file)] ?? 'application/octet-stream';
  const m = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range ?? '');
  let start = 0, end = size - 1;
  if (m) {
    start = Number(m[1]);
    end = m[2] ? Math.min(Number(m[2]), size - 1) : size - 1;
    res.writeHead(206, { 'Content-Type': type, 'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${size}`, 'Content-Length': end - start + 1 });
  } else res.writeHead(200, { 'Content-Type': type, 'Accept-Ranges': 'bytes', 'Content-Length': size });
  if (req.method === 'HEAD') { res.end(); return; }
  if (pace && !/\.(m3u8|mpd|bin)$/.test(file)) paced(res, file, start, end);
  else fs.createReadStream(file, { start, end }).pipe(res);
}

const hls = (src) => `<video id="v" muted autoplay controls width="640"></video><script src="/static/hls.min.js"></script>
<script>const h = new Hls(); h.loadSource('${src}'); h.attachMedia(document.getElementById('v'));</script>`;
const players = {
  plain: `<video muted autoplay controls width="640" src="/m/moovend.mp4"></video>`,
  ts: hls('/m/ts/index.m3u8'),
  fm: hls('/m/fm/master.m3u8'),
  enc: hls('/m/enc/index.m3u8'),
  dash: `<video muted controls width="640"></video><script>fetch('/m/dash/manifest.mpd')</script>`,
};

http.createServer((req, res) => {
  const url = new URL(req.url, 'http://127.0.0.1');
  if (url.pathname === '/log') { res.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(log)); return; }
  if (url.pathname === '/static/hls.min.js') { sendFile(req, res, path.join(HERE, 'node_modules/hls.js/dist/hls.min.js'), false); return; }
  const kind = /^\/p\/(\w+)$/.exec(url.pathname)?.[1];
  if (kind && players[kind]) {
    res.writeHead(200, { 'Content-Type': 'text/html' });
    res.end(`<!doctype html><html><head><meta charset="utf-8"><title>Test clip (${kind})</title></head><body><h1>Test clip</h1>${players[kind]}</body></html>`);
    return;
  }
  if (url.pathname.startsWith('/m/')) {
    const local = path.join(MEDIA, path.normalize(decodeURIComponent(url.pathname.slice(3))));
    if (!local.startsWith(MEDIA + path.sep)) { res.writeHead(400).end(); return; }
    log.push({ t: Date.now(), path: url.pathname, range: req.headers.range ?? null, ua: req.headers['user-agent'] ?? '' });
    sendFile(req, res, local, true);
    return;
  }
  res.writeHead(404).end();
}).listen(8780, '127.0.0.1', () => console.log(`slow video site on 8780 (${RATE} B/s per connection)`));
