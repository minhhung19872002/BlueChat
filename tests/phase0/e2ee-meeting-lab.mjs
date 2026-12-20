// T-791 browser test: three real web call clients (web/preview/LabCall.tsx, ?e2ee&group) in Chromium against the real media node
// (tools/CallLab), as an end-to-end encrypted meeting: the earliest hands out a group key wrapped for the others (this script plays
// the API between them), everyone decodes everyone through the node; when one leaves, a new generation goes to the two left and they
// keep decoding each other.
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   and   cd web && npx vite --port 5391   then: node e2ee-meeting-lab.mjs
import { chromium } from 'playwright';
import { randomUUID } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const callId = randomUUID();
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
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function person(name, hz, order) {
  const browser = await chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream',
    '--autoplay-policy=no-user-gesture-required', `--use-file-for-fake-audio-capture=${tone(hz)}`] });
  const { ticket, participant } = await (await fetch(`${lab}ticket?call=${callId}&name=${name}&perm=`)).json();
  const signal = lab.replace(/^http/, 'ws') + 'media/ws';
  const page = await (await browser.newContext({ locale: 'en-US' })).newPage();
  page.on('console', (m) => { if (m.type() === 'error') console.log(`[${name}] ${m.text()}`); });
  await page.goto(`${web}preview.html?lab&e2ee&group&signal=${encodeURIComponent(signal)}&ticket=${encodeURIComponent(ticket)}&participant=${participant}&role=2&call=${callId}&name=${name}&lab-url=${encodeURIComponent(lab)}`);
  await page.waitForFunction(() => window.labGroup && window.labConnection, undefined, { timeout: 15000 });
  const publicKey = await page.evaluate(() => window.labE2ee.publicKey);
  return { name, browser, page, participant, publicKey, joinedAt: `2026-12-20T10:00:0${order}Z`, response: 1 };
}

// The API's view of the call: who is in, their keys, the current generation and each one's wrapped key.
let call = { e2eeEpoch: 0, e2eeLeader: null, participants: [] };
async function round(people) {
  for (let i = 0; i < 2; i++) for (const p of people) {
    await p.page.evaluate((c) => window.labGroup.follow(c), call);
    const published = await p.page.evaluate(() => { const v = window.labPublished; window.labPublished = undefined; return v; });
    if (published && published.epoch > call.e2eeEpoch) {
      call = { e2eeEpoch: published.epoch, e2eeLeader: p.participant, participants: call.participants.map((q) => ({ ...q,
        e2eeWrapped: published.keys.find((k) => k.userId === q.userId)?.wrapped ?? null })) };
    }
  }
}
/** Video frames decoded per inbound stream and the audio energy, on one page. */
const received = (page) => page.evaluate(async () => {
  const stats = await window.labConnection.pc.getStats();
  let frames = 0, energy = 0;
  stats.forEach((s) => { if (s.type === 'inbound-rtp' && s.kind === 'video') frames += s.framesDecoded ?? 0;
    if (s.type === 'inbound-rtp' && s.kind === 'audio') energy += s.totalAudioEnergy ?? 0; });
  return { frames, energy };
});
async function grows(page) {
  const a = await received(page);
  await sleep(3000);
  const b = await received(page);
  return { frames: b.frames - a.frames, energy: b.energy - a.energy };
}

const people = [];
try {
  people.push(await person('Ann', 220, 1), await person('Bob', 330, 2), await person('Cy', 440, 3));
  call.participants = people.map((p) => ({ userId: p.participant, response: 1, joinedAt: p.joinedAt, e2eeKey: p.publicKey, e2eeWrapped: null }));
  await sleep(3000);
  const before = await received(people[1].page);
  check(before.frames === 0, `nothing decodes before the group key (${before.frames} frames)`);
  await round(people);
  check(call.e2eeEpoch === 1 && call.e2eeLeader === people[0].participant, `Ann, first in, hands out generation 1 (${call.e2eeEpoch})`);
  await sleep(5000);
  for (const p of people) {
    const got = await grows(p.page);
    check(got.frames > 40 && got.energy > 0.005, `${p.name} decodes the other two through the node (${got.frames} frames, ${got.energy.toFixed(3)} energy in 3 s)`);
  }

  // Ann leaves: Bob makes generation 2 for Cy; the two keep decoding each other.
  await people[0].browser.close();
  call.participants = call.participants.map((q) => (q.userId === people[0].participant ? { ...q, response: 3 } : q));
  const left = people.slice(1);
  await round(left);
  check(call.e2eeEpoch === 2 && call.e2eeLeader === people[1].participant, `Bob hands out generation 2 once Ann left (${call.e2eeEpoch})`);
  check(call.participants.find((q) => q.userId === people[0].participant).e2eeWrapped === null, 'Ann gets no key of generation 2');
  await sleep(4000);
  for (const p of left) {
    const got = await grows(p.page);
    const epoch = await p.page.evaluate(() => window.labE2ee.sendEpoch);
    check(epoch === 2 && got.frames > 20 && got.energy > 0.002, `${p.name} sends under generation 2 and still decodes (${got.frames} frames, ${got.energy.toFixed(3)})`);
  }
} finally {
  for (const p of people) await p.browser.close().catch(() => undefined);
}
console.log(problems.length ? `${problems.length} problem(s)` : 'all good');
process.exit(problems.length ? 1 : 0);
