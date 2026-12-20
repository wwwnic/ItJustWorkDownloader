// The picker already knows the source tab, even when another window has focus.
export async function showPickerNotice(outcome, tab, browser = chrome) {
  if (outcome.kind !== 'created') return false;
  return showNotice(outcome.download, tab?.url, tab, browser);
}

export async function showCaptureNotice(download, referrer, browser = chrome) {
  const [tab] = await browser.tabs.query({ active: true, lastFocusedWindow: true });
  return showNotice(download, referrer, tab, browser);
}

async function showNotice(download, referrer, tab, browser) {
  const { captureNotice = true } = await browser.storage.local.get('captureNotice');
  if (!captureNotice) return false;
  if (tab?.id == null || tab.incognito || !/^https?:\/\//i.test(tab.url)) return false;

  // DownloadItem has no reliable source tab. Keep the filename off unrelated pages.
  const origin = new URL(tab.url).origin;
  const name = referrer?.startsWith(origin + '/') ? download?.title || '' : '';
  const [frame] = await browser.scripting.executeScript({
    target: { tabId: tab.id },
    func: renderCaptureNotice,
    args: [origin, name, download?.state === 'Waiting'],
  });
  return frame?.result === true;
}

// Chrome serializes this function into the extension's isolated world in the top frame.
export function renderCaptureNotice(origin, name, queued) {
  if (location.origin !== origin || document.hidden) return false;
  // Fullscreen and modal dialogs sit above even the highest document z-index.
  if (document.fullscreenElement || document.querySelector('dialog:modal')) return false;
  function reachable(host) {
    const rect = host.getBoundingClientRect();
    return document.elementFromPoint(rect.x + rect.width / 2, rect.y + rect.height / 2) === host;
  }
  if (globalThis.dmCaptureNotice?.host.isConnected) {
    if (!reachable(globalThis.dmCaptureNotice.host)) return false;
    globalThis.dmCaptureNotice.add();
    return true;
  }
  const host = document.createElement('div');
  host.style.cssText = 'all:initial!important;position:fixed!important;bottom:20px!important;right:16px!important;z-index:2147483647!important;width:min(356px, 100vw - 32px)!important';
  const root = host.attachShadow({ mode: 'closed' });
  const sheet = new CSSStyleSheet();
  sheet.replaceSync(`
    section { display:flex; align-items:flex-start; gap:12px; padding:16px; border-radius:16px;
      background:#152335; border:1px solid #364657; color:white; font:14px/1.4 system-ui,sans-serif;
      box-shadow:0 8px 32px #08172740; text-align:left; direction:ltr; }
    @media (prefers-reduced-motion:no-preference) {
      section { animation:arrive .2s ease-out }
      @keyframes arrive { from { transform:translateY(12px); opacity:0 } }
    }
    i { background:#17453f; color:#79f2c3; width:36px; height:36px; border-radius:50%;
      flex:none; display:grid; place-items:center; font:700 21px system-ui }
    div { min-width:0; flex:1 }
    strong { display:block; font-size:15px }
    span { display:block; color:#c2cede; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; margin-top:3px }
    button { background:none; border:none; color:#79f2c3; padding:0; margin-top:10px; cursor:pointer; font:600 13px system-ui }
    button:hover { text-decoration:underline }
    button[aria-label] { margin:-6px -6px 0 0; width:28px; height:28px; color:#c2cede; font:20px system-ui }
    button[aria-label]:hover { background:#ffffff1a; border-radius:6px; text-decoration:none }
  `);
  root.adoptedStyleSheets = [sheet];
  function element(parent, tag, text) {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    parent.append(node);
    return node;
  }
  const card = element(root, 'section');
  element(card, 'i', '✓').setAttribute('aria-hidden', 'true');
  const body = element(card, 'div');
  const status = element(body, 'div');
  status.setAttribute('role', 'status');
  element(status, 'strong', 'Download Manager');
  const detail = element(status, 'span');
  const label = queued ? 'Download queued' : 'Download added';
  detail.textContent = name ? label + ' · ' + name : label;
  const view = element(body, 'button', 'View downloads →');
  const close = element(card, 'button', '×');
  close.setAttribute('aria-label', 'Dismiss download confirmation');
  let timer;
  let count = 1;
  function dismiss() {
    clearTimeout(timer);
    host.remove();
    if (globalThis.dmCaptureNotice?.host === host) delete globalThis.dmCaptureNotice;
  }
  function schedule() {
    clearTimeout(timer);
    if (!card.matches(':hover') && !root.activeElement) timer = setTimeout(dismiss, 5000);
  }
  view.onclick = (event) => {
    if (!event.isTrusted) return;
    chrome.runtime.sendMessage({ type: 'open-list-tab' });
    dismiss();
  };
  close.onclick = dismiss;
  card.onmouseenter = () => clearTimeout(timer);
  card.onmouseleave = schedule;
  card.addEventListener('focusin', () => clearTimeout(timer));
  card.addEventListener('focusout', () => queueMicrotask(schedule));
  globalThis.dmCaptureNotice = {
    host,
    add() {
      detail.textContent = ++count + ' downloads added';
      schedule();
    },
  };
  document.documentElement.append(host);
  if (!reachable(host)) {
    dismiss();
    return false;
  }
  schedule();
  return true;
}
