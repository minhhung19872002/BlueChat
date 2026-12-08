// Cascading acceptance (docs/00 D62): a presenter on the origin node, VIEWERS people watching through an edge node that
// relays from it. Every viewer must decode the presenter's camera and receive their voice; the origin sees one relay and
// none of the viewers. Two labs sharing a signing key (scratch file):
//   dotnet run --project tools/CallLab -- --key lab.pem --node origin
//   dotnet run --project tools/CallLab -- --key lab.pem --node edge --http 5299 --udp 50020 --tcp 50021 --origin ws://127.0.0.1:5298 --origin-node origin
//   cd tests/phase0 && VIEWERS=6 node cascade-browsers.mjs        → out/cascade-<viewers>.json, exit 1 on failure.
import { chromium } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';
import { randomUUID } from 'node:crypto';

const origin = process.env.ORIGIN_URL ?? 'http://127.0.0.1:5298/';
const edge = process.env.EDGE_URL ?? 'http://127.0.0.1:5299/';
const VIEWERS = Number(process.env.VIEWERS ?? 4);
const DURATION = Number(process.env.DURATION ?? 10000);
const MIN_FRAMES = Number(process.env.MIN_FRAMES ?? 90);
const MIN_AUDIO = Number(process.env.MIN_AUDIO ?? 150);
const WIDTH = Number(process.env.W ?? 640);
mkdirSync('out', { recursive: true });

// One Chromium holds about fifteen call pages: a new one for every eight viewers.
const launch = () => chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream'] });
const browsers = [await launch()];
const call = process.env.CALL ?? randomUUID(); // CALL: join a call ViewerLoad (tools/ViewerLoad) also watches
let ok = true;
try {
  const open = async (base, name, extra, width = WIDTH, browser = browsers[0]) => {
    const page = await browser.newPage();
    page.on('console', m => { if (m.type() === 'error') console.log(`[${name}] ${m.text()}`); });
    await page.goto(`${base}?call=${call}&name=${name}&tiles=1&w=${width}${extra}`);
    await page.waitForFunction(() => typeof window.callResult === 'function', null, { timeout: 90000 });
    if (process.env.VERBOSE === '1') console.log(`opened ${name}`);
    return page;
  };
  // The presenter's camera at 1280×720 (Chrome sends fewer simulcast layers from small sources).
  const presenter = await open(origin, 'presenter', process.env.SIMULCAST === '1' ? '&simulcast=1' : '', Number(process.env.PRESENTER_W ?? 1280));
  const viewers = [];
  for (let i = 0; i < VIEWERS; i++) {
    if (i > 0 && i % 8 === 0) browsers.push(await launch());
    viewers.push(await open(edge, `viewer-${i}`, '&perm=view' + (process.env.LAYER ? `&layer=${process.env.LAYER}` : ''), WIDTH, browsers.at(-1)));
  }
  const WARMUP = Number(process.env.WARMUP ?? 3000);
  const [stage, ...audience] = await Promise.all([presenter, ...viewers].map(p => p.evaluate(([ms, w]) => window.callResult(ms, w), [DURATION, WARMUP])));
  const originStatus = await (await fetch(new URL('status', origin))).json();
  const edgeStatus = await (await fetch(new URL('status', edge))).json();
  const verdicts = audience.map(r => {
    const problems = [];
    if (r.connection !== 'connected') problems.push(`connection ${r.connection}`);
    if (!r.roster.includes('presenter')) problems.push(`roster ${r.roster.join(',')}`);
    const video = r.inbound.filter(s => s.kind === 'video' && s.frames >= MIN_FRAMES && s.width > 0);
    if (video.length < 1) problems.push(`presenter video not decoded (${r.inbound.filter(s => s.kind === 'video').map(s => s.frames).join(',')})`);
    const audio = r.inbound.filter(s => s.kind === 'audio' && s.packets >= MIN_AUDIO);
    if (audio.length < 1) problems.push('presenter audio not received');
    return { who: r.name, problems, frames: video[0]?.frames ?? 0, freezes: video[0]?.freezes ?? 0, width: video[0]?.width ?? 0 };
  });
  const room = originStatus.find(r => r.call === call);
  const relays = room?.relays?.length ?? 0;
  if (relays !== 1) { ok = false; console.log(`origin relays: ${relays} (expected 1)`); }
  if (stage.roster.some(n => n.startsWith('viewer'))) { ok = false; console.log('the origin roster shows edge viewers'); }
  writeFileSync(`out/cascade-${VIEWERS}.json`, JSON.stringify({ stage, audience, originStatus, edgeStatus, verdicts }, null, 2));
  for (const v of verdicts) {
    console.log(`${v.who}: ${v.problems.length ? 'FAIL ' + v.problems.join('; ') : 'ok'} (frames ${v.frames}, ${v.width} px wide, freezes ${v.freezes})`);
    if (v.problems.length) ok = false;
  }
  const edgeRoom = edgeStatus.find(r => r.call === call);
  console.log(`relay packets: origin sent ${room?.relays?.[0]?.packets ?? 0}, edge received ${edgeRoom?.upstream?.packets ?? 0}`);
  await Promise.all([presenter, ...viewers].map(p => p.evaluate(() => window.hangUp())));
} finally {
  await Promise.all(browsers.map(b => b.close()));
}
console.log(ok ? 'CASCADE: PASS' : 'CASCADE: FAIL');
process.exit(ok ? 0 : 1);
