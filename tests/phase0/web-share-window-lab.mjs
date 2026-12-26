// Shared content in its own window (T-984): the real web client (web/preview/LabCall.tsx) in Chromium against the real media node.
// The new window must play moving video at the shared size, with no second connection and no second stream, and the content must come
// back when the window closes, the share ends or the page is reloaded; two people sharing and a reconnection keep working.
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   and   cd web && npx vite --port 5391   then: node web-share-window-lab.mjs
// CHROMIUM=<path> uses that browser instead of Playwright's own.
import { chromium } from 'playwright';
import { randomUUID } from 'node:crypto';
import { mkdirSync } from 'node:fs';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const call = randomUUID();
const out = new URL('./out/', import.meta.url);
mkdirSync(out, { recursive: true });
const launch = () => chromium.launch({ ...(process.env.CHROMIUM ? { executablePath: process.env.CHROMIUM } : {}),
  args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'] });
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const wait = (page, fn, arg, ms = 20000) => page.waitForFunction(fn, arg, { timeout: ms }).then(() => true, () => false);

/** The lab page shares a drawn canvas, 960 pixels wide, that changes all the time. */
const SHARED_WIDTH = 960;
const sharers = await launch(), viewers = await launch();
/** `perm` together: may share beside someone else (T-959); without it, sharing takes over from whoever shares. */
async function sharer(name, perm = '') {
  const page = await sharers.newPage();
  await page.goto(`${lab}?call=${call}&name=${name}&tiles=1&w=320&share=1&perm=${perm}`);
  await page.waitForFunction(() => typeof window.callResult === 'function', null, { timeout: 30000 });
  return page;
}

const play = (page, selector) => page.evaluate((s) => {
  const video = document.querySelector(s);
  return video ? { frames: video.getVideoPlaybackQuality().totalVideoFrames, width: video.videoWidth } : { frames: 0, width: 0 };
}, selector);
async function moves(page, selector, what) {
  await wait(page, (s) => (document.querySelector(s)?.videoWidth ?? 0) > 0, selector);
  const before = await play(page, selector);
  await page.waitForTimeout(3000);
  const after = await play(page, selector);
  check(after.frames > before.frames + 10 && after.width === SHARED_WIDTH, `${what}: ${after.frames - before.frames} frames in 3 s, ${after.width} wide`);
}
const inside = '.bc-share-window-main video', here = '.bc-call-screen video';
/** Video streams the node sends to the viewer, and the peer connections the page ever made. */
async function received(page) {
  const read = () => page.evaluate(async () => { const all = {}; (await window.labConnection.pc.getStats()).forEach((r) => { if (r.type === 'inbound-rtp' && r.kind === 'video') all[r.ssrc] = r.packetsReceived; }); return all; });
  const before = await read();
  await page.waitForTimeout(3000);
  const after = await read();
  return { streams: Object.keys(after).filter((ssrc) => after[ssrc] > (before[ssrc] ?? 0)).length, connections: await page.evaluate(() => window.madeConnections) };
}
const openButton = (page) => page.locator('.bc-call-screen-window');
async function openWindow(page, button = openButton(page).first()) {
  const [child] = await Promise.all([page.waitForEvent('popup'), button.click()]);
  child.on('pageerror', (e) => check(false, `error in the window: ${e.message}`));
  await child.waitForSelector('.bc-share-window-main');
  return child;
}
const closes = (child) => (child.isClosed() ? Promise.resolve(true) : child.waitForEvent('close', { timeout: 10000 }).then(() => true, () => false));

try {
  const ann = await sharer('Ann', 'together');
  const { ticket, participant } = await (await fetch(`${lab}ticket?call=${call}&name=Bob&perm=`)).json();
  const bob = await (await viewers.newContext({ locale: 'en-US', viewport: { width: 1366, height: 768 } })).newPage();
  await bob.addInitScript(() => {
    window.madeConnections = 0;
    const Real = window.RTCPeerConnection;
    window.RTCPeerConnection = class extends Real { constructor(...a) { super(...a); window.madeConnections++; } };
  });
  bob.on('pageerror', (e) => check(false, `error in the meeting window: ${e.message}`));
  await bob.goto(`${web}preview.html?lab&signal=${encodeURIComponent(lab.replace(/^http/, 'ws') + 'media/ws')}&ticket=${encodeURIComponent(ticket)}&participant=${participant}`
    + `&role=2&call=${call}&name=Bob&perm=&lab-url=${encodeURIComponent(lab)}`);
  await moves(bob, here, 'the shared screen in the meeting window');
  const before = await received(bob);

  let child = await openWindow(bob);
  await moves(child, inside, 'the shared screen in its own window');
  check(await bob.locator(here).count() === 0 && await bob.locator('.bc-call-grid .bc-call-tile').count() === 1, 'the meeting window shows the people only');
  const after = await received(bob);
  check(after.streams === before.streams && after.connections === before.connections && await child.evaluate(() => window.madeConnections === undefined),
    `no other stream or connection (streams ${before.streams} → ${after.streams}, connections ${before.connections} → ${after.connections})`);
  await child.screenshot({ path: new URL('share-window.png', out).pathname });
  await bob.screenshot({ path: new URL('share-window-meeting.png', out).pathname });

  // The call's mute key and the zoom keys work in the new window.
  const mic = () => bob.evaluate(() => window.labConnection.snapshot.micOn);
  const micBefore = await mic();
  await child.keyboard.press('Control+Shift+M');
  check(await wait(bob, (was) => window.labConnection.snapshot.micOn !== was, micBefore, 5000), 'Ctrl+Shift+M in the new window turns the microphone on or off');
  await child.keyboard.press('Alt+Shift+Equal');
  check(await wait(child, () => document.querySelector('.bc-call-screen-scroll').dataset.zoomed === 'true', undefined, 5000), 'the zoom keys work in the new window');

  // A lost connection: the same window goes on once Bob is connected again.
  await bob.evaluate(() => { window.oldPeer = window.labConnection.pc; window.labConnection.ws.close(); });
  check(await wait(bob, () => window.labConnection.snapshot.state === 'connected' && window.labConnection.pc !== window.oldPeer, undefined, 30000), 'Bob is connected again');
  check(!child.isClosed(), 'the window stayed open');
  await moves(child, inside, 'the window after the reconnection');

  // Closed by its own cross: the content is back.
  await child.close();
  await moves(bob, here, 'the content back in the meeting window');

  // Someone else shares too: their screen shows in the meeting window, each can have a window, and the first share's end takes its window.
  child = await openWindow(bob);
  const cat = await sharer('Cat', 'together');
  await wait(bob, () => window.labConnection.snapshot.sharing.length === 2);
  await moves(bob, here, 'the second shared screen in the meeting window');
  await moves(child, inside, 'the first one still in its window');
  const second = await openWindow(bob);
  await moves(second, inside, 'the second one in a window of its own');
  await second.locator('.bc-share-window-bar > button').click();
  check(await closes(second), 'the window closes with its own button');
  await ann.close();
  check(await closes(child), 'the window closes when the share ends');
  await moves(bob, here, 'the second screen stays in the meeting window');

  // Someone who may not share beside others takes over: the window goes with the share it showed, theirs is in the meeting window.
  child = await openWindow(bob);
  const dan = await sharer('Dan');
  check(await closes(child), 'the window closes when someone else takes over');
  await moves(bob, here, 'their screen in the meeting window');

  // Reloading the page closes the window; the call (joined again with a new ticket) shows the content itself.
  child = await openWindow(bob);
  await bob.reload();
  check(await closes(child), 'the window closes when the page is reloaded');
  await cat.close();
  await dan.close();
} finally {
  await Promise.all([sharers.close(), viewers.close()]);
}
if (problems.length) {
  console.log(`\n${problems.length} problem(s)`);
  process.exit(1);
}
console.log('\nall good');
