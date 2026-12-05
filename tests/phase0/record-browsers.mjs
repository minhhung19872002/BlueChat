// Phase 8 recorder check end to end (spec §6.7, docs/00 D41): two Chromium browsers in a call on the real media node
// (tools/CallLab), the recorder socket recorded with tools/RecordLab (BlueChat.Media.Recording), then Chromium plays every
// recorded file back: one camera and one audio file per person, video decoded at full size, audio decoded, the streams
// starting together on the recording's timeline; then the web player (T-175) plays them together and seeks (needs Vite on 5391:
// cd web && npx vite --port 5391).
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
  // Ann also shares a screen (a drawn canvas) from the start.
  await page.goto(`${lab}?call=${call}&name=${name}&tiles=2&w=640${name === 'ann' ? '&share=1' : ''}`);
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
const screens = manifest.streams.filter((s) => s.kind === 'screen');
check(cameras.length === 2 && audios.length === 2 && screens.length === 1, `one camera and one audio file per person, Ann's screen (${manifest.streams.map((s) => s.kind).join(', ')})`);
const events = manifest.events ?? [];
check(events.some((e) => e.type === 'speaker'), `the manifest says who spoke (${events.filter((e) => e.type === 'speaker').length} speaker events)`);
check(events.some((e) => e.type === 'screens' && e.participants.includes(screens[0]?.participant)), 'the manifest says who shared a screen');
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
// The player (T-175) on the recording: web preview (Vite on 5391), its /api answered from the recorded files.
const preview = process.env.PREVIEW_URL ?? 'http://localhost:5391/preview.html';
const player = await browser.newPage();
const serveFile = (route, name) => {
  const body = readFileSync(`${dir}/${name}`);
  const range = /bytes=(\d+)-(\d*)/.exec(route.request().headers()['range'] ?? '');
  if (!range) return route.fulfill({ status: 200, contentType: 'video/webm', headers: { 'Accept-Ranges': 'bytes' }, body });
  const start = Number(range[1]);
  const end = range[2] ? Math.min(Number(range[2]), body.length - 1) : body.length - 1;
  return route.fulfill({ status: 206, contentType: 'video/webm', body: body.subarray(start, end + 1),
    headers: { 'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${body.length}` } });
};
await player.route('**/api/v1/recordings/rec-1**', (route) => {
  const path = new URL(route.request().url()).pathname;
  const file = /\/files\/(.+)$/.exec(path);
  if (file) return serveFile(route, decodeURIComponent(file[1]));
  return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ success: true, data: { id: 'rec-1', callId: call, conversationId: call, status: 2,
    startedAt: new Date().toISOString(), endedAt: new Date().toISOString(), durationMs: manifest.durationMs, manifest } }) });
});
await player.setViewportSize({ width: 1280, height: 860 });
await player.goto(`${preview}?recording=rec-1`);
await player.waitForSelector('.bc-recording-stage video');
check(await player.locator('.bc-recording-stage video').count() === 3 && await player.locator('.bc-recording-stage audio').count() === 2,
  'player: two cameras, a screen and two voices');
await player.getByRole('button', { name: 'Phát' }).click();
await player.waitForTimeout(3000);
// The player's elements: cameras and screens first, then voices.
const order = [...manifest.streams.filter((s) => s.kind !== 'audio'), ...manifest.streams.filter((s) => s.kind === 'audio')];
const onTimeline = (t, i) => t * 1000 + order[i].offsetMs;
const playing = await player.evaluate(() => [...document.querySelectorAll('.bc-recording-stage video, .bc-recording-stage audio')]
  .map((el) => ({ time: el.currentTime, paused: el.paused, frames: el.getVideoPlaybackQuality?.().totalVideoFrames ?? null })));
check(playing.every((p) => !p.paused && p.time > 1.5), `player: every stream plays (${playing.map((p) => p.time.toFixed(1)).join(', ')} s)`);
const spots = playing.map((p, i) => onTimeline(p.time, i));
check(Math.max(...spots) - Math.min(...spots) < 600, `player: streams stay together on the timeline (spread ${(Math.max(...spots) - Math.min(...spots)).toFixed(0)} ms)`);
check(playing.filter((p) => p.frames !== null).every((p) => p.frames >= 20), `player: video frames shown (${playing.map((p) => p.frames).filter((f) => f !== null).join(', ')})`);
check(await player.locator('figure.is-large video[aria-label="Màn hình chia sẻ"]').count() === 1, 'player: the shared screen is large while it was shared');
check(await player.locator('figure.is-speaking').count() === 1, 'player: the person speaking is outlined');
await player.screenshot({ path: `${dir}/player.png` });
// Seek to 1 s before the end: every stream follows.
const total = manifest.durationMs;
await player.locator('.bc-recording-controls input[type=range]').evaluate((el, value) => {
  const set = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
  set.call(el, String(value));
  el.dispatchEvent(new Event('input', { bubbles: true }));
}, total - 1500);
await player.waitForTimeout(800);
const seeked = await player.evaluate(() => [...document.querySelectorAll('.bc-recording-stage video, .bc-recording-stage audio')].map((el) => el.currentTime));
// A stream that ended before that point stays where it stopped.
check(seeked.every((t, i) => Math.abs(onTimeline(t, i) - (total - 1500)) < 1200 || order[i].offsetMs + order[i].durationMs < total - 1500),
  `player: seeking moves every stream (${seeked.map((t) => t.toFixed(1)).join(', ')} s of ${(total / 1000).toFixed(1)})`);
await player.close();

await browser.close();
if (problems.length) { console.log(`\n${problems.length} problem(s)`); process.exit(1); }
console.log('\nall good');
