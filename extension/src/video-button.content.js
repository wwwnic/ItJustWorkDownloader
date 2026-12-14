// Content script, in every frame: a small "Download" button over the video under the pointer. A click sends the
// video's own link (permalink.js: the post or reel near it, else the page, else its file) to the worker, which opens
// the popup with that video's qualities. The button sits in its own shadow root outside the page's body, so the
// page's styles and players are left alone. Off in Settings: "Show a Download button on videos".
(() => {
  const MIN_WIDTH = 160;
  const MIN_HEIGHT = 90;
  const MAX_LEVELS = 60; // containers looked at above a video for its link (Facebook nests deep; only run on a click)
  const NOTE_MS = 4000;
  const LABEL = '⬇ Download';

  let enabled = false;
  let stopped = false;
  let current = null; // the video the button is over
  let pointer = null; // last pointer position
  let frame = 0;

  const host = document.createElement('div');
  host.style.cssText = 'all: initial; position: fixed; top: 0; left: 0; width: 0; height: 0; z-index: 2147483647;';
  const root = host.attachShadow({ mode: 'closed' });
  const style = document.createElement('style');
  style.textContent = `
    button { all: initial; position: fixed; display: none; box-sizing: border-box; padding: 4px 10px; border-radius: 14px;
      background: rgba(32, 33, 36, 0.85); color: #fff; font: 600 12px/18px system-ui, sans-serif; cursor: pointer;
      box-shadow: 0 1px 3px rgba(0, 0, 0, 0.4); white-space: nowrap; }
    button:hover { background: #1a73e8; }
    button.shown { display: block; }`;
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = LABEL;
  button.title = 'Download this video with the Download Manager';
  root.append(style, button);

  // The page doesn't see clicks on the button (it may open the video or pause it otherwise), and the player keeps the
  // focus (its keyboard shortcuts).
  for (const name of ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'dblclick']) {
    button.addEventListener(name, (e) => {
      e.stopPropagation();
      if (name === 'pointerdown' || name === 'mousedown') e.preventDefault();
    });
  }
  button.addEventListener('click', (e) => {
    e.preventDefault();
    e.stopPropagation();
    if (e.isTrusted && current) choose(current);
  });

  /** The links inside each container above the video, nearest first, up to one that holds another video. */
  function levelsOf(video) {
    const levels = [];
    let node = video.parentElement;
    for (let i = 0; node && node !== document.documentElement && i < MAX_LEVELS; i++, node = node.parentElement) {
      if (node.querySelectorAll('video').length > 1) break;
      levels.push([...node.querySelectorAll('a[href]')].map((a) => a.getAttribute('href')));
      if (node === document.body) break;
    }
    return levels;
  }

  function choose(video) {
    const src = video.currentSrc || video.src || '';
    const videoCount = document.querySelectorAll('video').length;
    const target = globalThis.DMPermalink.chooseTarget({ pageUrl: location.href, levels: levelsOf(video), src, videoCount });
    const title = (document.title || '').trim().slice(0, 200);
    show('Opening…');
    const failed = (e) => {
      stopIfOrphaned(e);
      show("Can't download this one", true);
    };
    let sent;
    try {
      sent = chrome.runtime.sendMessage({ type: 'download-this', ...target, title });
    } catch (e) {
      return failed(e);
    }
    sent.then((r) => {
      if (r?.opened) show(LABEL);
      else if (r?.refused || !r) show("Can't download this one", true);
      else show('Click the Download Manager icon', true); // kept for the next click on the icon
    }, failed);
  }

  let noteTimer;
  function show(text, keep = false) {
    clearTimeout(noteTimer);
    button.textContent = text;
    if (keep) noteTimer = setTimeout(() => (button.textContent = LABEL), NOTE_MS);
  }

  function stopIfOrphaned(e) {
    if (!chrome.runtime?.id || /context invalidated/i.test(String(e?.message ?? e))) stop();
  }

  function stop() {
    stopped = true;
    hide();
    host.remove();
    window.removeEventListener('pointermove', onMove, true);
    window.removeEventListener('scroll', hide, true);
    document.removeEventListener('mouseout', onOut, true);
  }

  /** The pointer left the window (or went into another frame): no button. */
  function onOut(e) {
    if (!e.relatedTarget) hide();
  }

  function hide() {
    current = null;
    button.classList.remove('shown');
  }

  const inside = (r, x, y) => x >= r.left && x <= r.right && y >= r.top && y <= r.bottom;

  /** The topmost big enough video under the point (players often lay their own controls over the video). */
  function videoAt(x, y) {
    let found = null;
    for (const v of document.querySelectorAll('video')) {
      const r = v.getBoundingClientRect();
      if (r.width >= MIN_WIDTH && r.height >= MIN_HEIGHT && inside(r, x, y) && !v.closest('[hidden]')) found = v;
    }
    return found;
  }

  function place() {
    frame = 0;
    if (!enabled || stopped || !pointer) return;
    const buttonBox = button.classList.contains('shown') ? button.getBoundingClientRect() : null;
    if (buttonBox && inside(buttonBox, pointer.x, pointer.y)) return; // on the button itself
    const video = videoAt(pointer.x, pointer.y);
    if (!video) return hide();
    if (!host.isConnected) document.documentElement.append(host);
    const r = video.getBoundingClientRect();
    current = video;
    button.classList.add('shown');
    const width = button.offsetWidth || 100;
    button.style.left = `${Math.max(0, Math.min(window.innerWidth - width, r.right - width - 8))}px`;
    button.style.top = `${Math.max(0, r.top + 8)}px`;
  }

  function onMove(e) {
    pointer = { x: e.clientX, y: e.clientY };
    if (!frame) frame = requestAnimationFrame(place);
  }

  function setEnabled(on) {
    enabled = on && !stopped;
    if (!enabled) hide();
  }

  window.addEventListener('pointermove', onMove, { capture: true, passive: true });
  window.addEventListener('scroll', hide, { capture: true, passive: true });
  document.addEventListener('mouseout', onOut, { capture: true, passive: true });
  try {
    chrome.storage.local.get('videoButton').then(({ videoButton = true }) => setEnabled(videoButton), stopIfOrphaned);
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area === 'local' && changes.videoButton) setEnabled(changes.videoButton.newValue !== false);
    });
  } catch (e) {
    stopIfOrphaned(e);
  }
})();
