// Local stand-in for a "hosting site": a blog page embeds a cross-origin iframe player, whose media server (CDN)
// refuses any request without the player's Referer, like VOE / Streamtape / Filemoon do.
//   node server.mjs <mediaDir>
//   BLOG   http://127.0.0.1:8770/post/{hls,dash,mp4}   (sets a cookie for 127.0.0.1, which the CDN shares)
//   PLAYER http://localhost:8771/e/{hls,dash,mp4}      (hls.js / dash.js / <video> behind a redirect)
//   CDN    http://127.0.0.1:8772/...                   (403 without Referer http://localhost:8771/...)
//   GET http://127.0.0.1:8772/log → every CDN request seen (path, referer, origin, ua, cookie, status)
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const MEDIA = path.resolve(process.argv[2] ?? '/home/claude/e2e-hp/media');
const HERE = path.dirname(fileURLToPath(import.meta.url));
const PLAYER_ORIGIN = 'http://localhost:8771';
const CDN = 'http://127.0.0.1:8772';
const log = [];

const TYPES = {
  '.m3u8': 'application/vnd.apple.mpegurl', '.ts': 'video/mp2t', '.mpd': 'application/dash+xml',
  '.m4s': 'video/iso.segment', '.mp4': 'video/mp4', '.js': 'text/javascript',
};

function sendFile(req, res, file, extra = {}) {
  if (!fs.existsSync(file)) { res.writeHead(404, extra).end(); return 404; }
  const size = fs.statSync(file).size;
  const type = TYPES[path.extname(file)] ?? 'application/octet-stream';
  const m = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range ?? '');
  if (m) {
    const start = Number(m[1]);
    const end = m[2] ? Math.min(Number(m[2]), size - 1) : size - 1;
    res.writeHead(206, { ...extra, 'Content-Type': type, 'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${size}`, 'Content-Length': end - start + 1 });
    fs.createReadStream(file, { start, end }).pipe(res);
    return 206;
  }
  res.writeHead(200, { ...extra, 'Content-Type': type, 'Accept-Ranges': 'bytes', 'Content-Length': size });
  fs.createReadStream(file).pipe(res);
  return 200;
}

const page = (body) => `<!doctype html><html><head><meta charset="utf-8"><title>${body.title}</title></head><body>${body.html}</body></html>`;

// ---- blog (top page) ----
http.createServer((req, res) => {
  const kind = /^\/post\/(hls|dash|mp4)$/.exec(req.url)?.[1];
  if (!kind) { res.writeHead(404).end(); return; }
  res.writeHead(200, { 'Content-Type': 'text/html', 'Set-Cookie': 'cdnsess=blog123; Path=/' });
  res.end(page({
    title: `Blog post with a ${kind} player`,
    html: `<h1>Post</h1><iframe id="player" src="${PLAYER_ORIGIN}/e/${kind}" width="660" height="400" allow="autoplay"></iframe>`,
  }));
}).listen(8770, '127.0.0.1');

// ---- player (iframe) ----
const players = {
  hls: `<video id="v" muted autoplay controls width="640"></video><script src="/static/hls.min.js"></script>
<script>const h = new Hls(); h.loadSource('${CDN}/hls/index.m3u8'); h.attachMedia(document.getElementById('v'));
h.on(Hls.Events.MANIFEST_PARSED, () => document.getElementById('v').play());</script>`,
  dash: `<video id="v" muted autoplay controls width="640"></video><script src="/static/dash.all.min.js"></script>
<script>dashjs.MediaPlayer().create().initialize(document.getElementById('v'), '${CDN}/dash/manifest.mpd', true);</script>`,
  mp4: `<video id="v" muted autoplay controls width="640" src="${CDN}/get_video?id=42&token=abc"></video>`,
};
const statics = {
  '/static/hls.min.js': path.join(HERE, 'node_modules/hls.js/dist/hls.min.js'),
  '/static/dash.all.min.js': path.join(HERE, 'node_modules/dashjs/dist/modern/umd/dash.all.min.js'),
};
http.createServer((req, res) => {
  if (statics[req.url]) { sendFile(req, res, statics[req.url]); return; }
  const kind = /^\/e\/(hls|dash|mp4)$/.exec(req.url)?.[1];
  if (!kind) { res.writeHead(404).end(); return; }
  res.writeHead(200, { 'Content-Type': 'text/html' });
  res.end(page({ title: `Player ${kind}`, html: players[kind] }));
}).listen(8771, '127.0.0.1');

// ---- CDN ----
http.createServer((req, res) => {
  const url = new URL(req.url, CDN);
  if (url.pathname === '/log') { res.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(log)); return; }
  const entry = {
    path: url.pathname, referer: req.headers.referer ?? null, origin: req.headers.origin ?? null,
    ua: req.headers['user-agent'] ?? null, cookie: req.headers.cookie ?? null, status: 0,
    browser: 'sec-fetch-site' in req.headers, // Chrome's own requests; yt-dlp sends Sec-Fetch-Mode only
  };
  log.push(entry);
  const cors = { 'Access-Control-Allow-Origin': PLAYER_ORIGIN, 'Access-Control-Allow-Headers': 'Range' };
  if (req.method === 'OPTIONS') { entry.status = 204; res.writeHead(204, cors).end(); return; }
  if (!(entry.referer ?? '').startsWith(PLAYER_ORIGIN + '/')) { entry.status = 403; res.writeHead(403, cors).end('Forbidden'); return; }
  if (url.pathname === '/get_video') { // Streamtape-like: token link redirects to the real file
    entry.status = 302;
    res.writeHead(302, { ...cors, Location: `${CDN}/cdn/video.mp4?expires=9999999999&ip=127.0.0.1` }).end();
    return;
  }
  const local = url.pathname === '/cdn/video.mp4' ? path.join(MEDIA, 'video.mp4') : path.join(MEDIA, path.normalize(url.pathname));
  if (!local.startsWith(MEDIA)) { entry.status = 400; res.writeHead(400).end(); return; }
  entry.status = sendFile(req, res, local, cors);
}).listen(8772, '127.0.0.1');

console.log('host-players test site up (8770 blog, 8771 player, 8772 cdn)');
