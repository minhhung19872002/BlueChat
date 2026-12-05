// Phase 8 recorder check end to end (spec §6.7, docs/00 D41): two Chromium browsers in a call on the real media node
// (tools/CallLab), the recorder socket recorded with tools/RecordLab (BlueChat.Media.Recording), then Chromium plays every
// recorded file back: one camera and one audio file per person, video decoded at full size, audio decoded, the streams
// starting together on the recording's timeline.
// Start: dotnet run --project tools/CallLab -- --ip 127.0.0.1   then: node record-browsers.mjs
import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { mkdirSync, readFileSync, rmSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const here = fileURLToPath(new URL('.', import.meta.url));
const repo = fileURLToPath(new URL('../../', import.meta.url));
const dir = `${here}out/recording`;
rmSync(dir, { recursive: true, force: true });
mkdirSync(dir, { recursive: true });
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

const call = randomUUID();
const browser = await chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream'] });
const pages = [];
for (const name of ['ann', 'bob']) {
  const page = await browser.newPage();
  await page.goto(`${lab}?call=${call}&name=${name}&tiles=2&w=640`);
  pages.push(page);
}
// Let both connect and send for a moment.
await pages[0].waitForTimeout(4000);

const { ticket } = await (await fetch(`${lab}ticket?call=${call}&name=recorder&perm=record`)).json();
const record = lab.replace(/^http/, 'ws') + 'media/record';
console.log(execFileSync('dotnet', ['run', '--project', `${repo}tools/RecordLab`, '--', record, ticket, dir, '8'], { encoding: 'utf8' }).trim());
await Promise.all(pages.map((p) => p.evaluate(() => window.hangUp?.())));
await Promise.all(pages.map((p) => p.close()));

const manifest = JSON.parse(readFileSync(`${dir}/manifest.json`, 'utf8'));
const cameras = manifest.streams.filter((s) => s.kind === 'camera');
const audios = manifest.streams.filter((s) => s.kind === 'audio');
check(cameras.length === 2 && audios.length === 2, `one camera and one audio file per person (${manifest.streams.map((s) => s.kind).join(', ')})`);
check(manifest.streams.every((s) => s.offsetMs < 2000), `the streams start together (offsets ${manifest.streams.map((s) => s.offsetMs).join(', ')} ms)`);

// Play each file back in Chromium.
const page = await browser.newPage();
await page.route('http://localhost:9/**', (route) => {
  const name = new URL(route.request().url()).pathname.slice(1);
  if (name === '') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>play</title>' });
  const body = readFileSync(`${dir}/${name}`);
  const range = /bytes=(\d+)-(\d*)/.exec(route.request().headers()['range'] ?? '');
  if (!range) return route.fulfill({ status: 200, contentType: 'video/webm', headers: { 'Accept-Ranges': 'bytes' }, body });
  const start = Number(range[1]);
  const end = range[2] ? Math.min(Number(range[2]), body.length - 1) : body.length - 1;
  return route.fulfill({ status: 206, contentType: 'video/webm', body: body.subarray(start, end + 1),
    headers: { 'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${body.length}` } });
});
await page.goto('http://localhost:9/');
for (const stream of manifest.streams) {
  const result = await page.evaluate(async ({ file, kind }) => {
    const el = document.createElement(kind === 'audio' ? 'audio' : 'video');
    el.muted = kind !== 'audio';
    el.src = `/${file}`;
    document.body.append(el);
    await new Promise((resolve, reject) => { el.onloadedmetadata = resolve; el.onerror = () => reject(new Error(String(el.error?.message))); });
    await el.play();
    await new Promise((resolve) => setTimeout(resolve, 2500));
    return kind === 'audio'
      ? { duration: el.duration, decoded: el.webkitAudioDecodedByteCount, time: el.currentTime }
      : { duration: el.duration, decoded: el.getVideoPlaybackQuality().totalVideoFrames, width: el.videoWidth, height: el.videoHeight, time: el.currentTime };
  }, stream);
  const name = `${stream.kind} of ${stream.participant.slice(0, 6)}`;
  check(result.duration > 5 && result.time > 1.5, `${name}: ${result.duration.toFixed(2)} s, plays (${result.time.toFixed(2)} s in)`);
  if (stream.kind === 'audio') check(result.decoded > 0, `${name}: Opus decoded (${result.decoded} bytes)`);
  else check(result.decoded >= 30 && result.width >= 320, `${name}: ${result.decoded} frames decoded at ${result.width}×${result.height}`);
}
await browser.close();
if (problems.length) { console.log(`\n${problems.length} problem(s)`); process.exit(1); }
console.log('\nall good');
