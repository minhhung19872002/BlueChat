// Phase 6 end-to-end (docs/00 D33/D34): the real web app, API, Gateway and media node in Compose with the test issuer.
// The labels are matched in English and Vietnamese (a tenant's language wins over the browser's).
// Alice and Bob sign in through the BFF, Alice video-calls Bob from their chat, Bob answers, both must see the other.
// Stack (beside a running dev stack, so on 59xxx ports): BC_WEB_HOST=localhost BC_WEB_HOSTS=localhost
//   BC_TEST_BLUEID_URL=http://host.docker.internal:58090 BC_DB_HOST_PORT=127.0.0.1:59432 BC_VALKEY_HOST_PORT=127.0.0.1:59379
//   BC_S3_HOST_PORT=127.0.0.1:59900 BC_MEDIA_PORT=50100 BC_HTTP_PORT=59080 BC_HTTPS_PORT=59443 BC_PUBLIC_PORT_SUFFIX=:59443
//   docker compose -p bluechat-e2e -f deploy/docker-compose.yml -f deploy/docker-compose.test.yml --env-file deploy/.env.dev up -d --build --wait
// Then:   node web-call.mjs   → out/web-call.json, exit 1 on failure.
// A real BlueID (docs/12 of BlueID): WEB_URL=http://localhost:5173 LOGIN_A=admin@acme.test LOGIN_B=ana.nguyen@acme.test
//   PASSWORD=… node web-call.mjs (signs in on the BlueID form; B is found in the people search by e-mail).
import { chromium } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';

const base = process.env.WEB_URL ?? 'https://localhost:59443';
const issuer = process.env.ISSUER_URL ?? 'http://host.docker.internal:58090';
const password = process.env.PASSWORD;
const [loginA, loginB] = [process.env.LOGIN_A ?? 'alice', process.env.LOGIN_B ?? 'bob'];
mkdirSync('out', { recursive: true });

const browser = await chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream',
  '--ignore-certificate-errors', '--host-resolver-rules=MAP host.docker.internal 127.0.0.1'] });

async function signIn(login) {
  const context = await browser.newContext({ ignoreHTTPSErrors: true, locale: 'en-US', permissions: ['microphone', 'camera'] });
  // The test issuer signs in whoever its test_login cookie names (no login form).
  await context.addCookies([{ name: 'test_login', value: login, url: issuer }]);
  const page = await context.newPage();
  page.on('console', (m) => { if (m.type() === 'error') console.log(`[${login}] ${m.text()}`); });
  await page.goto(base);
  await page.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).click();
  if (password) {
    // A real BlueID: its own sign-in form (e-mail, then password).
    await page.waitForURL((url) => url.origin !== new URL(base).origin, { timeout: 30000 });
    await page.locator('input[type=email], input[name=username], input[autocomplete=username]').first().fill(login);
    const secret = page.locator('input[type=password]');
    if (!(await secret.isVisible().catch(() => false))) { await page.keyboard.press('Enter'); await secret.waitFor(); }
    await secret.fill(password);
    await page.keyboard.press('Enter');
  }
  await page.waitForURL((url) => url.origin === new URL(base).origin && !url.pathname.startsWith('/signin'), { timeout: 30000 });
  await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
  // The shell fills the window (the Ant Design App wrapper once left it at its content height).
  const [shell, window] = await page.evaluate(() => [document.querySelector('.bc-shell').getBoundingClientRect().height, innerHeight]);
  if (Math.abs(shell - window) > 1) throw new Error(`shell ${shell}px high in a ${window}px window`);
  return page;
}

/** An API call from the page, with the session cookie and the CSRF header (D32). */
const api = (page, method, path, body) => page.evaluate(async ([m, p, b]) => {
  const res = await fetch(p, { method: m, headers: { 'Content-Type': 'application/json', 'X-BlueChat-Csrf': '1' }, body: b ? JSON.stringify(b) : undefined });
  return { status: res.status, body: await res.json().catch(() => null) };
}, [method, path, body]);

/** Remote tiles that show moving video (frames decoded), not the self view. */
const remoteVideo = (page) => page.evaluate(() => [...document.querySelectorAll('.bc-call-tile video')]
  .map((v) => ({ frames: v.getVideoPlaybackQuality?.().totalVideoFrames ?? 0, width: v.videoWidth })));

let ok = true;
const result = {};
try {
  const alice = await signIn(loginA);
  const bob = await signIn(loginB);
  const query = password ? loginB : 'Bob';
  const bobId = (await api(alice, 'GET', `/api/v1/people?q=${encodeURIComponent(query)}`)).body.data
    .find((p) => (password ? p.email === loginB : p.displayName.startsWith('Bob'))).userId;
  const chat = (await api(alice, 'POST', '/api/v1/chats/direct', { userId: bobId })).body.data.id;
  // A call left by an earlier run stays open for up to 30 s after it empties (D34); pressing call would join it.
  for (let i = 0; i < 45; i++) {
    const open = (await api(alice, 'GET', '/api/v1/calls?limit=5')).body.data.some((c) => c.conversationId === chat && c.state !== 2);
    if (!open) break;
    await alice.waitForTimeout(1000);
  }
  await alice.goto(`${base}/chat?c=${chat}`);
  await alice.getByRole('button', { name: /^(Video call|Gọi video)$/ }).click();

  const ringing = bob.getByRole('alertdialog');
  await ringing.waitFor({ timeout: 20000 });
  result.ringText = await ringing.textContent();
  await bob.getByRole('button', { name: /^(Answer with video|Nghe có video)$/ }).click();

  await alice.waitForTimeout(10000);
  result.alice = await remoteVideo(alice);
  result.bob = await remoteVideo(bob);
  result.aliceStatus = await alice.getByRole('status').first().textContent();
  for (const who of ['alice', 'bob']) {
    if (!result[who].some((v) => v.frames >= 60 && v.width > 0)) { ok = false; console.log(`${who}: no moving video from the other side`, JSON.stringify(result[who])); }
  }

  // Hanging up on both sides ends the call: within ~40 s the chat says "Call ended".
  await alice.getByRole('button', { name: /^(Leave the call|Rời cuộc gọi)$/ }).click();
  await bob.getByRole('button', { name: /^(Leave the call|Rời cuộc gọi)$/ }).click();
  // Ended (state 2) once the node reports the room empty; the sweep ends it after 30 s at most (docs/00 D34).
  let last;
  for (let i = 0; i < 45 && last?.state !== 2; i++) {
    await alice.waitForTimeout(1000);
    last = (await api(alice, 'GET', '/api/v1/calls?limit=1')).body.data[0];
  }
  result.history = last;
  if (last?.state !== 2 || last.durationSeconds == null) { ok = false; console.log('call did not end', JSON.stringify(last)); }
} catch (error) {
  ok = false;
  result.error = String(error);
  // The pages as they were, for the failure report (out/ is not committed).
  for (const [i, page] of browser.contexts().flatMap((c) => c.pages()).entries()) await page.screenshot({ path: `out/web-call-fail-${i}.png` }).catch(() => {});
  console.log(error);
} finally {
  writeFileSync('out/web-call.json', JSON.stringify(result, null, 2));
  await browser.close();
}
console.log(ok ? 'WEB CALL: PASS' : 'WEB CALL: FAIL');
process.exit(ok ? 0 : 1);
