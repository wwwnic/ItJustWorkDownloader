import { test } from 'node:test';
import assert from 'node:assert/strict';
import { detectedVideoKind } from './detection.js';

test('direct .mp4 file is a Detected Video', () => {
  assert.equal(detectedVideoKind({ url: 'https://cdn.example.com/clips/Cat.MP4?sig=1' }), 'mp4');
});

test('HLS stream is detected by content type even without .m3u8 in the path', () => {
  assert.equal(
    detectedVideoKind({ url: 'https://live.example.com/stream?id=7', contentType: 'application/vnd.apple.mpegurl; charset=utf-8' }),
    'hls',
  );
  assert.equal(detectedVideoKind({ url: 'https://live.example.com/s', contentType: 'application/x-mpegURL' }), 'hls');
});

test('any video/* response is detected', () => {
  assert.equal(detectedVideoKind({ url: 'https://example.com/get?f=9', contentType: 'video/quicktime' }), 'video');
  assert.equal(detectedVideoKind({ url: 'https://example.com/get?f=9', contentType: 'video/webm' }), 'webm');
});

test('ordinary page resources are not Detected Videos', () => {
  assert.equal(detectedVideoKind({ url: 'https://example.com/app.js', contentType: 'text/javascript' }), null);
  assert.equal(detectedVideoKind({ url: 'https://example.com/movie.mp4.html', contentType: 'text/html' }), null);
});

test('stream segments are not Detected Videos', () => {
  assert.equal(detectedVideoKind({ url: 'https://cdn.example.com/seg_001.ts', contentType: 'video/mp2t' }), null);
  assert.equal(detectedVideoKind({ url: 'https://cdn.example.com/chunk-5.m4s', contentType: 'video/iso.segment' }), null);
  assert.equal(detectedVideoKind({ url: 'https://cdn.example.com/chunk-5.m4s', contentType: 'video/mp4' }), null);
});

test('YouTube googlevideo chunks are ignored (page URL covers YouTube)', () => {
  assert.equal(
    detectedVideoKind({ url: 'https://rr3---sn-abc.googlevideo.com/videoplayback?itag=22&range=0-1000', contentType: 'video/mp4' }),
    null,
  );
});

test('non-http URLs are ignored', () => {
  assert.equal(detectedVideoKind({ url: 'blob:https://example.com/1234', contentType: 'video/mp4' }), null);
  assert.equal(detectedVideoKind({ url: 'data:video/mp4;base64,AAAA' }), null);
});

test('other video files are detected by name, even sent as a generic file', () => {
  for (const ext of ['mkv', 'mov', 'avi', 'flv', 'wmv', 'mpg', '3gp', 'ogv', 'm2ts'])
    assert.equal(detectedVideoKind({ url: `https://h.example/a.${ext}?t=1`, contentType: 'application/octet-stream' }), ext);
  assert.equal(detectedVideoKind({ url: 'https://h.example/a.MPEG' }), 'mpg');
  assert.equal(detectedVideoKind({ url: 'https://h.example/a.m2ts', contentType: 'video/mp2t' }), 'm2ts');
  assert.equal(detectedVideoKind({ url: 'https://h.example/a.mkv', contentType: 'text/html; charset=utf-8' }), null);
});

test('a generic file without a name in its URL is detected by its Content-Disposition', () => {
  const kind = (disposition, contentType = 'application/octet-stream') =>
    detectedVideoKind({ url: 'https://h.example/get/12', contentType, disposition });
  assert.equal(kind('attachment; filename="My film; part 1.mkv"'), 'mkv');
  assert.equal(kind('attachment; filename=film.mp4; size=12'), 'mp4');
  assert.equal(kind("attachment; filename*=UTF-8''film%20%C3%A9.mp4"), 'mp4');
  assert.equal(kind('attachment; filename="setup.exe"'), null);
  assert.equal(kind(undefined), null);
  assert.equal(kind('inline; filename="film.mp4"', 'application/json'), null);
});

test('DASH manifests are detected by extension and by content type', () => {
  assert.equal(detectedVideoKind({ url: 'https://cdn.example.com/v/manifest.mpd?token=1' }), 'dash');
  assert.equal(detectedVideoKind({ url: 'https://cdn.example.com/v/play', contentType: 'application/dash+xml' }), 'dash');
});
