// Phase 8 recorder check (spec §6.7) against an independent implementation: Chromium encodes real VP8 and Opus with
// WebCodecs (a key frame every 30 frames, and a size change to 320×180 two seconds in), tools/WebmMux writes them with the
// recorder's WebM writer (BlueChat.Media.Recording), and Chromium plays the files back: duration, size, frames decoded,
// the size change, seeking, audio decoded.
// Run: cd tests/phase0 && node webm-browser.mjs   (builds and runs tools/WebmMux; writes out/recorded-*.webm)
import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const here = fileURLToPath(new URL('.', import.meta.url));
const repo = fileURLToPath(new URL('../../', import.meta.url));
mkdirSync(`${here}out`, { recursive: true });
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

const browser = await chromium.launch({ args: ['--autoplay-policy=no-user-gesture-required'] });
const page = await browser.newPage();
await page.route('http://localhost:9/**', (route) => {
  const name = new URL(route.request().url()).pathname.slice(1);
  if (name === '') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>lab</title>' });
  // Byte ranges as a web server sends them (Chromium seeks a media file only when it can ask for ranges).
  const body = readFileSync(`${here}out/${name}`);
  const range = /bytes=(\d+)-(\d*)/.exec(route.request().headers()['range'] ?? '');
  if (!range) return route.fulfill({ status: 200, contentType: 'video/webm', headers: { 'Accept-Ranges': 'bytes' }, body });
  const start = Number(range[1]);
  const end = range[2] ? Math.min(Number(range[2]), body.length - 1) : body.length - 1;
  return route.fulfill({ status: 206, contentType: 'video/webm', body: body.subarray(start, end + 1),
    headers: { 'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${body.length}` } });
});
await page.goto('http://localhost:9/');

// 1. Encode in the browser.
const coded = await page.evaluate(async () => {
  const b64 = (bytes) => { let s = ''; for (const x of bytes) s += String.fromCharCode(x); return btoa(s); };
  const video = { kind: 'video', width: 640, height: 360, frames: [] };
  const encoder = new VideoEncoder({
    output: (chunk) => { const d = new Uint8Array(chunk.byteLength); chunk.copyTo(d); video.frames.push({ t: Math.round(chunk.timestamp / 1000), key: chunk.type === 'key', data: b64(d) }); },
    error: (e) => { throw e; },
  });
  const configure = (w, h) => encoder.configure({ codec: 'vp8', width: w, height: h, bitrate: 600_000, framerate: 30 });
  configure(640, 360);
  for (let i = 0; i < 90; i++) {
    const [w, h] = i < 60 ? [640, 360] : [320, 180];
    if (i === 60) { await encoder.flush(); configure(w, h); }
    const canvas = new OffscreenCanvas(w, h);
    const g = canvas.getContext('2d');
    g.fillStyle = `hsl(${i * 4}, 70%, 50%)`; g.fillRect(0, 0, w, h);
    g.fillStyle = '#fff'; g.fillRect((i * 7) % w, h / 3, 40, 40);
    const frame = new VideoFrame(canvas, { timestamp: Math.round(i * 1e6 / 30) });
    encoder.encode(frame, { keyFrame: i % 30 === 0 });
    frame.close();
  }
  await encoder.flush();

  const audio = { kind: 'audio', frames: [] };
  const aenc = new AudioEncoder({
    output: (chunk) => { const d = new Uint8Array(chunk.byteLength); chunk.copyTo(d); audio.frames.push({ t: Math.round(chunk.timestamp / 1000), key: true, data: b64(d) }); },
    error: (e) => { throw e; },
  });
  aenc.configure({ codec: 'opus', sampleRate: 48000, numberOfChannels: 2, bitrate: 64000 });
  for (let i = 0; i < 150; i++) {
    const samples = new Float32Array(960 * 2);
    for (let s = 0; s < 960; s++) samples[s] = samples[960 + s] = 0.3 * Math.sin(2 * Math.PI * 440 * (i * 960 + s) / 48000);
    const data = new AudioData({ format: 'f32-planar', sampleRate: 48000, numberOfFrames: 960, numberOfChannels: 2, timestamp: Math.round(i * 20000), data: samples });
    aenc.encode(data);
    data.close();
  }
  await aenc.flush();
  return { video, audio };
});
check(coded.video.frames.length === 90 && coded.video.frames.filter((f) => f.key).length >= 3, `Chromium encoded ${coded.video.frames.length} VP8 frames`);
check(coded.audio.frames.length >= 140, `Chromium encoded ${coded.audio.frames.length} Opus frames`);

// 2. Write them with the recorder's writer.
for (const kind of ['video', 'audio']) {
  writeFileSync(`${here}out/frames-${kind}.json`, JSON.stringify(coded[kind]));
  console.log(execFileSync('dotnet', ['run', '--project', `${repo}tools/WebmMux`, '--', `${here}out/frames-${kind}.json`, `${here}out/recorded-${kind}.webm`],
    { encoding: 'utf8' }).trim());
}

// 3. Play them back.
const played = await page.evaluate(async () => {
  const load = (tag, src) => new Promise((resolve, reject) => {
    const el = document.createElement(tag);
    el.muted = tag === 'video';
    el.src = src;
    el.onloadedmetadata = () => resolve(el);
    el.onerror = () => reject(new Error(`${src}: ${el.error?.message ?? el.error?.code}`));
    document.body.append(el);
  });
  const video = await load('video', '/recorded-video.webm');
  const first = { duration: video.duration, width: video.videoWidth, height: video.videoHeight };
  let frames = 0;
  const sizes = new Set();
  const count = () => video.requestVideoFrameCallback(() => { frames++; sizes.add(`${video.videoWidth}x${video.videoHeight}`); count(); });
  count();
  await video.play();
  await new Promise((resolve) => { video.onended = resolve; setTimeout(resolve, 8000); });
  const quality = video.getVideoPlaybackQuality();
  video.currentTime = 1.5;
  await new Promise((resolve) => { video.onseeked = resolve; setTimeout(resolve, 3000); });
  const seekedTo = video.currentTime;

  const audio = await load('audio', '/recorded-audio.webm');
  const audioDuration = audio.duration;
  await audio.play();
  await new Promise((resolve) => setTimeout(resolve, 1200));
  return { first, frames, decoded: quality.totalVideoFrames, dropped: quality.droppedVideoFrames, sizes: [...sizes], ended: video.ended,
    seekedTo, audioDuration, audioBytes: audio.webkitAudioDecodedByteCount, audioTime: audio.currentTime };
});
console.log(JSON.stringify(played));
check(Math.abs(played.first.duration - 3.0) < 0.1, `video duration ${played.first.duration.toFixed(3)} s (3 s written)`);
check(played.first.width === 640 && played.first.height === 360, `video starts at ${played.first.width}×${played.first.height}`);
check(played.decoded >= 80, `Chromium decoded ${played.decoded} of 90 frames`);
check(played.sizes.includes('320x180'), `the size change to 320×180 came through (${played.sizes.join(', ')})`);
check(Math.abs(played.seekedTo - 1.5) < 0.2, `seeking with the Cues lands at ${played.seekedTo.toFixed(2)} s`);
check(Math.abs(played.audioDuration - 3.0) < 0.15, `audio duration ${played.audioDuration.toFixed(3)} s`);
check(played.audioBytes > 0 && played.audioTime > 0.5, `Opus decoded (${played.audioBytes} bytes, ${played.audioTime.toFixed(2)} s played)`);
await browser.close();
if (problems.length) { console.log(`\n${problems.length} problem(s)`); process.exit(1); }
console.log('\nall good');
