# 05: Download & watch in the popup

Spec: `.scratch/watch-while-downloading/spec.md`

**What to build:** A *Download & watch* button beside *Download*: Create Download, then `POST /play`; the popup says VLC is starting, or shows the link to copy when VLC is missing. Also on the "already downloaded" step (plays the existing Download).

**Blocked by:** 02

**Status:** ready-for-agent

- [ ] Button, create + play, messages
- [ ] node --test for the request flow
