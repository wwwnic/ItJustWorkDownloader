// Loaded first by each Extension page (popup, settings, side panel), as a plain script so the colours are right
// before anything shows: puts the chosen theme on <html data-theme> (popup.css and the others do the rest) and
// follows a change made while the page is open. localStorage is a quick copy of chrome.storage.local `theme`
// (theme.js), which needs a round trip.
(() => {
  const root = document.documentElement;
  const show = (theme) => {
    const t = ['system', 'light', 'dark'].includes(theme) ? theme : 'system';
    root.dataset.theme = t;
    try { localStorage.setItem('dm-theme', t); } catch {}
  };
  try { show(localStorage.getItem('dm-theme')); } catch { show('system'); }
  chrome.storage.local.get('theme').then(({ theme }) => show(theme), () => {});
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === 'local' && changes.theme) show(changes.theme.newValue);
  });
})();
