// Test site for dark-theme: a page with one video (popup rows, the on-page button) and files for the download list.
// Usage: node site.mjs <port> <root>. <root>/media/clip.mp4; /slow/<name>.bin: 40 MB sent slowly (stays Downloading).
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';

const [PORT, ROOT] = [Number(process.argv[2]), process.argv[3]];
const SLOW_SIZE = 40 * 1024 * 1024;

function range(req, size) {
  const m = /bytes=(\d+)-(\d*)/.exec(req.headers.range ?? '');
  if (!m) return null;
  const a = Number(m[1]), b = m[2] ? Math.min(Number(m[2]), size - 1) : size - 1;
  return [a, b];
}

http.createServer((req, res) => {
  const url = new URL(req.url, `http://127.0.0.1:${PORT}`);
  if (url.pathname === '/page') {
    res.writeHead(200, { 'Content-Type': 'text/html' });
    return res.end(`<!doctype html><title>A video page</title><body style="font:16px system-ui;margin:20px">
<h1>A video page</h1><video id="v" muted loop autoplay playsinline src="/media/clip.mp4" style="width:480px;height:270px;background:#000"></video>
<p>Some text under the video.</p></body>`);
  }
  if (url.pathname.startsWith('/media/')) {
    const file = path.join(ROOT, 'media', path.basename(url.pathname));
    if (!fs.existsSync(file)) { res.writeHead(404); return res.end(); }
    const size = fs.statSync(file).size;
    const r = range(req, size);
    const headers = { 'Content-Type': 'video/mp4', 'Accept-Ranges': 'bytes' };
    if (r) {
      res.writeHead(206, { ...headers, 'Content-Range': `bytes ${r[0]}-${r[1]}/${size}`, 'Content-Length': r[1] - r[0] + 1 });
      return req.method === 'HEAD' ? res.end() : fs.createReadStream(file, { start: r[0], end: r[1] }).pipe(res);
    }
    res.writeHead(200, { ...headers, 'Content-Length': size });
    return req.method === 'HEAD' ? res.end() : fs.createReadStream(file).pipe(res);
  }
  if (url.pathname.startsWith('/slow/')) {
    const r = range(req, SLOW_SIZE) ?? [0, SLOW_SIZE - 1];
    const headers = { 'Content-Type': 'application/octet-stream', 'Accept-Ranges': 'bytes', 'Content-Length': r[1] - r[0] + 1 };
    if (req.headers.range) res.writeHead(206, { ...headers, 'Content-Range': `bytes ${r[0]}-${r[1]}/${SLOW_SIZE}` });
    else res.writeHead(200, headers);
    if (req.method === 'HEAD') return res.end();
    let left = r[1] - r[0] + 1;
    const timer = setInterval(() => {
      const n = Math.min(left, 16 * 1024);
      left -= n;
      if (!res.write(Buffer.alloc(n)) && false) return;
      if (left <= 0) { clearInterval(timer); res.end(); }
    }, 250);
    res.on('close', () => clearInterval(timer));
    return;
  }
  res.writeHead(404); res.end();
}).listen(PORT, '127.0.0.1');
