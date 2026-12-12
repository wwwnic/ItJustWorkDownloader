# 02: Segments over several connections

Spec: `.scratch/file-downloads/spec.md`

**What to build:** When the probe shows range support and a size, a File Download is split into up to 8 Segments (each at least 1 MiB) fetched at once, each written at its own offset in a preallocated partial file. Servers without ranges, or with unknown size, keep using one connection. Progress and speed add up across Segments.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Range support + size → min(8, ceil(size / 1 MiB)) Segments; the test server sees that many range requests at once
- [ ] Final file byte-identical; partial file renamed only when every Segment is complete
- [ ] A response that isn't the asked range → Failed with a clear message
- [ ] No range support or unknown size → one connection
- [ ] Format label "N connections"; progress percent, bytes and speed correct while running
- [ ] Tests via HTTP API + local file server
