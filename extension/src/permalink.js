// Which address to download a video from, for the "Download" button on a video (video-button.content.js): the post's
// or reel's own link near the video when there is one (Facebook gives its files no page names, but yt-dlp reads its
// post links), else the page, else the video's own file. Pure. A classic script: the content script and the worker
// (and the tests) all read it from globalThis.DMPermalink. See .scratch/which-video/spec.md.
(() => {
  /** A video's own link (rank 1), a post that holds it (rank 2). */
  const VIDEO_LINKS = [
    /\/videos\/(?:[\w.-]+\/)?\d+/i, // facebook.com/<page>/videos/123
    /\/reels?\/[\w-]+/i, // facebook / instagram reels
    /\/watch\/?\?(?:.*&)?v=[\w-]+/i, // facebook.com/watch/?v=123, youtube.com/watch?v=
    /\/share\/[vr]\/[\w-]+/i, // facebook.com/share/v/...
    /\/shorts\/[\w-]+/i,
    /\/video\/\d+/i, // tiktok
    /\/status\/\d+\/video\//i, // x.com
    /^https?:\/\/(?:www\.)?vimeo\.com\/\d+/i,
    /^https?:\/\/youtu\.be\/[\w-]+/i,
    /\/embed\/[\w-]+/i,
  ];
  const POST_LINKS = [
    /\/posts\/[\w-]+/i, // facebook.com/<user>/posts/..., groups/<g>/posts/...
    /\/permalink\.php\?(?:.*&)?story_fbid=/i,
    /\/story\.php\?(?:.*&)?story_fbid=/i,
    /\/groups\/[\w.-]+\/permalink\/\d+/i,
    /\/status\/\d+/i,
    /\/p\/[\w-]+/i, // instagram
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
    if (VIDEO_LINKS.some((re) => re.test(url))) return 1;
    if (POST_LINKS.some((re) => re.test(url))) return 2;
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
   */
  function chooseTarget({ pageUrl, levels = [], src = '' }) {
    const link = pickLink(levels, pageUrl);
    if (link && link !== cleanLink(pageUrl, pageUrl)) return { pageUrl: link, how: 'link' };
    const page = cleanLink(pageUrl, pageUrl) ?? pageUrl;
    if (linkRank(page) === 1) return { pageUrl: page, how: 'page' };
    if (/^https?:\/\//i.test(src) && src.length <= MAX_URL) return { pageUrl: page, mediaUrl: src, how: 'file' };
    return { pageUrl: page, how: 'page' };
  }

  globalThis.DMPermalink = { cleanLink, linkRank, pickLink, chooseTarget, siteOf };
})();
