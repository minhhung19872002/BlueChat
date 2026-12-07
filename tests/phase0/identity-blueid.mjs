// BlueID sign-in acceptance on the host-run dev stack against BlueID dev (CLAUDE.md "Sign in through BlueID dev", docs/06 P14-ID):
// sign-in through BlueID and its time, the BFF session (only __Host-bc.session in the browser, no token), a second device,
// sign-out of one device ending its BlueID session (the next sign-in asks for the password again) while the other device stays.
//   WEB_URL=http://localhost:5173 LOGIN=ana.wang@acme.test PASSWORD=… node identity-blueid.mjs
// → out/identity.json; exit 1 on failure. Touches only the signing-in user's own sessions.
import { chromium } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';

const base = process.env.WEB_URL ?? 'http://localhost:5173';
const login = process.env.LOGIN ?? 'ana.wang@acme.test';
const password = process.env.PASSWORD;
if (!password) throw new Error('PASSWORD is required (BlueID dev sample password)');
mkdirSync('out', { recursive: true });
const results = [];
const step = (name, detail = '') => { results.push({ name, detail }); console.log(`ok  ${name} ${detail}`); };

const browser = await chromium.launch({ args: ['--ignore-certificate-errors'] });
const device = async () => (await browser.newContext({ ignoreHTTPSErrors: true })).newPage();

/** Signs in through BlueID; returns whether BlueID asked for the password and the time from the click to the app. */
async function signIn(page) {
  await page.goto(base);
  const started = performance.now();
  await page.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).click();
  await page.waitForURL((url) => url.origin !== new URL(base).origin, { timeout: 30000 });
  const name = page.locator('input[type=email], input[name=username], input[autocomplete=username]').first();
  let asked = false;
  if (await name.isVisible({ timeout: 5000 }).catch(() => false)) {
    asked = true;
    await name.fill(login);
    const secret = page.locator('input[type=password]');
    if (!(await secret.isVisible().catch(() => false))) { await page.keyboard.press('Enter'); await secret.waitFor(); }
    await secret.fill(password);
    await page.keyboard.press('Enter');
  }

  await page.waitForURL((url) => url.origin === new URL(base).origin && !url.pathname.startsWith('/signin'), { timeout: 30000 });
  await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
  return { asked, ms: Math.round(performance.now() - started) };
}

const session = (page) => page.evaluate(async () => (await (await fetch('/auth/session')).json()).signedIn);
const me = (page) => page.evaluate(async () => (await fetch('/api/v1/me')).status);

let failed = null;
try {
  const laptop = await device();
  const first = await signIn(laptop);
  if (!first.asked) throw new Error('a new browser should be asked for the password');
  if ((await me(laptop)) !== 200) throw new Error('/api/v1/me after sign-in');
  step('sign-in', `${first.ms} ms from the button to the app`);

  // BFF (docs/00 D32): the browser keeps one HttpOnly cookie and no token in storage.
  const cookies = await laptop.context().cookies(base);
  const ours = cookies.filter((c) => c.name.startsWith('__Host-bc'));
  if (ours.length !== 1 || !ours[0].httpOnly || !ours[0].secure && !base.startsWith('http://localhost')) throw new Error(`cookies: ${JSON.stringify(ours.map((c) => c.name))}`);
  const stored = await laptop.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }));
  if (/eyJ[\w-]+\.[\w-]+\./.test(stored)) throw new Error('a token is in web storage');
  step('bff session', `${ours[0].name}, HttpOnly, no token in storage`);

  const phone = await device();
  const second = await signIn(phone);
  step('second device', `${second.ms} ms`);

  // Sign out on the laptop (the app's form POST): BlueChat's session and BlueID's go, the phone stays.
  const out = performance.now();
  await laptop.evaluate(() => { const form = document.createElement('form'); form.method = 'POST'; form.action = '/auth/signout'; document.body.append(form); form.submit(); });
  await laptop.waitForURL((url) => url.origin === new URL(base).origin, { timeout: 30000 });
  await laptop.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).waitFor({ timeout: 30000 });
  if (await session(laptop)) throw new Error('still signed in after sign-out');
  if ((await me(laptop)) !== 401) throw new Error('/api/v1/me after sign-out');
  step('sign-out', `${Math.round(performance.now() - out)} ms back to the sign-in page; API answers 401`);
  if ((await me(phone)) !== 200) throw new Error('the other device was signed out too');
  step('other device kept');

  const again = await signIn(laptop);
  if (!again.asked) throw new Error('BlueID did not ask for the password again: its session survived sign-out');
  step('sign-in again', `password asked (BlueID session ended), ${again.ms} ms`);
} catch (error) {
  failed = String(error?.stack ?? error);
  console.error(failed);
} finally {
  writeFileSync('out/identity.json', JSON.stringify({ at: new Date().toISOString(), base, login, results, failed }, null, 2));
  await browser.close();
}

process.exit(failed ? 1 : 0);
