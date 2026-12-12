// Local test site for the "already downloaded" real-Chrome check. Usage: node server.mjs <port> <dir>
// /dl/<name> redirects to a signed address that changes at every request (like a CDN), which serves the file.
import http from 'node:http';
import crypto from 'node:crypto';
import fs from 'node:fs';

const port = Number(process.argv[2] || 8790);
const dir = process.argv[3];
const MiB = 1024 * 1024;
const files = { 'report.bin': crypto.randomBytes(3 * MiB), 'notes.bin': crypto.randomBytes(200_000), 'spare.bin': crypto.randomBytes(100_000) };
for (const [n, b] of Object.entries(files)) fs.writeFileSync(`${dir}/served_${n}`, b);
const hits = {}; // name -> signed requests seen (probe and segments included)
let sig = 0;

const page = `<!doctype html><html><head><title>Already downloaded test</title></head><body>
<a id="report" href="/dl/report.bin">report</a>
<a id="notes" href="/dl/notes.bin">notes</a>
<video src="/clip.mp4" muted autoplay></video>
</body></html>`;

http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://x');
  const p = url.pathname;
  if (p === '/hits') { res.setHeader('content-type', 'application/json'); res.end(JSON.stringify(hits)); return; }
  if (p === '/') { res.setHeader('set-cookie', 'session=xyz; Path=/'); res.setHeader('content-type', 'text/html'); res.end(page); return; }
  if (p === '/clip.mp4') {
    const v = fs.readFileSync(`${dir}/clip.mp4`);
    const m = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range ?? '');
    res.setHeader('content-type', 'video/mp4');
    res.setHeader('accept-ranges', 'bytes');
    if (m) {
      const from = +m[1], to = m[2] ? Math.min(+m[2], v.length - 1) : v.length - 1;
      res.statusCode = 206;
      res.setHeader('content-range', `bytes ${from}-${to}/${v.length}`);
      res.end(v.subarray(from, to + 1));
    } else res.end(v);
    return;
  }
  if (p.startsWith('/dl/')) { // the link: a new signed address every time
    res.statusCode = 302;
    res.setHeader('location', `/cdn/${++sig}/${p.slice(4)}`);
    res.end();
    return;
  }
  const m = /^\/cdn\/\d+\/(.+)$/.exec(p);
  const body = m && files[m[1]];
  if (!body) { res.statusCode = 404; res.end(); return; }
  hits[m[1]] = (hits[m[1]] ?? 0) + 1;
  res.setHeader('content-type', 'application/octet-stream');
  res.setHeader('content-disposition', `attachment; filename="${m[1]}"`);
  res.setHeader('accept-ranges', 'bytes');
  let from = 0, to = body.length - 1;
  const r = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range ?? '');
  if (r) { from = +r[1]; to = r[2] ? Math.min(+r[2], body.length - 1) : body.length - 1; res.statusCode = 206; res.setHeader('content-range', `bytes ${from}-${to}/${body.length}`); }
  res.setHeader('content-length', to - from + 1);
  let pos = from;
  while (pos <= to && !res.destroyed) { // 1 MiB/s per connection: still Downloading during a double click
    const n = Math.min(64 * 1024, to - pos + 1);
    if (!res.write(body.subarray(pos, pos + n))) await new Promise((ok) => res.once('drain', ok));
    pos += n;
    await new Promise((ok) => setTimeout(ok, (n / MiB) * 1000));
  }
  res.end();
}).listen(port, '127.0.0.1', () => console.log('test site on', port));
