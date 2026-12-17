# Spec: Preparing batches and retrying interrupted Downloads

Status: needs-triage

## Problem Statement

I paste 30 video links into **Add URLs** and allow three Downloads at once. I want to see all 30 straight away, have the first start as soon as it is ready and keep the three slots busy. I don't want the App checking 30 videos at once or letting one slow site hold up the entire list.

Today the App checks one link at a time and returns the results after the last check. A video lookup can take up to 175 seconds. Individual Segments and Fragments already retry some failures. Adding another loop around the whole Download could multiply those attempts, especially when several Downloads use the same site.

## Solution

Accept the list locally, then prepare a few links ahead of the active Downloads. Space out new checks for the same site. Recover from brief interruptions during the current session, with one retry policy shared by the App's download engines. When a site asks the App to wait, respect that request across the queue.

### Example with 30 videos from one site

Assume three slots, an empty queue, quick lookups and long transfers.

| Earliest time | What happens |
| --- | --- |
| 0 seconds | All 30 links appear. Check video 1 and start it as soon as it is ready. |
| 2 and 4 seconds | Check videos 2 and 3 in turn. Each starts as soon as it is ready. |
| 6, 8 and 10 seconds | Check videos 4 through 6. They wait, ready for a slot. |
| Until a slot opens | Three downloading, three ready, 24 waiting for a check. No lookup for video 7 yet. |
| First completion | Start video 4 and allow the check for video 7, respecting the same spacing. |

These are earliest start times. A slow lookup, a server delay or an occupied slot can push them back. There is no catch-up burst.

## User Stories

1. I can close the Side Panel after submitting links and see the same progress when I reopen it.
2. I can tell which links are waiting for a check, being checked, ready, downloading or waiting to retry.
3. I can pause or delete a link before the App contacts the site.
4. I can see which links were skipped and why, even if other links are still being checked.
5. When the network drops briefly, the App keeps my partial files and tries again without my intervention.
6. When a site asks the App to stop, I can see which site, why and when it can be contacted again. Other sites can continue.

## Implementation Decisions

### Accepting a batch

- **Add URLs** keeps Auto, Video and Direct file. Validate locally, ignore blank lines and identify repeated URLs and known exact duplicates before contacting any site. Keep original line numbers and the existing **Download anyway** choice for duplicates.
- Save accepted links, their mode and their queue order before acknowledging submission. Use the URL as a temporary label until the title or filename is known. Keep sensitive query strings out of display labels and logs.
- The batch endpoint returns per-line acceptance or skip results and stable references for accepted links without waiting for remote checks. Update the web page and endpoint together. The Download List supplies subsequent progress. Acknowledgement means queued, not successfully analyzed.
- When preparation finds a possible duplicate, keep the existing duplicate warning and release the preparation place. Recheck before starting to avoid duplicates across overlapping submissions. A forced duplicate still follows all pacing and server restrictions.
- Preserve current Format selection and Direct file behavior. Resolve short-lived transfer URLs at download time where supported. A failed check affects only that link unless a site-wide restriction applies.

### Preparing ahead

- Let **N** be the current Max simultaneous downloads. Only the existing scheduler starts transfers. Preparation uses no transfer slot.
- Across all batches, allow up to **N** checks in progress or ready in advance, plus one for each vacant transfer slot. Count a check from the moment it starts. Ready Downloads already waiting for a slot count toward the allowance. Recalculate whenever the queue or limit changes. Lowering the limit leaves existing work intact and stops new checks until there is room.
- Start at most **N** checks concurrently, including at most **one per site**. Start the first immediately. Leave at least **two seconds between starts** for the same site, including retries and separate pastes. A check means one video lookup or file probe. It can involve several HTTP requests. This spacing does not apply to individual Segments or Fragments.
- Use the normalized URL hostname as the site for pacing. Paths, ports and batches do not create separate allowances. Keep the original site associated with work after redirects. Apply server restrictions to the responding host and the originating site for that work.
- Choose the oldest eligible link first. Keep paste order for normal starts, even if checks finish out of order. Skip paused, failed, offline or rate-limited work and links waiting for a retry. A slow check on one site may be passed by ready work from another site. Never let blocked links fill the preparation allowance indefinitely.
- Keep the existing limit on simultaneous Downloads and existing per-Download connection settings, including for Play. Changing the limit from three to one or five changes the preparation allowance too.

### Failure handling

Apply these rules to preparation, file transfers and video transfers. Evaluate site restrictions separately from the outcome of the individual item. For example, a 403 with Retry-After fails that item and delays other work for the site. An explicit server instruction takes precedence over local timing.

| Signal | Action |
| --- | --- |
| Server asks the App to stop indefinitely | Stop new work for the affected site. Show the reason. Do not retry automatically. |
| Valid Retry-After on a refusal or temporary error | Honor seconds or an HTTP date. Block the site until at least that time. Keep the later deadline if several responses disagree. |
| HTTP 429 without a usable future deadline | Hold the site until the user explicitly resumes it. A missing, invalid or expired delay must not cause an immediate retry. |
| HTTP 403 or 404 | Fail the affected item with a readable reason. No automatic retry or alternate download route. Honor any site delay separately. |
| Confirmed loss of connectivity | Wait for connectivity to return without polling the target site or spending retries while offline. Re-enter the queue gradually. |
| Timeout, dropped connection or temporary server failure such as 500, 502, 503 or 504 | Allow three retries after the initial attempt. Wait 5 seconds, then 15 seconds, then 60 seconds after successive failures. |
| Invalid link, unsupported format, disk error or unclassified failure | Show the reason and stop automatic attempts. |

- A server deadline is a minimum. Respect any longer local delay. After a timed or manual hold ends, let one eligible request try first. A further rate limit renews the hold. A response without a rate limit or stop instruction releases the site, even if that particular item fails. A user action cannot shorten a server deadline.
- Stop dispatching new checks, redirects, retries, Segments and Fragments for a held site across Downloads. Suspend affected workers and stop external downloaders that would otherwise keep requesting data. Keep safe partial progress. Unrelated sites remain eligible.
- A manual site hold needs a clear **Resume site** action. Releasing it does not resume Downloads the user paused individually. Play, Retry, another paste and the Extension must not silently bypass a hold.
- Use one retry count per Download for a continuous interruption. Concurrent worker failures during the same interruption schedule one retry, never independent waves. Retry only missing work where supported. Reset the count after successful recovery, such as a complete Segment or Fragment, not on receipt of a few bytes. After the third unsuccessful retry, mark the item Failed and keep manual Retry available.
- Coordinate the existing file and stream retries with yt-dlp and any fallback paths. Disable overlapping automatic retries. Preserve status and delay information where available. If a tool reports 429 without exposing the delay, use the manual hold. An opaque error alone is insufficient evidence to retry. Do not claim control over requests a tool has already sent.
- Timed waits release transfer slots. A retry must acquire a slot again. Pause, delete and quit cancel scheduled work and prevent late callbacks from starting it. A network reconnect never overrides a user pause or site hold.

### Download List and restart

- Use the existing Download states. Show preparation and retry details on Waiting rows, for example **Waiting to check**, **Checking**, **Ready**, **Offline**, **Retry 2 of 3 in 15 s** or **Site paused until 14:30**. Expose the reason and deadline to the web page. Keep Pause, Resume, Retry and Delete consistent with the current state.
- On restart, previously Waiting and Downloading items become Paused, including unprepared links. Retain enough information to continue after manual Resume. Preserve outstanding server deadlines and manual site holds. Starting at login never resumes a batch automatically.

## Testing Decisions

Use a controllable clock, local HTTP servers and scripted yt-dlp responses. Record request starts and final output. No live channel or public-site load test is required.

1. Submit 30 links with the first lookup blocked. All accepted rows appear before it completes. Close and reopen the Side Panel. Verify no lost or duplicate rows.
2. Reproduce the example above. Verify two-second minimum spacing, no seventh lookup while the first six occupy the allowance, three active transfers at most and 30 correct outputs in order of admission. Allow completion out of order.
3. Repeat with overlapping pastes, slow lookups, mixed sites, invalid links and duplicates. Verify shared pacing and progress on unrelated sites. Change the limit in both directions during the run.
4. Download 30 range-capable files with three connections each. Verify parallel reads, the transfer limit and byte-identical results. For simulated video pages verify the stream connection argument and completed files. Exercise separate audio and video Tracks.
5. Inject simultaneous worker failures. Verify a single retry sequence at 5, 15 and 60 seconds after each failure, no fourth retry, no duplicate tool retries and intact resumed output. Check offline, reconnect, 403, 404 and disk errors separately.
6. Return 429 with seconds, a date, an invalid value and no header. Also return 503 with Retry-After. Verify no new affected requests during a hold, including from other batches, Play and fallback paths. Verify one first request after release and renewed blocking on another refusal.
7. Pause or delete during preparation and retry waits. Restart during a batch and during a site hold. Verify nothing starts automatically and manual Resume respects outstanding restrictions.

## Out of Scope

- Channel or playlist importing, a new quality picker and batch groups.
- Automatic resume after restarting the App.
- A global connection budget, adaptive connection tuning or new user-facing concurrency settings.
- Changes to VLC playback, login registration or the Extension's video detection.

## Further Notes

This proposal replaces the sequential batch preparation described in the [README](../../README.md#add-several-links-at-once) and the independent retry timing in the [File Downloads spec](../file-downloads/spec.md) where they conflict. Keep the [playback and connection rules](../watch-while-downloading/spec.md) and [existing duplicate checks](../only-what-i-have/spec.md). Update the README alongside implementation.
