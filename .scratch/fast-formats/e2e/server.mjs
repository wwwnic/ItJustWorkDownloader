// Video site with network delays for run.mjs and measure.sh: every request waits LATENCY ms (a far-away server),
// and a web page takes PAGE ms more to build (a heavy page, as real video sites serve).
//   node server.mjs <mediaDir> [latencyMs] [pageMs]
//   http://127.0.0.1:8781/w/{plain,ts,fm}   a page whose player plays that shape (hls.js for streams)
//   http://127.0.0.1:8781/w/host            a page with a hosting site's player in an iframe (http://localhost:8781/e/fm);
//                                           its stream answers only with that player's Referer, as hosting sites do
//   http://127.0.0.1:8781/w/many            a page with eight small videos
//   http://127.0.0.1:8781/w/yt              a page whose player streams from rr1.googlevideo.com (map that host to this
//                                           server in Chrome: --host-resolver-rules="MAP rr1.googlevideo.com 127.0.0.1:8781")
//   GET /log                                every request: { t, path, ua, referer }  (DELETE /log empties it)
// Media is the output of ../../watch-while-downloading/e2e/make-media.sh.
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';

const MEDIA = path.resolve(process.argv[2] ?? '/home/user/rig/media');
const LATENCY = Number(process.argv[3] ?? 150);
const PAGE = Number(process.argv[4] ?? 1500);
const PORT = 8781;
const require = createRequire(import.meta.url);
let hlsJs;
try { hlsJs = require.resolve('hls.js/dist/hls.min.js'); } catch { hlsJs = path.resolve('../../watch-while-downloading/e2e/node_modules/hls.js/dist/hls.min.js'); }
let log = [];
const TYPES = {
  '.m3u8': 'application/vnd.apple.mpegurl', '.ts': 'video/mp2t', '.m4s': 'video/iso.segment', '.mp4': 'video/mp4',
  '.bin': 'application/octet-stream', '.js': 'text/javascript',
};

function sendFile(req, res, file) {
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
  fs.createReadStream(file, { start, end }).pipe(res);
}

const hls = (src) => `<video muted autoplay controls width="480"></video><script src="/static/hls.min.js"></script>
<script>const h = new Hls(); h.loadSource('${src}'); h.attachMedia(document.querySelector('video'));</script>`;
const pages = {
  plain: `<video muted autoplay controls width="480" src="/m/moovend.mp4"></video>`,
  ts: hls('/m/ts/index.m3u8'),
  fm: hls('/m/fm/master.m3u8'),
  // The player lives on another host, like VOE or Filemoon in an iframe.
  host: `<iframe src="http://localhost:${PORT}/e/fm" width="520" height="320"></iframe>`,
  yt: `<video muted autoplay controls width="480" src="http://rr1.googlevideo.com/videoplayback?id=1&itag=18"></video>`,
  many: Array.from({ length: 8 }, (_, i) => `<video muted autoplay width="120" src="/m/moovend.mp4?n=${i}"></video>`).join(''),
};
const PLAYER_REFERER = `http://localhost:${PORT}/`;

const later = (ms, fn) => setTimeout(fn, ms);

http.createServer((req, res) => {
  const url = new URL(req.url, 'http://x');
  log.push({ t: Date.now(), path: url.pathname + url.search, ua: req.headers['user-agent'] ?? '', referer: req.headers.referer ?? null });
  if (url.pathname === '/log') {
    if (req.method === 'DELETE') log = [];
    res.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(log));
    return;
  }
  later(LATENCY, () => {
    if (url.pathname === '/static/hls.min.js') { sendFile(req, res, hlsJs); return; }
    const page = /^\/w\/(\w+)$/.exec(url.pathname)?.[1];
    if (page && pages[page]) {
      later(PAGE, () => {
        res.writeHead(200, { 'Content-Type': 'text/html' });
        res.end(`<!doctype html><html><head><meta charset="utf-8"><title>Clip ${page}</title></head><body><h1>Clip ${page}</h1>${pages[page]}</body></html>`);
      });
      return;
    }
    const embed = /^\/e\/(\w+)$/.exec(url.pathname)?.[1];
    if (embed === 'fm') {
      res.writeHead(200, { 'Content-Type': 'text/html' });
      res.end(`<!doctype html><html><head><meta charset="utf-8"><title>player</title></head><body>${hls('/m/fm/master.m3u8')}</body></html>`);
      return;
    }
    if (url.pathname === '/videoplayback') { sendFile(req, res, path.join(MEDIA, 'moovend.mp4')); return; }
    if (url.pathname.startsWith('/m/')) {
      // Streams played inside the hosting player answer only with a Referer from the player's site.
      if (req.headers.host?.startsWith('localhost') && !req.headers.referer?.startsWith(PLAYER_REFERER)) { res.writeHead(403).end(); return; }
      const local = path.join(MEDIA, path.normalize(decodeURIComponent(url.pathname.slice(3))));
      if (!local.startsWith(MEDIA + path.sep)) { res.writeHead(400).end(); return; }
      sendFile(req, res, local);
      return;
    }
    res.writeHead(404).end();
  });
}).listen(PORT, '127.0.0.1', () => console.log(`video site on ${PORT}: ${LATENCY} ms per request, ${PAGE} ms more per page`));
