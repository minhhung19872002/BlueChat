// Shared harness for the Teams-parity acceptance runs (docs/doi-chieu-teams.md "Đang làm" → "Xong"): real browsers (headless Chromium)
// against the host-run dev stack signed in through BlueID dev (CLAUDE.md "Sign in through BlueID dev"), at 1366×768 and 375×812, checking
// that nothing scrolls sideways. Each group file exports `rows` (T-ids with a check per row) and runs them at both sizes.
//   WEB_URL=http://localhost:5173 PASSWORD=… node accept/<group>.mjs  → accept/out/<group>.json and screenshots (deviceScaleFactor 1)
// Without a BlueID: TEST_ISSUER=http://127.0.0.1:5190 signs in through tools/TestBlueIdRunner instead (its people of acme.test; no
// PASSWORD, and the groups that use BlueID's own portal cannot run). BC_CHROMIUM names an already installed Chromium.
import { chromium } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

export const base = process.env.WEB_URL ?? 'http://localhost:5173';
export const password = process.env.PASSWORD;
export const testIssuer = process.env.TEST_ISSUER;
if (!password && !testIssuer) throw new Error('PASSWORD is required (BlueID dev sample password, BlueID docs/12 section 5)');
export const outDir = fileURLToPath(new URL('./out/', import.meta.url));
mkdirSync(outDir, { recursive: true });
export const sizes = [{ name: 'laptop', width: 1366, height: 768 }, { name: 'phone', width: 375, height: 812 }];

/** A 10-second 300 Hz tone (16-bit mono 16 kHz WAV) in out/, which Chromium loops as the fake microphone. */
function steadyTone() {
  const rate = 16000, samples = rate * 10, data = Buffer.alloc(44 + samples * 2);
  data.write('RIFF', 0); data.writeUInt32LE(36 + samples * 2, 4); data.write('WAVEfmt ', 8);
  data.writeUInt32LE(16, 16); data.writeUInt16LE(1, 20); data.writeUInt16LE(1, 22); data.writeUInt32LE(rate, 24);
  data.writeUInt32LE(rate * 2, 28); data.writeUInt16LE(2, 32); data.writeUInt16LE(16, 34); data.write('data', 36); data.writeUInt32LE(samples * 2, 40);
  for (let i = 0; i < samples; i++) data.writeInt16LE(Math.round(Math.sin((2 * Math.PI * 300 * i) / rate) * 12000), 44 + i * 2);
  const file = `${outDir}steady-tone.wav`;
  writeFileSync(file, data);
  return file;
}

let browser;
export async function launch() {
  // BlueID dev serves a certificate from its own Caddy CA.
  // Fake camera and microphone (a test pattern and a tone), and screen sharing without a picker, for the call groups.
  // FAKE_VOICE=1: the microphone hears a steady tone instead of Chromium's short beeps, long enough to count as speech.
  const voice = process.env.FAKE_VOICE === '1' ? [`--use-file-for-fake-audio-capture=${steadyTone()}`] : [];
  browser ??= await chromium.launch({ headless: true, executablePath: process.env.BC_CHROMIUM, args: ['--ignore-certificate-errors', '--use-fake-device-for-media-stream',
    '--use-fake-ui-for-media-stream', '--auto-select-desktop-capture-source=Entire screen', '--autoplay-policy=no-user-gesture-required', ...voice] });
  return browser;
}

export const blueIdUrl = process.env.BLUEID_URL ?? 'https://id.blue.test:54443';
/** BlueChat's resource in BlueID dev (its id, for app roles and pre-authorization). */
export const chatResourceId = '01a210db-d7fe-7263-b984-3101c2c793cd';

/** Signs `login` in to BlueID dev's admin portal and runs `work(arg)` in its page (fetch with the portal's session). */
export async function blueIdPortal(login, work, arg) {
  const context = await (await launch()).newContext({ ignoreHTTPSErrors: true });
  try {
    const page = await context.newPage();
    await page.goto(`${blueIdUrl}/login?fresh=true`);
    await page.locator('#UserName').fill(login);
    await page.locator('#login-next').click();
    await page.locator('#Password').fill(password);
    await page.locator('#login-submit').click();
    await page.waitForURL('**/portal/**', { timeout: 30000 });
    return await page.evaluate(work, arg);
  } finally {
    await context.close();
  }
}

/** Signs in through BlueID dev and returns a page on the web app. */
export async function signIn(login, size = sizes[0]) {
  const context = await (await launch()).newContext({ viewport: { width: size.width, height: size.height }, deviceScaleFactor: 1,
    hasTouch: size.width < 600, isMobile: size.width < 600, ignoreHTTPSErrors: true, locale: 'vi-VN', permissions: ['microphone', 'camera'] });
  // The test issuer has no login form: its cookie names who signs in.
  if (testIssuer) await context.addCookies([{ name: 'test_login', value: encodeURIComponent(login), url: testIssuer }]);
  const page = await context.newPage();
  await page.goto(base);
  await page.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).click();
  if (testIssuer) {
    await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
    // The groups read the Vietnamese screens and hours, which acme's people have in BlueID dev.
    const settings = (await api(page, 'GET', '/api/v1/me/settings')).body.data;
    if (settings.language !== 'vi' || settings.timeZone !== 'Asia/Ho_Chi_Minh') {
      await api(page, 'PUT', '/api/v1/me/settings', { ...settings, language: 'vi', timeZone: 'Asia/Ho_Chi_Minh' });
      await page.reload();
      await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
    }
    return page;
  }
  await page.waitForURL((url) => url.origin !== new URL(base).origin, { timeout: 30000 });
  await page.locator('input[type=email], input[name=username], input[autocomplete=username]').first().fill(login);
  const secret = page.locator('input[type=password]');
  if (!(await secret.isVisible().catch(() => false))) { await page.keyboard.press('Enter'); await secret.waitFor(); }
  await secret.fill(password);
  await page.keyboard.press('Enter');
  await page.waitForURL((url) => url.origin === new URL(base).origin && !url.pathname.startsWith('/signin'), { timeout: 30000 })
    .catch(async (error) => {
      await page.screenshot({ path: `${outDir}signin-${login.split('@')[0]}-${size.width}.png` });
      throw new Error(`${login} stayed at ${page.url()}`, { cause: error });
    });
  await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
  return page;
}

/** The API through the page's own session (BFF cookie + CSRF header), for setting up and reading back what the screen did. */
export const api = (page, method, path, body) => page.evaluate(async ([m, p, b]) => {
  const res = await fetch(p, { method: m, headers: { 'Content-Type': 'application/json', 'X-BlueChat-Csrf': '1' }, body: b ? JSON.stringify(b) : undefined });
  return { status: res.status, body: await res.json().catch(() => null) };
}, [method, path, body]);

/** Waits until `probe()` returns something truthy (checked every 300 ms), or fails with `what`. */
export async function until(probe, what, timeout = 15000) {
  const end = Date.now() + timeout;
  for (;;) {
    const value = await probe();
    if (value) return value;
    if (Date.now() > end) throw new Error(`timed out: ${what}`);
    await new Promise((r) => setTimeout(r, 300));
  }
}

/** Empties the drafts an earlier run left on the server, so no chat opens with old text in its compose box. */
export async function clearDrafts(page) {
  for (const d of (await api(page, 'GET', '/api/v1/chats/drafts')).body?.data ?? []) {
    await api(page, 'PUT', `/api/v1/chats/${d.conversationId}/draft`, { text: '', html: null, importance: 0, revision: (d.revision ?? 0) + 1, device: 'accept' });
  }
}

/** Nothing is past the screen's right edge, unless inside something that scrolls or clips (as layout-sizes.mjs). */
export async function fits(page) {
  // The size's own width: on a phone (isMobile) a page wider than the screen widens innerWidth with it and zooms out,
  // so innerWidth would hide the overflow (BUG-106).
  return page.evaluate((width) => {
    const wide = [...document.querySelectorAll('body *')].filter((e) => {
      const r = e.getBoundingClientRect();
      if (r.width === 0 || r.right <= width + 1) return false;
      for (let a = e.parentElement; a; a = a.parentElement) {
        const o = getComputedStyle(a).overflowX;
        if ((o === 'auto' || o === 'scroll' || o === 'hidden') && a.getBoundingClientRect().right <= width + 1) return false;
      }
      return !e.closest('[aria-hidden="true"]');
    }).slice(0, 3).map((e) => e.className || e.tagName);
    return { ok: document.documentElement.scrollWidth <= width && window.innerWidth <= width && wide.length === 0, scroll: document.documentElement.scrollWidth,
      width, inner: window.innerWidth, wide };
  }, page.viewportSize().width);
}

/**
 * Runs a group: for each size, `setup(size)` once, then every row's check in order. A row passes when its check passes at both sizes and
 * the page fits after it. Writes out/<group>.json; exits 1 if any row failed.
 */
export async function runGroup(group, setup, rows, { only } = {}) {
  const results = Object.fromEntries(rows.map((r) => [r.id, { id: r.id, title: r.title, sizes: {} }]));
  // SIZE=phone (or laptop) reruns one size only.
  for (const size of sizes.filter((s) => !process.env.SIZE || s.name === process.env.SIZE)) {
    const ctx = await setup(size);
    for (const row of rows) {
      if (only && !only.includes(row.id)) continue;
      if (row.sizes && !row.sizes.includes(size.name)) continue;
      const result = results[row.id];
      try {
        const page = await row.check(ctx, size);
        const target = page ?? ctx.page;
        const fit = await fits(target);
        if (!fit.ok) throw new Error(`sideways scroll ${fit.scroll} > ${fit.width} (${fit.wide.join(', ')})`);
        if (row.shot) await target.screenshot({ path: `${outDir}${group}-${row.id}-${size.name}.png` });
        result.sizes[size.name] = 'ok';
        console.log(`ok   ${row.id} ${size.name} ${row.title}`);
      } catch (error) {
        // The first line of the group's own file in the stack says which step failed.
        const where = String(error?.stack ?? '').split('\n').find((line) => line.includes(`${group}.mjs`))?.match(/:(\d+):\d+\)?$/)?.[1];
        result.sizes[size.name] = `${String(error?.message ?? error).split('\n')[0].slice(0, 300)}${where ? ` (line ${where})` : ''}`;
        console.log(`FAIL ${row.id} ${size.name} ${row.title}: ${result.sizes[size.name]}`);
        await (ctx.page)?.screenshot({ path: `${outDir}${group}-${row.id}-${size.name}-fail.png` }).catch(() => undefined);
        // The other people's screens too: the step often fails on one of them.
        for (const [who, other] of Object.entries(ctx)) if (other && other !== ctx.page && typeof other.screenshot === 'function') {
          await other.screenshot({ path: `${outDir}${group}-${row.id}-${size.name}-fail-${who}.png` }).catch(() => undefined);
        }
      }
    }
    await ctx.close?.();
  }
  const list = Object.values(results);
  writeFileSync(`${outDir}${group}.json`, JSON.stringify(list, null, 2));
  await browser?.close();
  // A row passes only when it ran and passed at every size it runs at; a row left out (ONLY) is not counted as passed.
  const passed = list.filter((r) => Object.keys(r.sizes).length > 0 && Object.values(r.sizes).every((v) => v === 'ok'));
  const failed = list.filter((r) => Object.values(r.sizes).some((v) => v !== 'ok'));
  console.log(`${group}: ${passed.length}/${list.length} rows ok${failed.length ? `, failed: ${failed.map((r) => r.id).join(' ')}` : ''}`);
  process.exitCode = failed.length ? 1 : 0;
  return list;
}
