// T-202 (spec §7.1): the web app's screens fit 1366×768 (laptop) and 375×812 (phone, PWA) without sideways scrolling; on a
// phone the app bar moves to the bottom. Runs on the preview pages (Vite on 5391: cd web && npx vite --port 5391).
// Screenshots land in out/layout-sizes for a look by eye.
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const base = process.env.PREVIEW_URL ?? 'http://localhost:5391/preview.html';
const dir = fileURLToPath(new URL('./out/layout-sizes/', import.meta.url));
mkdirSync(dir, { recursive: true });
const sizes = [{ name: 'laptop', width: 1366, height: 768 }, { name: 'phone', width: 375, height: 812 }];
const pages = [{ name: 'chat', path: '' }, { name: 'call', path: '?call' }, { name: 'call-share', path: '?call&share' }];
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

const browser = await chromium.launch();
for (const size of sizes) {
  const context = await browser.newContext({ viewport: { width: size.width, height: size.height }, isMobile: size.name === 'phone', hasTouch: size.name === 'phone' });
  for (const page of pages) {
    const p = await context.newPage();
    await p.goto(base + page.path);
    await p.waitForTimeout(1200);
    const fit = await p.evaluate(() => ({ scroll: document.documentElement.scrollWidth, width: window.innerWidth,
      // Anything shown past the screen's edge (inside a scrolling area it is fine: it scrolls into view).
      wide: [...document.querySelectorAll('body *')].filter((e) => { const r = e.getBoundingClientRect(); if (r.width === 0 || r.right <= window.innerWidth + 1) return false;
        for (let a = e.parentElement; a; a = a.parentElement) { const o = getComputedStyle(a).overflowX; if ((o === 'auto' || o === 'scroll' || o === 'hidden') && a.getBoundingClientRect().right <= window.innerWidth + 1) return false; }
        return !e.closest('[aria-hidden="true"]'); }).slice(0, 3).map((e) => e.className || e.tagName) }));
    check(fit.scroll <= fit.width && fit.wide.length === 0,
      `${page.name} at ${size.width}×${size.height}: nothing past the screen's edge (${fit.scroll} ≤ ${fit.width}${fit.wide.length ? `; past it: ${fit.wide.join(', ')}` : ''})`);
    if (page.name.startsWith('call')) {
      const leave = await p.evaluate(() => { const b = [...document.querySelectorAll('.bc-call-controls button')].at(-1)?.getBoundingClientRect();
        return b ? b.right <= window.innerWidth && b.bottom <= window.innerHeight : false; });
      check(leave, `${page.name} at ${size.name}: the last call button (leave) is on screen`);
    }
    if (page.name === 'chat') {
      const rail = await p.evaluate(() => { const r = document.querySelector('.bc-rail')?.getBoundingClientRect(); return r ? { top: r.top, bottom: r.bottom, left: r.left, width: r.width, height: r.height } : null; });
      check(rail !== null, `chat at ${size.name}: the app bar is there`);
      if (rail && size.name === 'phone') check(Math.abs(rail.bottom - size.height) < 2 && rail.width >= size.width - 1, `phone: the app bar sits at the bottom (${JSON.stringify(rail)})`);
      if (rail && size.name === 'laptop') check(rail.left === 0 && Math.abs(rail.bottom - size.height) < 2 && rail.width < 120, `laptop: the app bar runs down the side to the bottom (${JSON.stringify(rail)})`);
    }
    await p.screenshot({ path: `${dir}${page.name}-${size.name}.png` });
    await p.close();
  }
  await context.close();
}
await browser.close();
if (problems.length) { console.log(`\n${problems.length} problem(s)`); process.exit(1); }
console.log('\nall good');
