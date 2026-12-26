// Bigger grids (T-978): the real web client (web/preview/LabCall.tsx) in Chromium against the real media node, with more cameras than the
// four slots a call starts with. Every tile must show its own person's moving video: each sender films at a width of its own, so a
// tile that showed someone else would have the wrong picture size.
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   and   cd web && npx vite --port 5391   then: node web-grid-lab.mjs
// SENDERS=12 how many cameras (4 to 16). EDGE_URL=http://127.0.0.1:5299/ also puts a view-only attendee on an edge lab (CLAUDE.md, cascading).
// CHROMIUM=<path> uses that browser instead of Playwright's own.
import { chromium } from 'playwright';
import { randomUUID } from 'node:crypto';
import { mkdirSync } from 'node:fs';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const SENDERS = Number(process.env.SENDERS ?? 12);
const call = randomUUID();
const out = new URL('./out/', import.meta.url);
mkdirSync(out, { recursive: true });
const launch = () => chromium.launch({ ...(process.env.CHROMIUM ? { executablePath: process.env.CHROMIUM } : {}),
  args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'] });
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const wait = (page, fn, arg, ms = 20000) => page.waitForFunction(fn, arg, { timeout: ms }).then(() => true, () => false);

const senders = await launch(), viewers = await launch();
const pages = [];

const widthOf = (i) => 320 - 16 * i;
/** A camera at a low resolution, its width its own: 320, 304, 288 … (the fake camera scales down only). */
async function sender(i, extra = '') {
  const page = await senders.newPage();
  const width = widthOf(i);
  await page.goto(`${lab}?call=${call}&name=S${String(i).padStart(2, '0')}&tiles=1&w=${width}${extra}`);
  await page.waitForFunction(() => typeof window.callResult === 'function', null, { timeout: 30000 });
  pages.push(page);
  return { page, width, name: `S${String(i).padStart(2, '0')}` };
}

async function viewer(name, base, perm, size) {
  const { ticket, participant } = await (await fetch(`${base}ticket?call=${call}&name=${name}&perm=${perm}`)).json();
  const page = await (await viewers.newContext({ locale: 'en-US', viewport: size })).newPage();
  await page.addInitScript(() => localStorage.setItem('bc.efficiencyMode', 'never'));
  page.on('console', (m) => { if (m.type() === 'error') console.log(`[${name}] ${m.text()}`); });
  await page.goto(`${web}preview.html?lab&signal=${encodeURIComponent(base.replace(/^http/, 'ws') + 'media/ws')}&ticket=${encodeURIComponent(ticket)}&participant=${participant}`
    + `&role=2&call=${call}&name=${name}&perm=${perm}&lab-url=${encodeURIComponent(base)}`);
  return page;
}

/** What each tile showed over some seconds: the frames it played and its picture's width. */
async function watchTiles(page, ms = 4000) {
  const read = () => page.evaluate(() => Object.fromEntries([...document.querySelectorAll('.bc-call-grid .bc-call-tile')].map((tile) => {
    const video = tile.querySelector('video');
    return [tile.querySelector('figcaption').textContent.trim().slice(0, 3), video ? { frames: video.getVideoPlaybackQuality().totalVideoFrames, width: video.videoWidth } : null];
  })));
  const before = await read();
  await page.waitForTimeout(ms);
  const after = await read();
  return Object.entries(after).map(([name, now]) => ({ name, width: now?.width ?? 0, frames: now ? now.frames - (before[name]?.frames ?? 0) : 0 }));
}

/** Every tile moves (at least five frames a second: this is one machine doing everything) and is its own person's. */
function judge(tiles, count, what) {
  const still = tiles.filter((t) => t.frames < 20), wrong = tiles.filter((t) => t.width !== 0 && t.width !== widthOf(Number(t.name.slice(1))));
  check(tiles.length === count && still.length === 0 && wrong.length === 0, `${what}: ${tiles.length} tiles, fewest frames in 4 s ${Math.min(...tiles.map((t) => t.frames))}`
    + (still.length ? `, still: ${still.map((t) => t.name)}` : '') + (wrong.length ? `, not their own: ${JSON.stringify(wrong)}` : ''));
}

const sections = (page) => page.evaluate(() => (window.labConnection.pc.remoteDescription?.sdp.match(/^m=video [1-9]/gm) ?? []).length);
const ufrag = (page) => page.evaluate(() => /a=ice-ufrag:(\S+)/.exec(window.labConnection.pc.remoteDescription?.sdp ?? '')?.[1]);
const tilesAre = (page, count) => wait(page, (n) => document.querySelectorAll('.bc-call-grid .bc-call-tile').length === n
  && document.querySelectorAll('.bc-call-grid .bc-call-tile video').length === n, count, 30000);
/** Video streams that brought packets in the last seconds: what the node really sends. */
async function flowing(page, ms = 3000) {
  const read = () => page.evaluate(async () => { const all = {}; (await window.labConnection.pc.getStats()).forEach((r) => { if (r.type === 'inbound-rtp' && r.kind === 'video') all[r.ssrc] = r.packetsReceived; }); return all; });
  const before = await read();
  await page.waitForTimeout(ms);
  const after = await read();
  return Object.keys(after).filter((ssrc) => after[ssrc] > (before[ssrc] ?? 0)).length;
}
const switches = async (name) => (await (await fetch(new URL('status', lab))).json()).find((r) => r.call === call).participants.find((p) => p.name === name).videoSlotSwitches;
const choose = async (page, value) => {
  await page.locator('.bc-call-controls button').filter({ has: page.locator('.anticon-appstore') }).click();
  await page.locator('.bc-call-view-menu select:has(option[value="9"])').selectOption(value);
  await page.locator('.bc-call-controls button').filter({ has: page.locator('.anticon-appstore') }).click();
};

try {
  const people = [];
  for (let i = 0; i < 3; i++) people.push(await sender(i));
  const ann = await viewer('Ann', lab, '', { width: 1366, height: 768 });
  await tilesAre(ann, 3);
  judge(await watchTiles(ann), 3, 'a small call');
  const small = await sections(ann), ice = await ufrag(ann);
  check(small === 5, `a small call opens no more slots than before (four and my screen's section: ${small})`);

  for (let i = 3; i < SENDERS; i++) people.push(await sender(i));
  await tilesAre(ann, SENDERS);
  await ann.waitForTimeout(6000);
  judge(await watchTiles(ann), SENDERS, `${SENDERS} cameras on one page`);
  await ann.screenshot({ path: new URL('web-grid.png', out).pathname });
  check(await sections(ann) > small, `the client asked for more slots by itself (${small} → ${await sections(ann)} video sections)`);
  check(await ufrag(ann) === ice, 'the connection stayed (same ICE credentials)');

  // Someone leaves: their slot is free, nobody else is moved.
  const before = await switches('Ann');
  const gone = people.splice(1, 1)[0];
  await gone.page.evaluate(() => window.hangUp());
  await gone.page.close();
  await tilesAre(ann, SENDERS - 1);
  judge(await watchTiles(ann), SENDERS - 1, 'after someone left');
  check(JSON.stringify(await switches('Ann')) === JSON.stringify(before), 'nobody else changed slot');
  check(await flowing(ann) === SENDERS - 1, 'their slot carries nothing');

  // A smaller maximum pages the grid, and only the page shown is sent.
  await choose(ann, '9');
  if (SENDERS - 1 > 9) {
    await tilesAre(ann, 9);
    judge(await watchTiles(ann), 9, 'at most nine');
    check(await flowing(ann) === 9, 'only the nine on the page are sent');
    await ann.locator('.bc-call-pager button').last().click();
    await tilesAre(ann, SENDERS - 1 - 9);
    await ann.waitForTimeout(2000);
    judge(await watchTiles(ann), SENDERS - 1 - 9, 'the second page');
    check(await flowing(ann) === SENDERS - 1 - 9, 'only the second page is sent');
  }
  await choose(ann, 'auto');
  await tilesAre(ann, SENDERS - 1);
  await ann.waitForTimeout(3000);

  // A phone's window.
  await ann.setViewportSize({ width: 375, height: 812 });
  await tilesAre(ann, 4);
  await ann.waitForTimeout(1000);
  check(await flowing(ann) === 4, 'a phone-sized window is sent four');
  await ann.setViewportSize({ width: 1366, height: 768 });
  await tilesAre(ann, SENDERS - 1);
  await ann.waitForTimeout(3000);
  judge(await watchTiles(ann), SENDERS - 1, 'back on the large window');

  // Reconnecting opens the same slots on the new connection.
  await ann.evaluate(() => { window.oldPeer = window.labConnection.pc; window.labConnection.ws.close(); });
  check(await wait(ann, () => window.labConnection.snapshot.state === 'connected' && window.labConnection.pc !== window.oldPeer, undefined, 30000), 'connected again');
  await tilesAre(ann, SENDERS - 1);
  await ann.waitForTimeout(6000);
  judge(await watchTiles(ann), SENDERS - 1, 'after reconnecting');

  if (process.env.EDGE_URL) {
    const guest = await viewer('Guest', process.env.EDGE_URL, 'view', { width: 1366, height: 768 });
    // The attendee does not see Ann send a camera of another size than the senders: her tile counts too.
    await wait(guest, (n) => document.querySelectorAll('.bc-call-grid .bc-call-tile video').length >= n, SENDERS, 40000);
    await guest.waitForTimeout(6000);
    const tiles = (await watchTiles(guest)).filter((t) => t.name !== 'Ann');
    judge(tiles, SENDERS - 1, 'a view-only attendee on an edge node');
    await guest.context().close();
  }

  // A shared screen keeps its slot, with three people under it.
  await sender(SENDERS, '&share=1');
  check(await wait(ann, () => (document.querySelector('.bc-call-screen video')?.videoWidth ?? 0) === 960, undefined, 20000), 'the shared screen shows');
  await tilesAre(ann, 3);
  await ann.waitForTimeout(2000);
  judge(await watchTiles(ann), 3, 'beside a shared screen');
  check(await flowing(ann) === 4, 'the screen and three people are sent');
} finally {
  await senders.close();
  await viewers.close();
}
console.log(problems.length ? `\n${problems.length} problem(s)` : '\nall good');
process.exit(problems.length ? 1 : 0);
