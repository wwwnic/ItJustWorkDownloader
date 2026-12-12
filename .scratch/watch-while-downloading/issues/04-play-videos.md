# 04: Watch videos while they download

Spec: `.scratch/watch-while-downloading/spec.md`

**What to build:** Local HLS for Stream Downloads: master playlist with the audio Track as a rendition, VOD media playlists, Fragments served from disk (waiting and moving the Play Position for missing ones). Plain-file Tracks served by range; two plain Tracks → VLC with `--input-slave`. `.parts` kept while a player uses it, deleted a minute after the last request and at App start for Done Downloads.

**Blocked by:** 02, 03

**Status:** done

- [x] HLS (TS, fMP4, separate audio) plays in VLC while downloading, sound from the start
- [x] A jump moves the Fragment connections
- [x] Finished Downloads keep playing through the end; `.parts` cleaned up
