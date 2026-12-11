import { HEALTH_TEXT } from './health.js';

const KIND_TEXT = { page: 'page', mp4: 'mp4', webm: 'webm', hls: 'hls', video: 'video' };

/**
 * Ticket 10 hook: called with the clicked Detected Video
 * ({ pageUrl, mediaUrl, kind, label }). Render the Format picker into
 * #format-panel, call List Formats / Create Download via api.js.
 */
function onDetectedVideoClick(video) {
  const panel = document.getElementById('format-panel');
  panel.hidden = false;
  panel.textContent = `Formats for "${video.label}" coming soon.`;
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
    const li = document.createElement('li');
    li.title = video.mediaUrl ?? video.pageUrl;
    const kind = document.createElement('span');
    kind.className = 'kind';
    kind.textContent = KIND_TEXT[video.kind] ?? video.kind;
    const label = document.createElement('span');
    label.className = 'label';
    label.textContent = video.label;
    li.append(kind, label);
    li.addEventListener('click', () => onDetectedVideoClick(video));
    list.append(li);
  }
}

document.getElementById('open-settings').addEventListener('click', (e) => {
  e.preventDefault();
  chrome.runtime.openOptionsPage();
});

const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
const { health, videos } = await chrome.runtime.sendMessage({ type: 'popup-opened', tabId: tab?.id });
renderStatus(health);
renderVideos(videos);
