// BlueID admin actions reaching BlueChat, on the host-run dev stack against BlueID dev, only in BlueID's test tenant `chattest`
// (made for BlueChat; never acme): revoke one session (the user, /me/v1), revoke all sessions, lock/unlock, delete/restore (the
// tenant admin, /admin/v1), suspend/resume the tenant (the dev operator, /admin/v1/platform). For each: the time from BlueID's answer
// to BlueChat refusing the affected browser (polling /api/v1/me every 50 ms), and that others are untouched.
//   WEB_URL=http://localhost:5173 PASSWORD=… OPERATOR_PASSWORD=… node identity-admin-blueid.mjs   → out/identity-admin.json
// Logins default to admin@ / nguoi1@ / nguoi2@chattest.blue.test and e2e-operator@blue.test (BlueID docs/12); the admin is never locked.
import { chromium } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';

const base = process.env.WEB_URL ?? 'http://localhost:5173';
const blueid = process.env.BLUEID_URL ?? 'https://id.blue.test:54443';
const tenant = process.env.TENANT_ID ?? '01a24ec3-cbfe-7374-be41-f7fb59fdcd42';
const domain = process.env.TENANT_DOMAIN ?? 'chattest.blue.test';
const [admin, one, two] = ['admin', 'nguoi1', 'nguoi2'].map((name) => `${name}@${domain}`);
const operator = process.env.OPERATOR ?? 'e2e-operator@blue.test';
const { PASSWORD: password, OPERATOR_PASSWORD: operatorPassword } = process.env;
if (!password || !operatorPassword) throw new Error('PASSWORD and OPERATOR_PASSWORD are required (BlueID dev test tenant and operator)');
mkdirSync('out', { recursive: true });
const results = [];
const step = (name, detail = '') => { results.push({ name, detail }); console.log(`ok  ${name} ${detail}`); };

const browser = await chromium.launch({ args: ['--ignore-certificate-errors'] });
const context = () => browser.newContext({ ignoreHTTPSErrors: true });

async function chatSignIn(login) {
  const page = await (await context()).newPage();
  await page.goto(base);
  await page.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).click();
  await page.waitForURL((url) => url.origin !== new URL(base).origin, { timeout: 30000 });
  await page.locator('#UserName').fill(login);
  await page.locator('#login-next').click();
  await page.locator('#Password').fill(password);
  await page.locator('#login-submit').click();
  await page.waitForURL((url) => url.origin === new URL(base).origin && !url.pathname.startsWith('/signin'), { timeout: 30000 });
  await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
  return page;
}

/** Signs in until BlueChat serves the person (each attempt is a full sign-in); milliseconds since `from`. */
async function chatSignInWhenServed(login, from) {
  for (;;) {
    const page = await chatSignIn(login).catch(() => null);
    if (page && (await me(page)) === 200) return Math.round(performance.now() - from);
    if (performance.now() - from > 30000) throw new Error(`${login} not served 30 s after the tenant resumed`);
    await page?.context().close();
  }
}

async function portal(login, secret = password) {
  const page = await (await context()).newPage();
  await page.goto(`${blueid}/login?fresh=true`);
  await page.locator('#UserName').fill(login);
  await page.locator('#login-next').click();
  await page.locator('#Password').fill(secret);
  await page.locator('#login-submit').click();
  await page.waitForURL('**/portal/**', { timeout: 30000 });
  return page;
}

const call = (page, method, path, body = null) => page.evaluate(async ([m, p, b]) => {
  const r = await fetch(p, { method: m, headers: { 'Content-Type': 'application/json', 'X-BlueID-CSRF': '1' }, body: b === null ? undefined : JSON.stringify(b) });
  return { status: r.status, body: await r.text() };
}, [method, path, body]);

async function must(page, method, path, body) {
  const answer = await call(page, method, path, body);
  if (answer.status >= 300) throw new Error(`${method} ${path}: ${answer.status} ${answer.body.slice(0, 200)}`);
  return answer.body ? JSON.parse(answer.body) : null;
}

const me = (page) => page.evaluate(async () => (await fetch('/api/v1/me')).status);

/** Milliseconds until BlueChat refuses this browser (401), at most 15 s. */
async function refusedAfter(page, from) {
  while (performance.now() - from < 15000) {
    if ((await me(page)) === 401) return Math.round(performance.now() - from);
    await page.waitForTimeout(50);
  }

  throw new Error('BlueChat still answers 200 after 15 s');
}

async function stillServed(page, who) {
  if ((await me(page)) !== 200) throw new Error(`${who} was refused too`);
}


let failed = null;
try {
  const boss = await portal(admin);
  // BlueID ids of nguoi1 and nguoi2 (the test tenant's, from BlueID's session that made it).
  const ids = { one: process.env.USER1_ID ?? '01a24ec4-0bbf-7fb1-bfe7-3601fedd2dbf', two: process.env.USER2_ID ?? '01a24ec4-0d03-75c1-af80-83e21767f7ab' };

  // A clean start: earlier runs may have left nguoi1 signed in somewhere.
  await must(boss, 'POST', `/admin/v1/users/${ids.one}/revoke-sessions`);
  // A revocation covers tokens issued up to its time, and iat counts whole seconds: a token from the same second is refused too.
  await boss.waitForTimeout(1500);

  // 1. One session, revoked by its owner in BlueID's portal: only that browser is refused.
  const phone = await chatSignIn(one);
  const laptop = await chatSignIn(one);
  const other = await chatSignIn(two);
  const self = await portal(one);
  const sessions = (await must(self, 'GET', '/me/v1/sessions')).data.filter((s) => !s.current).sort((a, b) => a.createdAt.localeCompare(b.createdAt));
  if (sessions.length !== 2) throw new Error(`expected the two BlueChat sessions, got ${sessions.length}`);
  let at = performance.now();
  // The phone signed in first.
  await must(self, 'DELETE', `/me/v1/sessions/${sessions[0].id}`);
  const oneSession = await refusedAfter(phone, at);
  await stillServed(laptop, 'the other device');
  await stillServed(other, 'another person');
  step('revoke one session', `phone refused after ${oneSession} ms; laptop and others kept`);

  // 2. Every session of a person, by the admin.
  at = performance.now();
  await must(boss, 'POST', `/admin/v1/users/${ids.one}/revoke-sessions`);
  step('revoke all sessions', `refused after ${await refusedAfter(laptop, at)} ms; others kept`);
  await stillServed(other, 'another person');

  // 3. Lock, then unlock: a new sign-in works again.
  at = performance.now();
  await must(boss, 'POST', `/admin/v1/users/${ids.two}/disable`);
  const locked = await refusedAfter(other, at);
  await must(boss, 'POST', `/admin/v1/users/${ids.two}/enable`);
  const back = await chatSignIn(two);
  await stillServed(back, 'the unlocked person');
  step('lock and unlock', `refused after ${locked} ms; signs in again after unlocking`);

  // 4. Delete, then restore.
  at = performance.now();
  await must(boss, 'DELETE', `/admin/v1/users/${ids.two}`);
  const deleted = await refusedAfter(back, at);
  await must(boss, 'POST', `/admin/v1/users/${ids.two}/restore`);
  const restored = await chatSignIn(two);
  await stillServed(restored, 'the restored person');
  step('delete and restore', `refused after ${deleted} ms; signs in again after restoring`);

  // 5. The tenant suspended by the platform operator: everyone of it is refused; resumed: sign-in works.
  const first = await chatSignIn(one);
  const op = await portal(operator, operatorPassword);
  at = performance.now();
  await must(op, 'POST', `/admin/v1/platform/tenants/${tenant}/suspend`, { reason: 'BlueChat acceptance' });
  try {
    const a = await refusedAfter(first, at);
    const b = await refusedAfter(restored, at);
    step('tenant suspended', `both refused after ${a} / ${b} ms`);
  } finally {
    at = performance.now();
    await must(op, 'POST', `/admin/v1/platform/tenants/${tenant}/resume`);
  }

  // BlueID answers "resumed" before its tenant.resumed event reaches BlueChat: a sign-in in that gap is still refused, so
  // the time until BlueChat lets the tenant in again is measured (asking /api/v1/me with a token issued after the resume).
  const again = await chatSignInWhenServed(one, at);
  step('tenant resumed', `sign-in works ${again} ms after BlueID's answer`);
} catch (error) {
  failed = String(error?.stack ?? error);
  console.error(failed);
} finally {
  writeFileSync('out/identity-admin.json', JSON.stringify({ at: new Date().toISOString(), base, tenant, results, failed }, null, 2));
  await browser.close();
}

process.exit(failed ? 1 : 0);
