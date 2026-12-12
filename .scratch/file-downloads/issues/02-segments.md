# 02: Segments over several connections

Spec: `.scratch/file-downloads/spec.md`

**What to build:** When the probe shows range support and a size, a File Download is split into up to 8 Segments (each at least 1 MiB) fetched at once, each written at its own offset in a preallocated partial file. Servers without ranges, or with unknown size, keep using one connection. Progress and speed add up across Segments.

**Blocked by:** 01

**Status:** resolved

- [x] Range support + size → min(8, ceil(size / 1 MiB)) Segments; the test server sees that many range requests at once
- [x] Final file byte-identical; partial file renamed only when every Segment is complete
- [x] A response that isn't the asked range → Failed with a clear message
- [x] No range support or unknown size → one connection
- [x] Format label "N connections"; progress percent, bytes and speed correct while running
- [x] Tests via HTTP API + local file server

## Answer

`FileEngine.DownloadAsync` probes again, then: range support + size > 0 → `RunSegmentedAsync`, else one connection. Plan: min(8, ceil(size / 1 MiB)) equal Segments (last takes the remainder). Partial file opened once (`File.OpenHandle`), preallocated with `RandomAccess.SetLength`, each Segment writes with `RandomAccess.WriteAsync` at its offset. A non-206 or a Content-Range starting elsewhere → Failed "The server did not send the part of the file that was asked for". The first real failure cancels the other Segments. Reads time out after 30 s of silence.

Segment progress (`*.part.ctrl`, JSON, written via a .tmp + move) is already written here; resume behaviour is ticket 03.

Tests: `app/DownloadManager.Tests/SegmentTests.cs` (connections at once, no gap/overlap between ranges, Segment counts by size, no ranges → 1, lying server).
