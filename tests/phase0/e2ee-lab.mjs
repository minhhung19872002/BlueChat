// T-790 browser test: two real web call clients (web/preview/LabCall.tsx, ?e2ee) in Chromium against the real media node
// (tools/CallLab): every frame is encrypted in the browser, the node forwards what it cannot read (VP8 header bytes stay clear for
// it), and nothing is shown until both have the other's key; then both decode audio and video and see the same security code.
// BROWSERS=firefox,chromium (or firefox,firefox) for the worker path.
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   and   cd web && npx vite --port 5391   then: node e2ee-lab.mjs
import { chromium, firefox } from 'playwright';
import { randomUUID } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const call = randomUUID();
mkdirSync(new URL('./out/', import.meta.url), { recursive: true });
function tone(hz) {
  const file = new URL(`./out/voice-${hz}.wav`, import.meta.url);
  const rate = 48000, samples = rate * 30, wav = Buffer.alloc(44 + samples * 2);
  wav.write('RIFF', 0); wav.writeUInt32LE(36 + samples * 2, 4); wav.write('WAVEfmt ', 8); wav.writeUInt32LE(16, 16); wav.writeUInt16LE(1, 20);
  wav.writeUInt16LE(1, 22); wav.writeUInt32LE(rate, 24); wav.writeUInt32LE(rate * 2, 28); wav.writeUInt16LE(2, 32); wav.writeUInt16LE(16, 34);
  wav.write('data', 36); wav.writeUInt32LE(samples * 2, 40);
  for (let i = 0; i < samples; i++) wav.writeInt16LE(Math.round(Math.sin(2 * Math.PI * hz * i / rate) * 12000), 44 + i * 2);
  writeFileSync(file, wav);
  return decodeURIComponent(file.pathname).replace(/^\/([A-Za-z]:)/, '$1');
}
const browsers = [];
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

async function person(name, hz) {
  // BROWSERS=firefox,chromium mixes them: Firefox runs the transform in a worker (RTCRtpScriptTransform), Chromium on encoded streams.
  const kind = (process.env.BROWSERS ?? 'chromium,chromium').split(',')[name === 'Ann' ? 0 : 1];
  const b = kind === 'firefox'
    ? await firefox.launch({ firefoxUserPrefs: { 'media.navigator.streams.fake': true, 'media.navigator.permission.disabled': true,
      'media.autoplay.default': 0 } })
    : await chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream',
      '--autoplay-policy=no-user-gesture-required', `--use-file-for-fake-audio-capture=${tone(hz)}`] });
  browsers.push(b);
  const { ticket, participant } = await (await fetch(`${lab}ticket?call=${call}&name=${encodeURIComponent(name)}&perm=`)).json();
  const signal = lab.replace(/^http/, 'ws') + 'media/ws';
  const page = await (await b.newContext({ locale: 'en-US' })).newPage();
  page.on('console', (m) => { if (m.type() === 'error') console.log(`[${name}] ${m.text()}`); });
  await page.goto(`${web}preview.html?lab&e2ee&signal=${encodeURIComponent(signal)}&ticket=${encodeURIComponent(ticket)}&participant=${participant}&role=2&call=${call}&name=${name}&lab-url=${encodeURIComponent(lab)}`);
  await page.waitForFunction(() => window.labE2ee && window.labConnection, undefined, { timeout: 15000 });
  return page;
}

/** What this page has decoded so far: video frames and audio energy over every inbound stream. */
const received = (page) => page.evaluate(async () => {
  const stats = await window.labConnection.pc.getStats();
  let frames = 0, energy = 0;
  stats.forEach((s) => { if (s.type === 'inbound-rtp' && s.kind === 'video') frames += s.framesDecoded ?? 0;
    if (s.type === 'inbound-rtp' && s.kind === 'audio') energy += s.totalAudioEnergy ?? 0; });
  return { frames, energy };
});
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

try {
  const ann = await person('Ann', 220);
  const bob = await person('Bob', 330);
  await sleep(4000);
  const before = await received(bob);
  check(before.frames === 0 && before.energy === 0, `nothing is decoded before the keys are exchanged (${JSON.stringify(before)})`);

  const annKey = await ann.evaluate(() => window.labE2ee.publicKey);
  const bobKey = await bob.evaluate(() => window.labE2ee.publicKey);
  await ann.evaluate((k) => window.labE2ee.setPeer(k), bobKey);
  await bob.evaluate((k) => window.labE2ee.setPeer(k), annKey);
  const codes = [await ann.evaluate(() => window.labE2ee.code), await bob.evaluate(() => window.labE2ee.code)];
  check(codes[0] && codes[0] === codes[1], `both see the same security code (${codes[0]})`);

  let annGot, bobGot;
  for (let i = 0; i < 20; i++) {
    await sleep(1000);
    annGot = await received(ann); bobGot = await received(bob);
    if (annGot.frames > 30 && bobGot.frames > 30 && annGot.energy > 0.01 && bobGot.energy > 0.01) break;
  }
  check(bobGot.frames > 30, `Bob decodes Ann's video through the node (${bobGot.frames} frames)`);
  check(annGot.frames > 30, `Ann decodes Bob's video through the node (${annGot.frames} frames)`);
  check(bobGot.energy > 0.01 && annGot.energy > 0.01, `both hear each other (${bobGot.energy.toFixed(3)}, ${annGot.energy.toFixed(3)})`);
} finally {
  for (const b of browsers) await b.close();
}
console.log(problems.length ? `${problems.length} problem(s)` : 'all good');
process.exit(problems.length ? 1 : 0);
