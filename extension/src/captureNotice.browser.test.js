// Set CHROME to a Chrome executable to include the real DOM check in npm test.
import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { renderCaptureNotice } from './captureNotice.js';

async function checkCard(render) {
  function check(condition, step) {
    document.title = step;
    if (!condition) throw Error(step);
  }
  // Inspect the closed shadow tree only inside this isolated test document.
  let root;
  const attach = Element.prototype.attachShadow;
  Element.prototype.attachShadow = function (options) {
    root = attach.call(this, options);
    return root;
  };
  const show = () => render(location.origin, 'clip.mp4', false);
  const dialog = document.querySelector('dialog');
  dialog.showModal();
  check(!show() && !root, 'modal fallback');
  dialog.close();
  Object.defineProperty(document, 'fullscreenElement', { configurable: true, value: document.body });
  check(!show() && !root, 'fullscreen fallback');
  delete document.fullscreenElement;
  const overlay = document.createElement('div');
  overlay.popover = 'manual';
  overlay.style.cssText = 'position:fixed;inset:0;width:100vw;height:100vh';
  document.body.append(overlay);
  overlay.showPopover();
  check(!show() && !root.host.isConnected, 'covered card removed');
  overlay.hidePopover();
  check(show() && root.textContent.includes('clip.mp4'), 'first card');
  const host = root.host;
  check(show() && root.host === host && root.textContent.includes('2 downloads added'), 'grouping');
  dialog.showModal();
  check(!show() && root.textContent.includes('2 downloads added'), 'covered group');
  dialog.close();
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const card = root.querySelector('section');
  card.dispatchEvent(new MouseEvent('mouseenter'));
  await wait(5100);
  check(host.isConnected, 'hover pauses dismissal');
  card.dispatchEvent(new MouseEvent('mouseleave'));
  const button = root.querySelector('button');
  button.focus();
  await wait(5100);
  check(host.isConnected, 'focus pauses dismissal');
  button.blur();
  await wait(5100);
  check(!host.isConnected, 'dismissal after blur');
  check(show(), 'reopen');
  root.querySelector('[aria-label]').click();
  check(!root.host.isConnected, 'manual dismissal');
  document.title = 'passed';
}

test('Chrome renders, groups and dismisses the toast and detects blocked pages', {
  skip: !process.env.CHROME && 'Set CHROME to run the browser test',
}, () => {
  const dir = mkdtempSync(join(tmpdir(), 'dm-notice-'));
  try {
    const file = join(dir, 'test.html');
    writeFileSync(file, `<!doctype html><title>starting</title><dialog>Modal</dialog>
      <script>(${checkCard})(${renderCaptureNotice})</script>`);
    const html = execFileSync(process.env.CHROME, [
      '--headless', '--disable-background-networking', '--no-first-run', '--disable-gpu',
      '--user-data-dir=' + join(dir, 'profile'), '--virtual-time-budget=17000',
      '--dump-dom', pathToFileURL(file).href,
    ], { encoding: 'utf8', timeout: 30000, windowsHide: true });
    assert.equal(html.match(/<title>(.*?)<\/title>/)?.[1], 'passed');
  } finally {
    rmSync(dir, { recursive: true, force: true, maxRetries: 3 });
  }
});
