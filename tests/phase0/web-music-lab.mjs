// High-fidelity music mode during a call (T-499, T-500): the real web call client (web/preview/LabCall.tsx) in Chromium against the
// real media node (tools/CallLab). Ann's microphone is a noise file (a tone compresses too well to show a bitrate); she turns music mode
// on and off in the call. Checked: Opus near the speech rate at first, about the music rate with music mode, back again after; the
// microphone opens again without the speech filters; muted stays muted; Bob keeps hearing her. Rates are what the sender's stats count:
// Chrome adds redundant audio (RED) when the node offers it, so a stream counts about twice its Opus rate; the checks compare to speech.
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   and   cd web && npx vite --port 5391   then: node web-music-lab.mjs
import { chromium } from 'playwright';
import { randomUUID } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const call = randomUUID();
mkdirSync(new URL('./out/', import.meta.url), { recursive: true });

function wav(name, sample) {
  const file = new URL(`./out/${name}.wav`, import.meta.url);
  const rate = 48000, samples = rate * 60, data = Buffer.alloc(44 + samples * 2);
  data.write('RIFF', 0); data.writeUInt32LE(36 + samples * 2, 4); data.write('WAVEfmt ', 8); data.writeUInt32LE(16, 16); data.writeUInt16LE(1, 20);
  data.writeUInt16LE(1, 22); data.writeUInt32LE(rate, 24); data.writeUInt32LE(rate * 2, 28); data.writeUInt16LE(2, 32); data.writeUInt16LE(16, 34);
  data.write('data', 36); data.writeUInt32LE(samples * 2, 40);
  for (let i = 0; i < samples; i++) data.writeInt16LE(Math.round(sample(i, rate)), 44 + i * 2);
  writeFileSync(file, data);
  return decodeURIComponent(file.pathname).replace(/^\/([A-Za-z]:)/, '$1');
}
const noise = wav('music-noise', () => (Math.random() * 2 - 1) * 9000);
const tone = wav('music-tone-330', (i, rate) => Math.sin(2 * Math.PI * 330 * i / rate) * 12000);

const browsers = [];
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

async function person(name, perm, role, audioFile) {
  const browser = await chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream',
    '--autoplay-policy=no-user-gesture-required', `--use-file-for-fake-audio-capture=${audioFile}`] });
  browsers.push(browser);
  const { ticket, participant } = await (await fetch(`${lab}ticket?call=${call}&name=${encodeURIComponent(name)}&perm=${perm}`)).json();
  const signal = lab.replace(/^http/, 'ws') + 'media/ws';
  const page = await (await browser.newContext({ locale: 'en-US' })).newPage();
  page.on('console', (m) => { if (m.type() === 'error') console.log(`[${name}] ${m.text()}`); });
  await page.goto(`${web}preview.html?lab&signal=${encodeURIComponent(signal)}&ticket=${encodeURIComponent(ticket)}&participant=${participant}&role=${role}&call=${call}&name=${encodeURIComponent(name)}&perm=${perm}&lab-url=${encodeURIComponent(lab)}`);
  return page;
}

/** Audio bytes over a few seconds as kbit/s: what I send ("outbound-rtp") or receive ("inbound-rtp"). */
const rate = (page, kind) => page.evaluate(async (kind) => {
  const pc = window.labConnection.pc;
  const bytes = async () => {
    let total = 0;
    (await pc.getStats()).forEach((r) => { if (r.type === kind && r.kind === 'audio') total += kind === 'outbound-rtp' ? r.bytesSent : r.bytesReceived; });
    return total;
  };
  await new Promise((r) => setTimeout(r, 2500)); // let the encoder settle
  const start = await bytes(); const t0 = performance.now();
  await new Promise((r) => setTimeout(r, 4000));
  return Math.round(((await bytes()) - start) * 8 / (performance.now() - t0));
}, kind);

const micSettings = (page) => page.evaluate(() => {
  const s = window.labConnection.localStream.getAudioTracks()[0].getSettings();
  return { noiseSuppression: s.noiseSuppression, autoGainControl: s.autoGainControl, echoCancellation: s.echoCancellation };
});

try {
  const ann = await person('Ann', 'moderate', 0, noise);
  const bob = await person('Bob', '', 2, tone);
  const connected = (page) => page.waitForFunction(() => document.querySelector('.bc-call-tile') !== null, null, { timeout: 20000 }).then(() => true, () => false);
  check(await connected(ann) && await connected(bob), 'Ann and Bob see each other');

  console.log(`     redundant audio (RED) negotiated: ${await ann.evaluate(() => /red\/48000/i.test(window.labConnection.pc.remoteDescription?.sdp ?? ''))}`);
  const speech = await rate(ann, 'outbound-rtp');
  console.log(`     speech: Ann sends ${speech} kbit/s`);
  check(speech > 10 && speech < 90, 'speech stays near its usual rate');
  check((await micSettings(ann)).noiseSuppression === true, 'speech: noise suppression on');

  await ann.evaluate(() => window.labConnection.setMusicMode(true));
  const settings = await micSettings(ann);
  check(settings.noiseSuppression === false && settings.autoGainControl === false && settings.echoCancellation === true,
    `music: no noise suppression or gain control, echo cancellation kept (${JSON.stringify(settings)})`);
  const music = await rate(ann, 'outbound-rtp');
  console.log(`     music: Ann sends ${music} kbit/s`);
  check(music > speech * 2.5, 'music mode lifts the rate');
  check(await rate(bob, 'inbound-rtp') > speech * 2, 'Bob receives her music at the higher rate');

  // Muted before switching back: still muted after.
  await ann.evaluate(() => window.labConnection.setMic(false));
  await ann.evaluate(() => window.labConnection.setMusicMode(false));
  check(await ann.evaluate(() => window.labConnection.localStream.getAudioTracks()[0].enabled === false), 'muted stays muted across the switch');
  await ann.evaluate(() => window.labConnection.setMic(true));
  const back = await rate(ann, 'outbound-rtp');
  console.log(`     speech again: Ann sends ${back} kbit/s`);
  check(back > 10 && back < speech * 1.4, 'speech rate again after music mode');
  check((await micSettings(ann)).noiseSuppression === true, 'speech filters back');
} finally {
  await Promise.all(browsers.map((b) => b.close().catch(() => undefined)));
}
console.log(problems.length ? `${problems.length} problem(s)` : 'all good');
process.exitCode = problems.length ? 1 : 0;
