// Responsive check of every main screen (D137): 375×812, 768×1024, 1366×768 and 1920×1080, light and dark. On each: no sideways
// scrolling of the page, nothing shown past the screen's edge (inside a scrolling area is fine), and no text cut off inside a
// button or link that does not scroll. Runs on the preview pages (Vite on 5391: cd web && npx vite --port 5391).
// Screenshots land in out/layout-all for a look by eye. ONLY=chat,teams limits the screens; SIZES=375x812 the sizes.
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const base = process.env.PREVIEW_URL ?? 'http://localhost:5391/preview.html';
const dir = fileURLToPath(new URL('./out/layout-all/', import.meta.url));
mkdirSync(dir, { recursive: true });
const sizes = (process.env.SIZES ?? '375x812,768x1024,1366x768,1920x1080').split(',').map((s) => { const [w, h] = s.split('x').map(Number); return { width: w, height: h }; });
const themes = ['light', 'dark'];
const screens = ['activity', 'chat', 'teams', 'calendar', 'calls', 'files', 'apps', 'settings', 'call', 'call-share']
  .filter((name) => !process.env.ONLY || process.env.ONLY.split(',').includes(name));
const problems = [];
let measured = 0;

const measure = () => {
  const vw = window.innerWidth;
  const scrollsX = (a) => { const o = getComputedStyle(a).overflowX; return o === 'auto' || o === 'scroll' || o === 'hidden' || o === 'clip'; };
  const hidden = (e) => !!e.closest('[aria-hidden="true"], .ant-tooltip, .ant-popover, .ant-dropdown, .ant-select-dropdown');
  const past = [...document.querySelectorAll('body *')].filter((e) => {
    const r = e.getBoundingClientRect();
    if (r.width === 0 || r.height === 0 || r.right <= vw + 1 || hidden(e)) return false;
    for (let a = e.parentElement; a; a = a.parentElement) if (scrollsX(a) && a.getBoundingClientRect().right <= vw + 1) return false;
    return true;
  });
  // Text cut off: a button, link, tab or heading whose text is wider than its box and is not meant to end in "…".
  const cut = [...document.querySelectorAll('button, a, [role="tab"], h1, h2, h3, label')].filter((e) => {
    if (hidden(e) || e.clientWidth === 0) return false;
    const style = getComputedStyle(e);
    if (style.textOverflow === 'ellipsis' || style.overflowX === 'visible') return false;
    return e.scrollWidth > e.clientWidth + 1;
  });
  // The app bar's labels must be whole even though they end in "…" when squeezed (D137: the phone bar was cut to "Hoạt độ…").
  cut.push(...[...document.querySelectorAll('.bc-rail-label')].filter((e) => e.clientWidth > 0 && e.scrollWidth > e.clientWidth + 1));
  const name = (e) => `${e.tagName.toLowerCase()}.${String(e.className).split(' ')[0]}${e.textContent ? ` "${e.textContent.trim().slice(0, 24)}"` : ''}`;
  // A page or panel shoved sideways (scrolled although it is not meant to scroll: the phone's Files was once shifted left).
  const shoved = [document.scrollingElement, ...document.querySelectorAll('body *')].filter((e) => e && e.scrollLeft > 0 && !hidden(e)
    && !['auto', 'scroll'].includes(getComputedStyle(e).overflowX));
  return { scroll: document.documentElement.scrollWidth, width: vw, past: [...past, ...shoved].slice(0, 4).map(name), cut: cut.slice(0, 4).map(name) };
};

const browser = await chromium.launch();
for (const size of sizes) {
  for (const theme of themes) {
    const phone = size.width < 500;
    const context = await browser.newContext({ viewport: size, isMobile: phone, hasTouch: phone, colorScheme: theme });
    for (const screen of screens) {
      const p = await context.newPage();
      const call = screen.startsWith('call');
      await p.goto(base + (screen === 'call' ? '?call' : screen === 'call-share' ? '?call&share' : ''));
      await p.waitForTimeout(900);
      if (!call) {
        await p.locator('.preview-bar select').selectOption(theme).catch(() => undefined);
        if (screen === 'settings') await p.locator('.preview-bar a').first().click();
        else {
          const link = p.locator(`a.bc-rail-link[href="/${screen}"]`);
          if (await link.count()) await link.first().click();
          else {
            await p.locator('.bc-rail button').last().click().catch(() => undefined);
            await p.locator('.ant-dropdown-menu-item').filter({ hasText: new RegExp(screen, 'i') }).first().click({ timeout: 1500 })
              .catch(() => p.locator('.ant-dropdown-menu-item').nth(['calls', 'files', 'apps'].indexOf(screen)).click({ timeout: 1500 }).catch(() => undefined));
          }
        }
        await p.waitForTimeout(700);
      }
      const fit = await p.evaluate(measure);
      measured++;
      const label = `${screen} ${size.width}×${size.height} ${theme}`;
      const ok = fit.scroll <= fit.width && fit.past.length === 0 && fit.cut.length === 0;
      if (!ok) problems.push(label);
      console.log(`${ok ? 'ok  ' : 'FAIL'} ${label}${fit.scroll > fit.width ? ` scroll ${fit.scroll}>${fit.width}` : ''}${fit.past.length ? ` past: ${fit.past.join(', ')}` : ''}${fit.cut.length ? ` cut: ${fit.cut.join(', ')}` : ''}`);
      await p.screenshot({ path: `${dir}${screen}-${size.width}x${size.height}-${theme}.png` });
      await p.close();
    }
    await context.close();
  }
}
await browser.close();
console.log(`\n${measured} screens measured, ${problems.length} with problems`);
if (problems.length) process.exit(1);
