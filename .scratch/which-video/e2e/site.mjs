// Test site for which-video: a feed with 20 videos, like a Facebook page. Two ports: the feed (A) and another site
// (B) for an iframe player and a cross-site video without CORS. Usage: node site.mjs <portA> <portB> <root>
// <root>/media holds plainN.mp4 (plain files), fragN.mp4 (fragmented, for Media Source players), list19.m3u8 +
// seg19.m4s (an HLS-style player), blob20.bin (a file the Extension doesn't list), posterN.jpg.
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';

const [A, B, ROOT] = [Number(process.argv[2]), Number(process.argv[3]), process.argv[4]];
const TYPES = { '.mp4': 'video/mp4', '.m3u8': 'application/vnd.apple.mpegurl', '.m4s': 'video/iso.segment', '.jpg': 'image/jpeg', '.bin': 'application/octet-stream' };
const lengths = JSON.parse(fs.readFileSync(path.join(ROOT, 'lengths.json'), 'utf8'));

// A Media Source player that, like Facebook's, fetches the first half of its file when it is set up and the rest in
// pieces while it plays. data-file, data-size, data-length; data-playlist: an HLS-style playlist fetched first.
const PLAYER_JS = `
async function setUp(video) {
  const { file, size, length, playlist } = video.dataset;
  const ms = new MediaSource();
  video.src = URL.createObjectURL(ms);
  await new Promise((r) => ms.addEventListener('sourceopen', r, { once: true }));
  if (playlist) await (await fetch(playlist)).text();
  ms.duration = Number(length);
  const sb = ms.addSourceBuffer('video/mp4; codecs="avc1.42E01E"');
  const append = (buf) => new Promise((r) => { sb.addEventListener('updateend', r, { once: true }); sb.appendBuffer(buf); });
  const part = async (a, b) => append(await (await fetch(file, { headers: { Range: 'bytes=' + a + '-' + b } })).arrayBuffer());
  const total = Number(size), half = Math.floor(total / 2);
  await part(0, half - 1);
  video.dataset.ready = '1';
  let rest = false;
  video.addEventListener('playing', async () => {
    if (rest) return;
    rest = true;
    const step = Math.ceil((total - half) / 3);
    for (let a = half; a < total; a += step) {
      await new Promise((r) => setTimeout(r, 1200));
      await part(a, Math.min(total, a + step) - 1);
    }
    ms.endOfStream();
  });
}
`;

const size = (name) => fs.statSync(path.join(ROOT, 'media', name)).size;
const mse = (n, extra = '', file = `/media/frag${n}.mp4`) =>
  `<video id="v${n}" class="mse" muted data-file="${file}" data-size="${size(path.basename(file))}" data-length="${lengths[n]}" ${extra}></video>`;

function feed() {
  const items = [];
  for (let n = 1; n <= 8; n++) items.push(`<video id="v${n}" muted preload="auto" src="/media/plain${n}.mp4"></video>`);
  for (let n = 9; n <= 15; n++) items.push(mse(n));
  items.push(`<iframe id="f16" src="http://127.0.0.1:${B}/frame?n=16&kind=mse"></iframe>`);
  items.push(`<iframe id="f17" src="http://127.0.0.1:${B}/frame?n=17&kind=plain"></iframe>`);
  items.push(`<video id="v18" muted preload="auto" src="http://127.0.0.1:${B}/media/plain18.mp4" poster="http://127.0.0.1:${B}/media/poster18.jpg"></video>`);
  items.push(mse(19, `data-playlist="/media/list19.m3u8" data-later="1"`, '/media/seg19.m4s'));
  items.push(mse(20, 'data-later="1"', '/media/blob20.bin'));
  return `<!doctype html><title>Video feed</title><style>video,iframe{width:160px;height:90px;border:0;display:inline-block}</style>
<h1>Video feed</h1>${items.join('\n')}
<script>${PLAYER_JS}
for (const v of document.querySelectorAll('video.mse:not([data-later])')) setUp(v);
window.setUpLater = (id) => setUp(document.getElementById(id));
</script>`;
}

function frame(n, kind) {
  const video = kind === 'mse' ? mse(n) : `<video id="v${n}" muted preload="auto" src="/media/plain${n}.mp4"></video>`;
  return `<!doctype html><title>Embedded player ${n}</title><style>body{margin:0}video{width:160px;height:90px}</style>${video}
<script>${PLAYER_JS} for (const v of document.querySelectorAll('video.mse')) setUp(v);</script>`;
}

// A feed shaped like Facebook's: each post (role=article) has its author's link, a timestamp link to the post with
// tracking parameters, and a Media Source video under an overlay that takes the pointer. Click counter: window.pageClicks.
function fbFeed() {
  const post = (n, links, video) => `<div role="article" data-n="${n}"><div class="head">${links.map(([href, text]) => `<a href="${href}">${text}</a>`).join(' · ')}</div>
<div class="box"><div><div>${video}</div></div><div class="overlay"></div></div></div>`;
  const posts = [
    post(1, [['/someone?__tn__=%2CP-R', 'Someone'], ['/someone/posts/pfbid0abc?__cft__[0]=AZx&__tn__=%2CO%2CP-R', '2 h']], mse(9, '', '/media/frag9.mp4').replace('id="v9"', 'id="fb1"')),
    post(2, [['/someone', 'Someone'], ['/reel/123456/?s=ifu&__tn__=R', 'Reel']], mse(10, '', '/media/frag10.mp4').replace('id="v10"', 'id="fb2"')),
    post(3, [['/page', 'A page'], ['/page/posts/p2', '1 d'], ['/page/videos/987/', 'Watch']], mse(11, '', '/media/frag11.mp4').replace('id="v11"', 'id="fb3"')),
    post(4, [], '<video id="fb4" muted preload="auto" src="/media/plain6.mp4"></video>'),
  ];
  return `<!doctype html><title>Facebook-like feed</title><style>video{width:320px;height:180px;display:block}
.box{position:relative;width:320px;height:180px}.overlay{position:absolute;inset:0;background:transparent}
[role=article]{margin:12px 0;padding:8px;border:1px solid #ddd;width:340px}</style>
<div role="feed">${posts.join('\n')}</div>
<script>${PLAYER_JS}
for (const v of document.querySelectorAll('video.mse')) setUp(v);
window.pageClicks = 0;
document.addEventListener('click', () => window.pageClicks++);
</script>`;
}

/** A post's own page, as yt-dlp would read it: its title and its video. */
const fbPost = (title, file) => `<!doctype html><html><head><title>${title}</title><meta property="og:title" content="${title}"></head>
<body><video src="/media/${file}" controls></video></body></html>`;
const FB_POSTS = { '/someone/posts/pfbid0abc': ['Post one', 'plain3.mp4'], '/reel/123456/': ['Reel two', 'plain4.mp4'], '/page/videos/987/': ['Video three', 'plain5.mp4'] };

function serveFile(req, res, file) {
  if (!fs.existsSync(file)) { res.writeHead(404).end(); return; }
  const total = fs.statSync(file).size;
  const type = TYPES[path.extname(file)] ?? 'application/octet-stream';
  const m = /bytes=(\d+)-(\d*)/.exec(req.headers.range ?? '');
  if (m) {
    const start = Number(m[1]), end = m[2] ? Math.min(Number(m[2]), total - 1) : total - 1;
    res.writeHead(206, { 'Content-Type': type, 'Content-Length': end - start + 1, 'Content-Range': `bytes ${start}-${end}/${total}`, 'Accept-Ranges': 'bytes' });
    fs.createReadStream(file, { start, end }).pipe(res);
  } else {
    res.writeHead(200, { 'Content-Type': type, 'Content-Length': total, 'Accept-Ranges': 'bytes' });
    fs.createReadStream(file).pipe(res);
  }
}

for (const port of [A, B]) {
  http.createServer((req, res) => {
    const u = new URL(req.url, `http://127.0.0.1:${port}`);
    if (u.pathname === '/feed' && port === A) return res.writeHead(200, { 'Content-Type': 'text/html' }).end(feed());
    if (u.pathname === '/frame' && port === B) return res.writeHead(200, { 'Content-Type': 'text/html' }).end(frame(Number(u.searchParams.get('n')), u.searchParams.get('kind')));
    if (u.pathname === '/fb' && port === A) return res.writeHead(200, { 'Content-Type': 'text/html' }).end(fbFeed());
    if (FB_POSTS[u.pathname] && port === A) return res.writeHead(200, { 'Content-Type': 'text/html' }).end(fbPost(...FB_POSTS[u.pathname]));
    if (u.pathname.startsWith('/media/')) return serveFile(req, res, path.join(ROOT, 'media', path.basename(u.pathname)));
    res.writeHead(404).end();
  }).listen(port, '127.0.0.1');
}
console.log(`which-video site on ${A} and ${B}`);
