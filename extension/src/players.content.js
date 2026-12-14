// Content script, in every frame: reports the page's <video> elements (Players) to the worker, so the popup can link
// its rows to them (players.js). It only reads videos: their address, whether they play, their size and length, and a
// small picture of the current frame. See .scratch/which-video/spec.md.
(() => {
  const RUN = Math.random().toString(36).slice(2, 10);
  const THUMB_WIDTH = 160;
  const THUMB_EVERY_MS = 10000;
  const REPORT_EVERY_MS = 500;
  const EVENTS = ['loadstart', 'loadedmetadata', 'loadeddata', 'playing', 'pause', 'ended', 'emptied'];

  let next = 0;
  let stopped = false;
  const ids = new WeakMap();
  const watched = new WeakSet(); // videos with listeners of their own (a video taken out of the page still reports)
  const handled = new WeakSet(); // events already reported (the document's listener and the video's can both see one)
  const last = new WeakMap(); // video -> { at, playing, thumbAt, timer, thumbTimer }

  const idOf = (v) => {
    if (!ids.has(v)) ids.set(v, `${RUN}-${++next}`);
    return ids.get(v);
  };
  const isWeb = (u) => /^https?:\/\//i.test(u ?? '');
  const isPlaying = (v) => !v.paused && !v.ended && v.readyState > 2;

  function duration(v) {
    if (v.duration === Infinity) return 'live';
    return Number.isFinite(v.duration) && v.duration > 0 ? v.duration : null;
  }

  /** The current frame as a small JPEG, or undefined (no picture yet, or a video from another site without CORS). */
  function grab(v) {
    if (v.mediaKeys) return undefined; // protected video: its frames draw black
    if (!v.videoWidth || !v.videoHeight || v.readyState < 2) return undefined;
    try {
      const canvas = document.createElement('canvas');
      canvas.width = THUMB_WIDTH;
      canvas.height = Math.max(1, Math.round((THUMB_WIDTH * v.videoHeight) / v.videoWidth));
      canvas.getContext('2d').drawImage(v, 0, 0, canvas.width, canvas.height);
      return canvas.toDataURL('image/jpeg', 0.7);
    } catch {
      return undefined; // tainted canvas: the poster stands in
    }
  }

  function send(v, event, withThumb) {
    if (stopped) return;
    const src = v.currentSrc || v.src || '';
    const report = {
      type: 'player',
      id: idOf(v),
      event,
      src: isWeb(src) ? src : '',
      stream: src.startsWith('blob:') || !!v.srcObject,
      playing: isPlaying(v),
      duration: duration(v),
      width: v.videoWidth,
      height: v.videoHeight,
      poster: isWeb(v.poster) ? v.poster : '',
    };
    const seen = last.get(v) ?? {};
    if (withThumb && (event === 'frame' || Date.now() - (seen.thumbAt ?? 0) >= THUMB_EVERY_MS)) {
      const thumb = grab(v);
      if (thumb) {
        report.thumb = thumb;
        seen.thumbAt = Date.now();
      }
    }
    seen.at = Date.now();
    seen.playing = report.playing;
    last.set(v, seen);
    try {
      chrome.runtime.sendMessage(report).catch(stopIfOrphaned);
    } catch (e) {
      stopIfOrphaned(e);
    }
  }

  /** The Extension was reloaded or updated: this copy of the script can't reach it any more. */
  function stopIfOrphaned(e) {
    if (!chrome.runtime?.id || /context invalidated/i.test(String(e?.message ?? e))) stop();
  }

  function stop() {
    stopped = true;
    for (const e of EVENTS) document.removeEventListener(e, onDocumentEvent, true);
    // Listeners on the videos themselves check `stopped`.
  }

  /** At most one report per REPORT_EVERY_MS per video, except when it starts or stops playing. */
  function report(v, event, withThumb = false) {
    const seen = last.get(v) ?? {};
    const changed = seen.playing !== isPlaying(v) || event === 'loadstart' || event === 'emptied';
    clearTimeout(seen.timer);
    const wait = changed ? 0 : REPORT_EVERY_MS - (Date.now() - (seen.at ?? 0));
    if (wait <= 0) return send(v, event, withThumb);
    seen.timer = setTimeout(() => send(v, event, withThumb), wait);
    last.set(v, seen);
  }

  /**
   * The first event of a video reaches the document (capture); from then on the video's own listeners report it,
   * also once it's taken out of the page (a feed does that), when events no longer reach the document.
   */
  function onDocumentEvent(e) {
    const v = e.target;
    if (!e.isTrusted || !(v instanceof HTMLVideoElement) || watched.has(v)) return;
    watch(v);
    onEvent(e);
  }

  function watch(v) {
    watched.add(v);
    for (const name of EVENTS) v.addEventListener(name, onEvent);
  }

  function onEvent(e) {
    const v = e.target;
    if (stopped || !e.isTrusted || !(v instanceof HTMLVideoElement) || handled.has(e)) return;
    handled.add(e);
    if (e.type === 'playing') {
      report(v, 'playing');
      // A second in, the picture shows the video rather than a black first frame.
      const seen = last.get(v) ?? {};
      clearTimeout(seen.thumbTimer);
      seen.thumbTimer = setTimeout(() => report(v, 'frame', true), 1000);
      last.set(v, seen);
      return;
    }
    report(v, e.type, e.type === 'loadeddata' || e.type === 'pause');
  }

  for (const e of EVENTS) document.addEventListener(e, onDocumentEvent, true);

  function scan() {
    for (const v of document.querySelectorAll('video')) {
      if (!watched.has(v)) watch(v);
      if (v.currentSrc || v.poster) report(v, 'scan', true);
    }
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', scan, { once: true });
  else scan();
})();
