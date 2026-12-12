# 02: Remux MPEG-TS and FLV results into MP4 or MKV

Spec: `.scratch/host-players/spec.md`

**What to build:** After yt-dlp reports the final file, `ts`, `m2ts`, `mts`, `flv`, `f4v` are remuxed with ffmpeg (stream copy) into `stem.mp4`, else `stem.mkv`, else kept as is. Other containers untouched.

**Blocked by:** none

**Status:** resolved

- [x] `.ts` result + real ffmpeg → Done with a playable `.mp4`, `.ts` gone (skipped without ffmpeg on PATH)
- [x] ffmpeg can't run → Done with the original `.ts`
- [x] `.mp4`, `.mkv`, `.webm`, `.m4a` results untouched
- [x] Tests via HTTP API + fake yt-dlp

## Answer

`YtDlpEngine.Remux.cs`: after yt-dlp, a `.ts`/`.m2ts`/`.mts`/`.flv`/`.f4v` result is remuxed by ffmpeg with `-c copy` (never re-encoded) to `.mp4` (`+faststart`), or `.mkv` if mp4 refuses the codecs. Written to `.part` then moved; the source is deleted only on success. If ffmpeg can't run or the move fails, the original file is kept and the Download is still Done. Cancellation propagates.

Code review fix: a pause or App stop during the remux keeps the complete original file and the Download ends Done (the pause answers 409 "ended before it could be paused"); resuming would have needed the expired media URL again.

