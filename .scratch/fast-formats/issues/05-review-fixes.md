# 05: Fixes from the code review

Spec: `.scratch/fast-formats/spec.md`

**What to build:** the eight findings of the review of 3f47107, 61784d5 and 4ae3cb9, all picked by Nicolas.

**Blocked by:** 04

**Status:** done

- [x] Unknown site: page answers while Quick Formats still reads → the cancelled quick read no longer turns the answer into a 500
- [x] Extension: a failed request (App error, timeout, offline) is held back 60 s instead of being sent again at once
- [x] Quick Formats: the player's cookies go to the master playlist's host only, not to a variant on another host
- [x] Site Verdict "media" only when yt-dlp has no extractor for the site ("No suitable extractor" / "Unsupported URL"); a private video or a timeout records nothing
- [x] One deadline of 175 s per List Formats answer, waits for a free yt-dlp included, under the Extension's 190 s: past it, "not supported: took longer than 175 s"
- [x] Turning preparing off removes the aborted entries' "getting info…" and leaves running a request a popup click waits for
- [x] Page verdict, both failing: the media URL's error is shown (as before the change)
- [x] Deleting a Download with a selector Format id (Quick Formats) finds yt-dlp's partial files named after the chosen format

## Answer

- App: `FormatLister` (cancel, `NoExtractor`, `Deadline`, error order), `QuickFormats.SameHost` for cookies, `FileNames.IsSelector`. Fake yt-dlp `HasExtractor`. `FastFormatsReviewTests` (5, each failing without its fix). 310/310.
- Extension: `prepare.js` `failed` state, `RETRY_MS`, `isHeldBack`; `background.js` `stopPreparing`, `joined`. 109/109.
- `run.mjs new` again: 33/33, same timings.
