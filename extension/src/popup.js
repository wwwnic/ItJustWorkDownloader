import { HEALTH_TEXT } from './health.js';
import { listFormats, createDownload } from './api.js';
import { formatsOutcome, createOutcome, createBody, listText, sizeText } from './picker.js';
import { CAPTURE_DEFAULT, cookieHeader } from './capture.js';
import { playerHeaders } from './player.js';

const KIND_TEXT = { page: 'page', mp4: 'mp4', webm: 'webm', hls: 'hls', dash: 'dash', video: 'video' };

/** Player headers for a Detected Video: its Referer / Origin, Chrome's user agent, the cookies for its media URL. */
async function headersFor(video) {
  if (!video.mediaUrl) return {};
  const cookies = await chrome.cookies.getAll({ url: video.mediaUrl }).catch(() => []);
  return playerHeaders(video, { cookies: cookieHeader(cookies), userAgent: navigator.userAgent });
}

// Bumped on every click so a slow answer for an earlier Detected Video is ignored.
let pickSeq = 0;

function el(tag, props = {}, ...children) {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children);
  return node;
}

function showPanel(...children) {
  const panel = document.getElementById('format-panel');
  panel.hidden = false;
  panel.replaceChildren(...children);
}

function showMessage(text, className = 'note') {
  showPanel(el('p', { className, textContent: text }));
}

/** Clicked Detected Video ({ pageUrl, mediaUrl, kind, label }) → List Formats → picker. */
async function onDetectedVideoClick(video) {
  const seq = ++pickSeq;
  showPanel(el('p', { className: 'loading' }, el('span', { className: 'spinner' }), 'Asking the App for Formats…'));
  const headers = await headersFor(video);
  const out = formatsOutcome(await listFormats(video, headers), video);
  if (seq !== pickSeq) return;
  if (out.kind === 'formats') renderPicker(out.listed, seq, headers);
  else if (out.kind === 'not-supported')
    showPanel(
      el('p', { className: 'note error', textContent: 'No Formats found: this video is not supported.' }),
      el('p', { className: 'muted', textContent: out.message }),
    );
  else showMessage(out.message, 'note error');
}

function renderPicker(listed, seq, headers) {
  const options = listed.formats.map((f, i) =>
    el(
      'label',
      { className: 'format' },
      el('input', { type: 'radio', name: 'format', value: String(i), checked: i === 0 }),
      el('span', { className: 'label', textContent: f.label }),
      el('span', { className: 'muted', textContent: sizeText(f.approxSizeBytes) }),
    ),
  );
  const button = el('button', { type: 'submit', textContent: 'Download' });
  const result = el('div');
  const form = el('form', {}, el('p', { className: 'title', textContent: listed.title }), ...options, button, result);
  form.addEventListener('submit', (e) => {
    e.preventDefault();
    const chosen = listed.formats[Number(new FormData(form).get('format'))];
    send(createBody(listed, chosen, false, headers), button, result, seq);
  });
  showPanel(form);
}

async function send(body, button, result, seq) {
  button.disabled = true;
  result.replaceChildren(el('p', { className: 'loading' }, el('span', { className: 'spinner' }), 'Sending to the App…'));
  const out = createOutcome(await createDownload(body));
  if (seq !== pickSeq) return;
  if (out.kind === 'created') {
    showMessage(`Download accepted: "${out.download.title}" (${out.download.state}). You can close this popup.`, 'note ok');
  } else if (out.kind === 'duplicate') {
    const again = el('button', { type: 'button', textContent: 'Download anyway' });
    again.addEventListener('click', () => {
      again.disabled = true;
      send({ ...body, force: true }, button, result, seq);
    });
    const state = out.download?.state ? ` (${out.download.state})` : '';
    result.replaceChildren(el('p', { className: 'note warn', textContent: `${out.message}${state}.` }), again);
  } else {
    button.disabled = false;
    result.replaceChildren(el('p', { className: 'note error', textContent: out.message }));
  }
}

function renderStatus(health) {
  const el = document.getElementById('status');
  if (health === 'paired') {
    el.hidden = true;
    return;
  }
  el.hidden = false;
  el.className = health === 'offline' ? 'status offline' : 'status';
  el.textContent = HEALTH_TEXT[health];
}

function renderVideos(videos) {
  const list = document.getElementById('videos');
  list.replaceChildren();
  document.getElementById('empty').hidden = videos.length > 0;
  for (const video of videos) {
    const { name, detail } = listText(video);
    const li = document.createElement('li');
    li.title = `${name}\n${video.mediaUrl ?? video.pageUrl}`;
    const kind = document.createElement('span');
    kind.className = 'kind';
    kind.textContent = KIND_TEXT[video.kind] ?? video.kind;
    const text = el(
      'div',
      { className: 'video-text' },
      el('div', { className: 'name', textContent: name }),
      el('div', { className: 'detail muted', textContent: detail }),
    );
    li.append(kind, text);
    li.addEventListener('click', () => onDetectedVideoClick(video));
    list.append(li);
  }
}

document.getElementById('open-settings').addEventListener('click', (e) => {
  e.preventDefault();
  chrome.runtime.openOptionsPage();
});

// "Take over Chrome downloads" switch (Captured Downloads), remembered in extension storage.
const captureBox = document.getElementById('capture');
const { captureEnabled = CAPTURE_DEFAULT } = await chrome.storage.local.get('captureEnabled');
captureBox.checked = captureEnabled;
captureBox.addEventListener('change', () => chrome.storage.local.set({ captureEnabled: captureBox.checked }));

const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
const { health, videos } = await chrome.runtime.sendMessage({ type: 'popup-opened', tabId: tab?.id });
renderStatus(health);
renderVideos(videos);
