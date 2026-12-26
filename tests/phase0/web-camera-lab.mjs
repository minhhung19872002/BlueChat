// My camera brightened and softened (T-989) in the real web client against the real media node: the frames that reach the other person
// are read there. Two made-up cameras (Y4M): a dark room and a well lit one, each a plain wall with a grainy "face" and a sharp edge.
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   and   cd web && npx vite --port 5391   then: node web-camera-lab.mjs
// CALL_URL, WEB_URL and CHROMIUM (a browser to use instead of Playwright's own) may be given.
import { chromium } from 'playwright';
import { randomUUID } from 'node:crypto';
import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const out = new URL('./out/', import.meta.url);
mkdirSync(out, { recursive: true });
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const browsers = [];
const files = [];

const W = 1280, H = 720;
/** The wall on the left, white-ish on the right of the edge at three quarters, the grainy face in the middle. */
function cameraFile(name, light) {
  const file = new URL(`./camera-${name}.y4m`, out);
  const parts = [Buffer.from(`YUV4MPEG2 W${W} H${H} F30:1 Ip A1:1 C420jpeg\n`)];
  let seed = 7;
  const random = () => (seed = (seed * 1103515245 + 12345) & 0x7fffffff) / 0x7fffffff;
  for (let f = 0; f < 6; f++) {
    const y = Buffer.alloc(W * H), u = Buffer.alloc(W * H / 4, 118), v = Buffer.alloc(W * H / 4, 140);
    for (let row = 0; row < H; row++) for (let x = 0; x < W; x++) {
      const face = (x - W / 2) ** 2 + (row - H / 2) ** 2 < 220 ** 2;
      const shade = x > W * 0.75 ? 0.75 : face ? 0.55 : 0.45;
      y[row * W + x] = Math.max(0, Math.min(255, shade * light * 255 + (face && (x >> 1) % 2 !== (row >> 1) % 2 ? 6 : 0) + random() * 2));
    }
    parts.push(Buffer.from('FRAME\n'), y, u, v);
  }
  writeFileSync(file, Buffer.concat(parts));
  files.push(file);
  return fileURLToPath(file);
}

async function person(call, name, camera) {
  const browser = await chromium.launch({ ...(process.env.CHROMIUM ? { executablePath: process.env.CHROMIUM } : {}), args: ['--use-fake-device-for-media-stream',
    '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required', `--use-file-for-fake-video-capture=${camera}`] });
  browsers.push(browser);
  const { ticket, participant } = await (await fetch(`${lab}ticket?call=${call}&name=${name}&perm=moderate`)).json();
  const page = await (await browser.newContext({ locale: 'en-US', viewport: { width: 1366, height: 768 } })).newPage();
  page.on('console', (m) => { if (m.type() === 'error' || /touch-up/.test(m.text())) console.log(`[${name}] ${m.text()}`); });
  await page.goto(`${web}preview.html?lab&signal=${encodeURIComponent(lab.replace(/^http/, 'ws') + 'media/ws')}&ticket=${encodeURIComponent(ticket)}&participant=${participant}&role=0&call=${call}&name=${name}&perm=moderate&lab-url=${encodeURIComponent(lab)}`);
  return page;
}

/** What a video shows: how light it is, the grain in the face, the step at the edge (0–255). */
const look = (page, selector) => page.evaluate(async (which) => {
  const video = document.querySelector(which);
  const canvas = document.createElement('canvas');
  canvas.width = 640; canvas.height = 360;
  const context = canvas.getContext('2d', { willReadFrequently: true });
  const sums = { light: 0, grain: 0, edge: 0 };
  for (let n = 0; n < 5; n++) {
    context.drawImage(video, 0, 0, 640, 360);
    const { data } = context.getImageData(0, 0, 640, 360);
    const at = (x, y) => (0.2126 * data[(y * 640 + x) * 4] + 0.7152 * data[(y * 640 + x) * 4 + 1] + 0.0722 * data[(y * 640 + x) * 4 + 2]);
    let light = 0, grain = 0, count = 0;
    for (let y = 0; y < 360; y += 3) for (let x = 0; x < 640; x += 3) light += at(x, y) / (120 * 214);
    for (let y = 120; y < 240; y++) for (let x = 260; x < 380; x++) { grain += Math.abs(at(x, y) - at(x + 1, y)); count++; }
    let edge = 0;
    for (let y = 40; y < 320; y += 10) edge += Math.abs(at(484, y) - at(476, y)) / 28;
    sums.light += light / 5; sums.grain += grain / count / 5; sums.edge += edge / 5;
    await new Promise((done) => setTimeout(done, 200));
  }
  return { light: +sums.light.toFixed(1), grain: +sums.grain.toFixed(2), edge: +sums.edge.toFixed(1), width: video.videoWidth };
}, selector);

/** Frames a second my camera sends (the largest layer) and the other person decodes, over some seconds. */
async function rates(sender, receiver, seconds = 6) {
  const sent = () => sender.evaluate(async () => {
    let frames = 0;
    (await window.labConnection.stats()).forEach((r) => { if (r.type === 'outbound-rtp' && r.kind === 'video') frames = Math.max(frames, r.framesEncoded ?? 0); });
    return frames;
  });
  const shown = () => receiver.evaluate(() => document.querySelector('.bc-call-tile video').getVideoPlaybackQuality().totalVideoFrames);
  const before = [await sent(), await shown(), Date.now()];
  await sender.waitForTimeout(seconds * 1000);
  const after = [await sent(), await shown(), Date.now()];
  const time = (after[2] - before[2]) / 1000;
  return { sent: +((after[0] - before[0]) / time).toFixed(1), shown: +((after[1] - before[1]) / time).toFixed(1) };
}

const theirs = '.bc-call-tile video', mine = '.bc-call-self video';
const boxes = (page) => page.locator('.bc-call-device-menu input[type=checkbox]');
const camera = (page) => page.evaluate(() => ({ touched: window.labConnection.touch !== null, own: window.labConnection.camera === window.labConnection.openedCamera,
  live: window.labConnection.openedCamera.readyState, tracks: window.labConnection.localStream.getVideoTracks().length }));

try {
  for (const [room, light] of [['dark', 0.22], ['lit', 1]]) {
    console.log(`-- ${room} room`);
    const call = randomUUID();
    const file = cameraFile(room, light);
    const ann = await person(call, 'Ann', file);
    const bob = await person(call, 'Bob', file);
    check(await bob.waitForFunction((s) => (document.querySelector(s)?.videoWidth ?? 0) >= 640, theirs, { timeout: 40000 }).then(() => true, () => false), 'Bob receives Ann\'s camera');
    await bob.waitForTimeout(4000);
    const off = await look(bob, theirs);
    const offRate = await rates(ann, bob);
    const offCamera = await camera(ann);
    check(!offCamera.touched && offCamera.own, 'with both off, the camera\'s own track is sent and nothing runs');
    await ann.locator('.bc-call-device-toggle').nth(1).click();
    await boxes(ann).nth(0).check();
    await bob.waitForTimeout(5000);
    const bright = await look(bob, theirs);
    await boxes(ann).nth(0).uncheck();
    await boxes(ann).nth(1).check();
    await bob.waitForTimeout(5000);
    const soft = await look(bob, theirs);
    await boxes(ann).nth(0).check();
    await bob.waitForTimeout(5000);
    const both = await look(bob, theirs);
    const bothRate = await rates(ann, bob);
    const self = await look(ann, mine);
    console.log(JSON.stringify({ off, bright, soft, both, self, offRate, bothRate }));
    if (room === 'dark') check(bright.light > off.light * 1.35 && both.light > off.light * 1.35, `Bob sees a dark picture brighter (${off.light} → ${bright.light}, both ${both.light})`);
    else check(Math.abs(bright.light - off.light) < 4 && Math.abs(both.light - off.light) < 4, `Bob sees a well lit picture as it was (${off.light} → ${bright.light}, both ${both.light})`);
    if (room === 'lit') check(soft.grain < off.grain * 0.7, `the grain is softened (${off.grain} → ${soft.grain})`);
    check(soft.edge > off.edge * 0.85, `a sharp edge stays sharp (${off.edge} → ${soft.edge})`);
    check(Math.abs(self.light - both.light) < 6, `Ann sees herself as Bob does (${self.light} and ${both.light})`);

    // Another camera: the choices stay on, one worker, one track.
    await ann.locator('#bc-call-camera').selectOption({ index: 1 });
    await bob.waitForTimeout(5000);
    const changed = await camera(ann);
    check(changed.touched && !changed.own && changed.live === 'live' && changed.tracks === 1, 'another camera is touched up too');
    const after = await look(bob, theirs);
    check(Math.abs(after.light - both.light) < 6, `Bob goes on seeing it so (${after.light})`);
    // Camera off and on, then both off.
    await ann.keyboard.press('Escape');
    await ann.keyboard.press('Control+Shift+O');
    await ann.waitForTimeout(1000);
    check(await ann.evaluate(() => window.labConnection.touch === null && window.labConnection.camera === null && window.labConnection.localStream.getVideoTracks().length === 0), 'camera off stops it all');
    await ann.keyboard.press('Control+Shift+O');
    await bob.waitForTimeout(5000);
    const again = await look(bob, theirs);
    check((await camera(ann)).touched && Math.abs(again.light - both.light) < 6, `camera on again, still touched up (${again.light})`);
    await ann.locator('.bc-call-device-toggle').nth(1).click();
    await boxes(ann).nth(0).uncheck();
    await boxes(ann).nth(1).uncheck();
    await bob.waitForTimeout(4000);
    const back = await look(bob, theirs);
    const own = await camera(ann);
    check(!own.touched && own.own && own.tracks === 1 && Math.abs(back.light - off.light) < 4, `both off: the camera as it is (${back.light})`);
    // On a busy computer the rate wanders by itself: both effects are held against the slower of before and after.
    const backRate = await rates(ann, bob);
    check(bothRate.sent > Math.min(offRate.sent, backRate.sent) * 0.8, `the frame rate holds with both on (${offRate.sent} → ${bothRate.sent} → off again ${backRate.sent} sent, ${offRate.shown} → ${bothRate.shown} → ${backRate.shown} shown)`);
    while (browsers.length) await browsers.pop().close();
  }
} finally {
  for (const browser of browsers) await browser.close();
  for (const file of files) rmSync(file, { force: true });
}
console.log(problems.length ? `${problems.length} problem(s)` : 'all good');
process.exit(problems.length ? 1 : 0);
