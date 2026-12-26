// In a call without a microphone (BUG-335), in the real web client against the real media node: permission refused, no devices at all, and
// then the microphone allowed in the middle of the meeting, its sound measured where the other person hears it. For people with an account
// (the screen before joining, and a call joined directly) and for a guest (the guest page, its API answered here with the lab's ticket).
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   and   cd web && npx vite --port 5391   then: node web-nodevices-lab.mjs
// CALL_URL, WEB_URL and CHROMIUM (a browser to use instead of Playwright's own) may be given; SHOTS=<folder> keeps pictures.
import { chromium } from 'playwright';
import { randomUUID } from 'node:crypto';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const origin = new URL(web).origin;
const signal = lab.replace(/^http/, 'ws') + 'media/ws';
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const browsers = [];

/** A browser with made-up devices or none; what a page may use is asked of the context, so nothing is allowed until it is granted. */
async function open(devices, viewport = { width: 1366, height: 768 }) {
  const browser = await chromium.launch({ ...(process.env.CHROMIUM ? { executablePath: process.env.CHROMIUM } : {}),
    args: ['--autoplay-policy=no-user-gesture-required', ...(devices ? ['--use-fake-device-for-media-stream'] : [])] });
  browsers.push(browser);
  const context = await browser.newContext({ locale: 'en-US', viewport });
  return { context, page: await context.newPage() };
}
const ticketFor = async (call, name) => await (await fetch(`${lab}ticket?call=${call}&name=${name}&perm=moderate`)).json();
async function go({ page }, call, name, more = '') {
  const { ticket, participant } = await ticketFor(call, name);
  page.on('pageerror', (e) => console.log(`[${name}] ${e.message}`));
  await page.goto(`${web}preview.html?lab&signal=${encodeURIComponent(signal)}&ticket=${encodeURIComponent(ticket)}&participant=${participant}&role=0&call=${call}&name=${name}&perm=moderate&lab-url=${encodeURIComponent(lab)}${more}`);
}
const until = (page, fn, ms = 20000) => page.waitForFunction(fn, undefined, { timeout: ms }).then(() => true, () => false);
const connected = (page) => until(page, () => window.labConnection?.snapshot.state === 'connected' && window.labConnection.snapshot.participants.length === 1, 40000);
/** The loudest sound in what the page receives, over some seconds (the made-up microphone beeps once a second). */
const heard = (page) => page.evaluate(async () => {
  const context = new AudioContext();
  await context.resume();
  const analysers = window.labConnection.snapshot.audio.map((track) => {
    const analyser = context.createAnalyser();
    context.createMediaStreamSource(new MediaStream([track])).connect(analyser);
    return analyser;
  });
  let peak = 0;
  const samples = new Float32Array(2048);
  for (const end = Date.now() + 4000; Date.now() < end;) {
    for (const analyser of analysers) { analyser.getFloatTimeDomainData(samples); for (const v of samples) peak = Math.max(peak, Math.abs(v)); }
    await new Promise((done) => setTimeout(done, 20));
  }
  await context.close();
  return +peak.toFixed(3);
});
const shot = async (page, name) => { if (process.env.SHOTS) await page.screenshot({ path: `${process.env.SHOTS}/${name}.png` }); };
const micButton = (page) => page.locator('.bc-call-controls > button').first();
const alert = (page) => page.locator('.bc-call-trouble');
const video = (page) => until(page, () => (document.querySelector('.bc-call-tile video')?.videoWidth ?? 0) > 0);

async function scene(title, how) {
  console.log(`-- ${title}`);
  const call = randomUUID();
  const bob = await open(true);
  await bob.context.grantPermissions(['microphone', 'camera'], { origin });
  await go(bob, call, 'Bob');
  await how(call, bob.page);
  while (browsers.length) await browsers.pop().close();
}

/** Allowed in the middle of the call: the microphone, then the camera, on the same connection. */
async function allowNow(ann, bob, name) {
  check(await heard(bob) < 0.01, 'Bob hears nothing yet');
  check(await heard(ann.page) > 0.02, `${name} hears Bob`);
  check(await bob.evaluate(() => Object.values(window.labConnection.snapshot.states).some((s) => s.mic === false)), `Bob sees ${name}'s microphone is off`);
  await micButton(ann.page).click();
  check(await alert(ann.page).waitFor({ timeout: 5000 }).then(() => true, () => false), 'turning it on while still refused says why');
  await ann.page.evaluate(() => { window.firstPeer = window.labConnection?.pc; });
  await ann.context.grantPermissions(['microphone', 'camera'], { origin });
  await micButton(ann.page).click();
  const sound = await heard(bob);
  check(sound > 0.02, `once allowed, Bob hears ${name} (${sound})`);
  check(await alert(ann.page).count() === 0, 'and the notice is gone');
  await ann.page.keyboard.press('Control+Shift+O');
  check(await video(bob), `Bob sees ${name}'s camera once it is on`);
  if (name !== 'the guest') check(await ann.page.evaluate(() => window.firstPeer === window.labConnection.pc && window.labConnection.snapshot.state === 'connected'), 'without joining again');
  await ann.page.keyboard.press('Control+Shift+M');
  await ann.page.waitForTimeout(1500);
  check(await heard(bob) < 0.01, 'muted again, Bob hears nothing');
}

try {
  await scene('permission refused, joined directly', async (call, bob) => {
    const ann = await open(true);
    await go(ann, call, 'Ann');
    check(await connected(ann.page), 'Ann is in the call');
    check(await alert(ann.page).count() === 1, 'and is told why nobody hears her');
    await shot(ann.page, 'refused-1366');
    await ann.page.setViewportSize({ width: 375, height: 812 });
    await shot(ann.page, 'refused-375');
    await ann.page.setViewportSize({ width: 1366, height: 768 });
    await alert(ann.page).locator('button').last().click();
    await allowNow(ann, bob, 'Ann');
  });

  await scene('no devices at all, through the screen before joining', async (call, bob) => {
    const ann = await open(false);
    await ann.context.grantPermissions(['microphone', 'camera'], { origin });
    await go(ann, call, 'Ann', '&prejoin');
    await alert(ann.page).waitFor();
    await shot(ann.page, 'missing-prejoin-1366');
    await ann.page.setViewportSize({ width: 375, height: 812 });
    await shot(ann.page, 'missing-prejoin-375');
    await ann.page.setViewportSize({ width: 1366, height: 768 });
    await ann.page.locator('.bc-prejoin .bc-primary').click();
    check(await connected(ann.page), 'Ann joins to listen');
    check(await heard(ann.page) > 0.02, 'Ann hears Bob');
    check(await video(ann.page), 'Ann sees Bob');
    check(await heard(bob) < 0.01, 'Bob hears nothing');
  });

  await scene('Don\'t use audio with the camera off', async (call, bob) => {
    const ann = await open(true);
    await ann.page.addInitScript(() => {
      window.asked = [];
      const real = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices);
      navigator.mediaDevices.getUserMedia = (c) => { window.asked.push({ audio: !!c.audio, video: !!c.video }); return real(c); };
    });
    await ann.context.grantPermissions(['microphone', 'camera'], { origin });
    await go(ann, call, 'Ann', '&prejoin');
    await ann.page.locator('.bc-prejoin video').waitFor();
    await ann.page.locator('input[name=bc-prejoin-audio]').nth(1).check();
    const before = await ann.page.evaluate(() => window.asked.length);
    await ann.page.locator('.bc-call-controls button').nth(1).click();
    await ann.page.locator('.bc-prejoin .bc-primary').click();
    check(await connected(ann.page), 'Ann joins');
    check(await ann.page.evaluate((n) => window.asked.length === n && window.labConnection.localStream.getTracks().length === 0, before), 'nothing more is asked for and nothing is open');
    await micButton(ann.page).click();
    check(await heard(bob) > 0.02, 'unmuting opens the microphone: Bob hears her');
    // Noise suppression in the call (T-990).
    const suppressed = () => ann.page.evaluate(() => window.labConnection.localStream.getAudioTracks()[0].getSettings().noiseSuppression);
    check(await suppressed() === true, 'noise suppression is on');
    await ann.page.locator('.bc-call-device-toggle').first().click();
    await ann.page.locator('.bc-call-device-menu input[type=checkbox]').first().uncheck();
    await ann.page.waitForTimeout(1500);
    check(await suppressed() === false, 'and off once turned off in the call');
    await shot(ann.page, 'sound-menu');
    check(await heard(bob) > 0.02, 'Bob still hears her');
  });

  await scene('a guest whose permission is refused', async (call, bob) => {
    const guest = await open(true);
    const { ticket, participant } = await ticketFor(call, 'Vy');
    await guest.page.route('**/api/v1/guest/**', (route) => route.fulfill({ contentType: 'application/json', body: JSON.stringify({ data: { pass: 'p', state: 2, title: 'Open day', survey: false,
      ticket: { callId: call, ticket, signalUrl: signal, participant, expiresAt: '', role: 2, permissions: 31, meetingId: null } } }) }));
    await guest.page.goto(`${web}preview.html?guest`);
    await guest.page.locator('.bc-guest input').first().fill('Vy');
    await guest.page.locator('.bc-guest input').nth(1).fill('abc123');
    await guest.page.locator('.bc-guest .bc-primary').click();
    await alert(guest.page).waitFor();
    await shot(guest.page, 'guest-prejoin-1366');
    await guest.page.locator('.bc-prejoin .bc-primary').click();
    check(await until(bob, () => window.labConnection.snapshot.participants.length === 1), 'the guest is in the call');
    await guest.page.waitForTimeout(1500);
    // The guest page keeps its connection to itself: what Bob gets is measured.
    check(await heard(bob) < 0.01, 'Bob hears nothing yet');
    await guest.context.grantPermissions(['microphone', 'camera'], { origin });
    await micButton(guest.page).click();
    const sound = await heard(bob);
    check(sound > 0.02, `once allowed, Bob hears the guest (${sound})`);
    await guest.page.keyboard.press('Control+Shift+O');
    check(await video(bob), 'Bob sees the guest\'s camera once it is on');
  });
} finally {
  for (const browser of browsers) await browser.close();
}
console.log(problems.length ? `${problems.length} problem(s)` : 'all good');
process.exit(problems.length ? 1 : 0);
