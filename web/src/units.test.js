import { test } from 'node:test'
import assert from 'node:assert/strict'
import { playbackTime, size, sourceDomain, summarySpeed, timeLeft } from './units.js'

test('source domain shows the watch site for videos and the download host for files', () => {
  const urls = { watchPageUrl: 'https://www.example.org/watch?v=1', pageUrl: 'https://player.example.org/embed',
    mediaUrl: 'https://cdn.example.org:8080/file.zip?token=private' }
  assert.equal(sourceDomain(urls), 'example.org')
  assert.equal(sourceDomain({ ...urls, kind: 'File' }), 'cdn.example.org')
  assert.equal(sourceDomain({ ...urls, watchPageUrl: 'invalid' }), 'player.example.org')
  assert.equal(sourceDomain({ mediaUrl: 'file:///tmp/file' }), '')
  assert.equal(sourceDomain({}), '')
})

test('summary speed distinguishes loading, idle, unknown, zero, partial and complete reports', () => {
  const active = { counts: { Downloading: 2 }, bytesPerSecond: 0, reporting: 0 }
  assert.equal(summarySpeed(null), '…')
  assert.equal(summarySpeed({ ...active, counts: { Downloading: 0 } }), '0 B/s')
  assert.equal(summarySpeed(active), '—')
  assert.equal(summarySpeed({ ...active, reporting: 2 }), '0 B/s')
  assert.equal(summarySpeed({ ...active, reporting: 1, bytesPerSecond: 1024 }), '1.0 KB/s (partial)')
  assert.equal(summarySpeed({ ...active, reporting: 2, bytesPerSecond: 12.4 * 1024 ** 2 }), '12.4 MB/s')
})

const transfer = { state: 'Downloading', downloadedBytes: 740, totalBytes: 1000, speedBytesPerSecond: 10 }

test('size shows transferred bytes, known totals and a single final size', () => {
  assert.equal(size(transfer), '740 B / 1000 B')
  assert.equal(size({ ...transfer, totalBytes: null }), '740 B')
  assert.equal(size({ ...transfer, downloadedBytes: 0 }), '0 B / 1000 B')
  assert.equal(size({ ...transfer, state: 'Done', downloadedBytes: 1000 }), '1000 B')
  assert.equal(size({}), '')
})

test('ETA rounds remaining transfer time to seconds or minutes', () => {
  assert.equal(timeLeft(transfer), '~26s left')
  assert.equal(timeLeft({ ...transfer, downloadedBytes: 999 }), '~1s left')
  assert.equal(timeLeft({ ...transfer, downloadedBytes: 400 }), '~1m left')
  assert.equal(timeLeft({ ...transfer, downloadedBytes: 0 }), '~2m left')
})

test('ETA is hidden outside Downloading or when remaining time cannot be estimated', () => {
  for (const state of ['Paused', 'Done', 'Waiting', 'Failed'])
    assert.equal(timeLeft({ ...transfer, state }), '')
  for (const change of [{ speedBytesPerSecond: 0 }, { speedBytesPerSecond: null }, { totalBytes: null },
    { downloadedBytes: null }, { downloadedBytes: 1000 }, { downloadedBytes: 1001 }])
    assert.equal(timeLeft({ ...transfer, ...change }), '')
})

test('playback timestamps include hours on long videos', () => {
  assert.equal(playbackTime(8), '0:08')
  assert.equal(playbackTime(1448), '24:08')
  assert.equal(playbackTime(3601), '1:00:01')
})
