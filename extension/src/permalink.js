// Which address to download a video from, for the "Download" button on a video (video-button.content.js): the post's
// or reel's own link near the video when there is one (Facebook gives its files no page names, but yt-dlp reads its
// post links), else the page, else the video's own file. Pure. A classic script: the content script and the worker
// (and the tests) all read it from globalThis.DMPermalink. See .scratch/which-video/spec.md.
(() => {
  // A video's own link (rank 1), a post that holds it (rank 2). Each pattern reads one part of the address: its path,
  // its path and query (only for the query's own key), or its host and path; never a query value (/login?next=/video/1).
  const VIDEO_LINKS = [
    ['path', /\/videos\/(?:[\w.-]+\/)?\d+/i], // facebook.com/<page>/videos/123
    ['path', /\/reels?\/[\w-]+/i], // facebook / instagram reels
    ['query', /^\/watch\/?\?(?:.*&)?v=[\w-]+/i], // facebook.com/watch/?v=123, youtube.com/watch?v=
    ['path', /\/share\/[vr]\/[\w-]+/i], // facebook.com/share/v/...
    ['path', /\/shorts\/[\w-]+/i],
    ['path', /\/video\/\d+/i], // tiktok
    ['path', /\/status\/\d+\/video\//i], // x.com
    ['host', /^(?:www\.)?vimeo\.com\/\d+/i],
    ['host', /^youtu\.be\/[\w-]+/i],
    ['path', /^\/embed\/[\w-]+/i],
  ];
  const POST_LINKS = [
    ['path', /\/posts\/[\w-]+/i], // facebook.com/<user>/posts/..., groups/<g>/posts/...
    ['query', /^\/(?:permalink|story)\.php\?(?:.*&)?story_fbid=/i],
    ['path', /\/groups\/[\w.-]+\/permalink\/\d+/i],
    ['path', /\/status\/\d+/i],
    ['path', /^\/p\/[\w-]+/i], // instagram
  ];
  const MAX_URL = 2048;
  // The same site under another name: www.facebook.com, m.facebook.com, web.facebook.com...
  const SAME_SITE_PREFIX = /^(?:www|m|mobile|web|mbasic|touch)\./i;

  const siteOf = (host) => host.toLowerCase().replace(SAME_SITE_PREFIX, '');

  /**
   * An address from the page, made absolute and kept only when it is http(s), on the page's own site, and not too
   * long; tracking parameters (Facebook's __cft__, __tn__, fbclid, utm_*) and the hash dropped. Else null.
   */
  function cleanLink(href, pageUrl) {
    let url, page;
    try {
      page = new URL(pageUrl);
      url = new URL(href, page);
    } catch {
      return null;
    }
    if (!/^https?:$/.test(url.protocol) || siteOf(url.hostname) !== siteOf(page.hostname)) return null;
    for (const key of [...url.searchParams.keys()]) {
      if (key.startsWith('__') || key === 'fbclid' || key.startsWith('utm_')) url.searchParams.delete(key);
    }
    url.hash = '';
    const out = url.href;
    return out.length <= MAX_URL ? out : null;
  }

  /** 1: the video's own link, 2: a post's link, 0: neither. */
  function linkRank(url) {
    let u;
    try {
      u = new URL(url);
    } catch {
      return 0;
    }
    const parts = { path: u.pathname, query: u.pathname + u.search, host: u.hostname + u.pathname };
    const matches = (list) => list.some(([part, re]) => re.test(parts[part]));
    if (matches(VIDEO_LINKS)) return 1;
    if (matches(POST_LINKS)) return 2;
    return 0;
  }

  /**
   * The link for a video. levels: the links (hrefs, in page order) inside each of the video's containers, nearest
   * first, stopping before a container that holds another video. The nearest container with a ranked link decides;
   * in it, the best rank, then the first in page order.
   */
  function pickLink(levels, pageUrl) {
    for (const hrefs of levels) {
      let best = null;
      for (const href of hrefs) {
        const url = cleanLink(href, pageUrl);
        const rank = url ? linkRank(url) : 0;
        if (rank && (!best || rank < best.rank)) best = { url, rank };
      }
      if (best) return best.url;
    }
    return null;
  }

  /**
   * What to send for the video: { pageUrl, mediaUrl?, how }. how: 'link' (a post's or video's own link near it),
   * 'page' (the page itself is the video's, or nothing better), 'file' (the video's own http(s) file).
   * videoCount: the videos on the page; a video's own page with one video is that video, whatever it links to.
   */
  function chooseTarget({ pageUrl, levels = [], src = '', videoCount = 0 }) {
    const page = cleanLink(pageUrl, pageUrl) ?? pageUrl;
    const pageIsVideo = linkRank(page) === 1;
    if (pageIsVideo && videoCount === 1) return { pageUrl: page, how: 'page' };
    const link = pickLink(levels, pageUrl);
    if (link && link !== page) return { pageUrl: link, how: 'link' };
    if (pageIsVideo) return { pageUrl: page, how: 'page' };
    if (/^https?:\/\//i.test(src) && src.length <= MAX_URL) return { pageUrl: page, mediaUrl: src, how: 'file' };
    return { pageUrl: page, how: 'page' };
  }

  globalThis.DMPermalink = { cleanLink, linkRank, pickLink, chooseTarget, siteOf };
})();
