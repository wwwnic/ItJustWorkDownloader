// Players: the <video> elements of a tab's pages (reported by players.content.js), and which Detected Video each one
// plays, so the popup can show a picture, the length and the quality per row, and the video playing now on top.
// Pure and JSON-serialisable: the worker keeps it in chrome.storage.session (key `players`). See .scratch/which-video.
//
// State: { [tabId]: { players: { [id]: Player }, hits: { [mediaKey]: { frameId, at: [ms] } } } }
//   Player = { id, frameId, src, stream, playing, duration, width, height, poster, thumb, attachedAt, playedAt, spans, seenAt }
//     src: the element's http(s) address ('' for a Media Source stream); attachedAt: when its source was last set
//     (loadstart); playedAt: when it last started playing; spans: its last playing periods [start, end|null].
//   hits: when the tab's network got a response for a Detected Video's address, and from which frame.

export const MAX_PLAYERS = 40;
export const MAX_HITS = 30;
export const MAX_ADDRESSES = 100;
export const MAX_SPANS = 5;
/**
 * Room for pictures per tab, in characters (storage.session is shared by all tabs): the Players playing keep theirs
 * first, then the most recently reported. A usual 160-pixel frame is 5 to 10 thousand, so a feed keeps them all.
 */
export const PICTURE_ROOM = 400000;
/** A link that rests only on responses while a Player played needs this many (a one-off prefetch isn't enough). */
export const MIN_PLAY_VOTES = 2;
/** Responses for one address closer than this count once (players ask for the same file again for each range). */
export const HIT_GAP_MS = 1000;
/** A Player is busy (its responses are its own) from this long before its source was set to ATTACH_AFTER_MS after. */
export const ATTACH_BEFORE_MS = 5000;
export const ATTACH_AFTER_MS = 10000;
/** ...and while it plays, from PLAY_BEFORE_MS before it started to PLAY_AFTER_MS after it stopped. */
export const PLAY_BEFORE_MS = 1000;
export const PLAY_AFTER_MS = 3000;

const MAX_URL = 2048;
const MAX_THUMB = 40000;
const THUMB_PREFIX = 'data:image/jpeg;base64,';
const EVENTS = new Set(['scan', 'loadstart', 'loadedmetadata', 'loadeddata', 'playing', 'pause', 'ended', 'emptied', 'frame']);

const withoutHash = (url) => (url ? url.split('#')[0] : url);
const webUrl = (v) => (typeof v === 'string' && v.length <= MAX_URL && /^https?:\/\//i.test(v) ? v : '');
const size = (v) => (Number.isFinite(v) && v >= 0 && v <= 100000 ? Math.round(v) : 0);

/**
 * A Player report from a content script, checked: what a page can put in it (addresses, picture, numbers) is
 * bounded and of the expected kind. null when it isn't a report.
 */
export function cleanReport(r) {
  if (!r || typeof r !== 'object' || typeof r.id !== 'string' || !/^[\w-]{1,40}$/.test(r.id)) return null;
  const duration = r.duration === 'live' ? 'live' : Number.isFinite(r.duration) && r.duration > 0 && r.duration < 1e7 ? r.duration : null;
  const thumb = typeof r.thumb === 'string' && r.thumb.startsWith(THUMB_PREFIX) && r.thumb.length <= MAX_THUMB
    && /^[A-Za-z0-9+/=]*$/.test(r.thumb.slice(THUMB_PREFIX.length)) ? r.thumb : undefined;
  return {
    id: r.id,
    event: EVENTS.has(r.event) ? r.event : 'scan',
    src: webUrl(r.src),
    stream: r.stream === true,
    playing: r.playing === true,
    duration,
    width: size(r.width),
    height: size(r.height),
    poster: webUrl(r.poster),
    thumb,
  };
}

const tabOf = (state, tabId) => state[tabId] ?? { players: {}, hits: {} };

/** A content script reported a Player (frameId from the message's sender). now = the worker's clock. */
export function playerReported(state, tabId, frameId, report, now) {
  const r = cleanReport(report);
  if (!r || !Number.isInteger(frameId) || frameId < 0) return state;
  const tab = tabOf(state, tabId);
  const old = tab.players[r.id];
  const p = old && old.frameId === frameId ? { ...old } : { id: r.id, frameId, attachedAt: null, playedAt: null, spans: [], thumb: '' };
  Object.assign(p, {
    src: r.src, stream: r.stream, playing: r.playing, duration: r.duration, width: r.width, height: r.height, poster: r.poster, seenAt: now,
  });
  if (r.thumb) p.thumb = r.thumb;
  if (r.event === 'loadstart') p.attachedAt = now;
  if (r.event === 'emptied') p.thumb = ''; // a new source: the old picture isn't of it
  const spans = [...p.spans];
  const open = spans.length > 0 && spans.at(-1)[1] === null;
  if (r.playing && !open) {
    spans.push([now, null]);
    p.playedAt = now;
  } else if (!r.playing && open) {
    spans[spans.length - 1] = [spans.at(-1)[0], now];
  }
  p.spans = spans.slice(-MAX_SPANS);
  let players = { ...tab.players, [r.id]: p };
  // Most recent first; a Player playing steadily sends nothing for a while but counts as the most recent.
  const recent = Object.keys(players).sort((a, b) => recency(players[b]) - recency(players[a]));
  if (recent.length > MAX_PLAYERS) {
    const oldest = recent.filter((id) => id !== r.id).at(-1);
    const { [oldest]: _gone, ...rest } = players;
    players = rest;
  }
  let room = PICTURE_ROOM;
  for (const id of recent) {
    const thumb = players[id]?.thumb ?? '';
    if (thumb.length <= room) room -= thumb.length;
    else players[id] = { ...players[id], thumb: '' };
  }
  return { ...state, [tabId]: { ...tab, players } };
}

const recency = (p) => (p.playing ? Infinity : p.seenAt);

/** The tab's network got a response for a Detected Video's address. Returns the same state when nothing is new. */
export function hitSeen(state, tabId, frameId, mediaUrl, now) {
  if (!Number.isInteger(frameId) || frameId < 0) return state;
  const key = withoutHash(mediaUrl);
  const tab = tabOf(state, tabId);
  const old = tab.hits[key];
  if (old && old.frameId === frameId && now - old.at.at(-1) < HIT_GAP_MS) return state;
  const at = old && old.frameId === frameId ? [...old.at, now].slice(-MAX_HITS) : [now];
  let hits = { ...tab.hits, [key]: { frameId, at } };
  const keys = Object.keys(hits);
  if (keys.length > MAX_ADDRESSES) {
    const oldest = keys.filter((k) => k !== key).sort((a, b) => hits[a].at.at(-1) - hits[b].at.at(-1))[0];
    const { [oldest]: _gone, ...rest } = hits;
    hits = rest;
  }
  return { ...state, [tabId]: { ...tab, hits } };
}

/** A frame loaded a new document: its Players are gone (their ids were for the old one). */
export function frameGone(state, tabId, frameId) {
  const tab = state[tabId];
  if (!tab) return state;
  const players = Object.fromEntries(Object.entries(tab.players).filter(([, p]) => p.frameId !== frameId));
  if (Object.keys(players).length === Object.keys(tab.players).length) return state;
  return { ...state, [tabId]: { ...tab, players } };
}

/** A new page in the tab, or the tab closed: everything about it goes. */
export function tabGone(state, tabId) {
  if (!state[tabId]) return state;
  const { [tabId]: _gone, ...rest } = state;
  return rest;
}

/** Time t is around the moment the Player's source was set (it fetches its first files then). */
const settingUp = (p, t) => p.attachedAt != null && t >= p.attachedAt - ATTACH_BEFORE_MS && t <= p.attachedAt + ATTACH_AFTER_MS;

/** The Player was busy at time t: its source had just been set, or it was playing. */
export function busyAt(p, t, now) {
  return settingUp(p, t) || p.spans.some(([a, b]) => t >= a - PLAY_BEFORE_MS && t <= (b ?? now) + PLAY_AFTER_MS);
}

/**
 * Which Player each listed Detected Video belongs to (see the spec, "Linking"): same address; else timing votes in
 * the frame its responses came from; the page entry of a page that plays an unlisted stream (YouTube) gets the main
 * frame's stream Player that played last.
 * @param {object[]} videos videosFor's list
 * @param {object} [tab] the tab's { players, hits }
 * @param {{pagePlayer?: boolean}} [opts]
 * @returns {Map<string, {player: object, how: 'address'|'timing'|'page'}>} by entry key (prepare.entryKey)
 */
export function linkVideos(videos, tab, now, { pagePlayer = false } = {}) {
  const links = new Map();
  if (!tab) return links;
  const players = Object.values(tab.players);
  const media = videos.filter((v) => v.mediaUrl);
  const byAddress = new Set();
  for (const v of media) {
    const key = withoutHash(v.mediaUrl);
    const same = players.filter((p) => p.src && withoutHash(p.src) === key);
    if (same.length === 0) continue;
    const player = same.sort((a, b) => (b.playedAt ?? 0) - (a.playedAt ?? 0) || b.seenAt - a.seenAt)[0];
    links.set(v.mediaUrl, { player, how: 'address' });
    for (const p of same) byAddress.add(p.id);
  }
  for (const v of media) {
    if (links.has(v.mediaUrl)) continue;
    const hit = tab.hits[withoutHash(v.mediaUrl)];
    if (!hit) continue;
    // Every Player of the frame counts as busy, also one linked by address (its own traffic isn't anyone else's),
    // but only one that isn't gets the vote.
    const inFrame = players.filter((p) => p.frameId === hit.frameId);
    const votes = new Map(); // player -> { all, setUp }
    for (const t of hit.at) {
      const busy = inFrame.filter((p) => busyAt(p, t, now));
      if (busy.length !== 1 || byAddress.has(busy[0].id)) continue;
      const vote = votes.get(busy[0]) ?? { all: 0, setUp: 0 };
      vote.all++;
      if (settingUp(busy[0], t)) vote.setUp++;
      votes.set(busy[0], vote);
    }
    const ranked = [...votes].sort((a, b) => b[1].all - a[1].all);
    if (ranked.length === 0 || (ranked.length > 1 && ranked[0][1].all === ranked[1][1].all)) continue;
    const [player, vote] = ranked[0];
    // Only while it played: a single response may be another video fetched ahead (a feed does that).
    if (vote.setUp === 0 && vote.all < MIN_PLAY_VOTES) continue;
    links.set(v.mediaUrl, { player, how: 'timing' });
  }
  const page = videos.find((v) => !v.mediaUrl);
  if (page && pagePlayer) {
    const player = players.filter((p) => p.frameId === 0 && p.stream && p.playedAt != null).sort((a, b) => b.playedAt - a.playedAt)[0];
    if (player) links.set(`page:${page.pageUrl}`, { player, how: 'page' });
  }
  return links;
}

/** The Player playing now that started last; if none plays, the one that played last. null when none ever played. */
export function currentPlayer(tab) {
  const played = Object.values(tab?.players ?? {}).filter((p) => p.playedAt != null);
  if (played.length === 0) return null;
  const playing = played.filter((p) => p.playing);
  const from = playing.length > 0 ? playing : played;
  const player = from.sort((a, b) => b.playedAt - a.playedAt)[0];
  return { player, when: player.playing ? 'now' : 'last' };
}

const keyOf = (v) => v.mediaUrl ?? `page:${v.pageUrl}`;

/**
 * The tab's videos with what the Players tell about each, the entries of the video playing now (or played last)
 * first, in the order spotted.
 * @returns {{videos: object[], unmatched: null|'now'|'last'}} each video gets `seen`: { thumb, poster, duration,
 *   height, pinned: null|'now'|'last' } (or null when no Player is linked). unmatched: a Player plays (or played
 *   last) but no row is linked to it.
 */
export function withPlayers(videos, tab, now, opts = {}) {
  const links = linkVideos(videos, tab, now, opts);
  const current = currentPlayer(tab);
  const out = videos.map((v) => {
    const link = links.get(keyOf(v));
    if (!link) return { ...v, seen: null };
    const p = link.player;
    const pinned = current && current.player.id === p.id ? current.when : null;
    return { ...v, seen: { thumb: p.thumb || '', poster: p.poster || '', duration: p.duration, height: p.height, pinned, how: link.how } };
  });
  const pinned = out.filter((v) => v.seen?.pinned);
  const rest = out.filter((v) => !v.seen?.pinned);
  return { videos: [...pinned, ...rest], unmatched: current && pinned.length === 0 ? current.when : null };
}

/** "3:24", "1:02:10", "Live", or '' (unknown). */
export function lengthText(duration) {
  if (duration === 'live') return 'Live';
  if (!Number.isFinite(duration) || duration <= 0) return '';
  const s = Math.round(duration);
  const [h, m, sec] = [Math.floor(s / 3600), Math.floor((s % 3600) / 60), s % 60];
  const two = (n) => String(n).padStart(2, '0');
  return h > 0 ? `${h}:${two(m)}:${two(sec)}` : `${m}:${two(sec)}`;
}

/**
 * What a row shows besides its text: picture (the Player's frame, its poster, else the Formats' picture), length
 * (the Player's, else the Formats'), and the Player's height ("720p") for when the Formats aren't known.
 * @param {object} video a withPlayers entry
 * @param {{body?: {durationSeconds?: number, thumbnail?: string}}|undefined} response the kept List Formats answer
 */
export function rowFacts(video, response) {
  const seen = video.seen;
  const body = response?.body ?? {};
  const formatsThumb = webUrl(body.thumbnail);
  return {
    picture: seen?.thumb || seen?.poster || formatsThumb || '',
    length: lengthText(seen?.duration ?? null) || lengthText(body.durationSeconds ?? null),
    // Only where the row is the whole video the Player plays: its own file, the page, or a playlist (HLS, DASH).
    // A single file linked by timing may be its sound, or another quality.
    quality: seen?.height && (seen.how !== 'timing' || video.kind === 'hls' || video.kind === 'dash') ? `${seen.height}p` : '',
    pinned: seen?.pinned ?? null,
  };
}

/** Entries to prepare first: the pinned ones (the video playing now), then the rest in the order spotted. */
export function pinnedFirst(videos, tab, now, opts = {}) {
  return withPlayers(videos, tab, now, opts).videos.map(({ seen: _seen, ...v }) => v);
}
