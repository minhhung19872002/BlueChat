// Phase 6 browser test (docs/00 D33 lát 3): three browsers join one call on the real media node (tools/CallLab) and each
// must decode the other two people's video and receive their audio, never their own.
// Start: dotnet run --project tools/CallLab   then: node call-browsers.mjs   → out/call-<browser>.json, exit 1 on failure.
// BROWSERS=chromium,firefox (default both); MIX=1 puts one Firefox among Chromium peers; PEOPLE=9 TILES=4 W=320 for the
// group-call acceptance (spec §14: nine people). LATE=1 turns cameras on 3 s after joining; SHARE=1 has the first
// person share a screen. SIMULCAST=1 sends three layers; LAYER=0|1|2 asks every tile for one.
import { chromium, firefox } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';
import { randomUUID } from 'node:crypto';

const base = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const outName = process.env.OUT ?? '';
mkdirSync('out', { recursive: true });
const launchers = {
  chromium: () => chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream'] }),
  firefox: () => firefox.launch({ firefoxUserPrefs: {
    'media.navigator.streams.fake': true, 'media.navigator.permission.disabled': true,
    'media.peerconnection.ice.obfuscate_host_addresses': false } }),
};
const PEOPLE = Number(process.env.PEOPLE ?? 3), TILES = Number(process.env.TILES ?? 2), WIDTH = Number(process.env.W ?? 640);
const DURATION = Number(process.env.DURATION ?? 10000); // ms measured after everyone joined
const MIN_FRAMES = Number(process.env.MIN_FRAMES ?? 90);   // ≥ 3 s of each remote video at 30 fps after 10 s
const MIN_AUDIO = Number(process.env.MIN_AUDIO ?? 150);    // ≥ 3 s of 20 ms Opus packets per remote voice
// Bad-network thresholds (spec §12, docs/00 D35): share of video time frozen, share of audio concealed.
const MAX_FREEZE = Number(process.env.MAX_FREEZE ?? 1), MAX_CONCEAL = Number(process.env.MAX_CONCEAL ?? 1);

/** Freeze share over all received video tiles, concealed-audio share over all received voices. */
function quality(r) {
  const video = r.inbound.filter(s => s.kind === 'video'), audio = r.inbound.filter(s => s.kind === 'audio' && s.samples > 0);
  const freeze = video.length ? video.reduce((a, s) => a + s.freezeSeconds, 0) / (video.length * DURATION / 1000) : 0;
  const conceal = audio.length ? audio.reduce((a, s) => a + s.concealed, 0) / audio.reduce((a, s) => a + s.samples, 0) : 0;
  return { freeze: Math.round(freeze * 1000) / 1000, conceal: Math.round(conceal * 1000) / 1000, freezes: video.reduce((a, s) => a + s.freezes, 0) };
}

function judge(r, peers) {
  const problems = [];
  if (r.connection !== 'connected') problems.push(`connection ${r.connection}`);
  if (r.errors.length) problems.push(`errors ${r.errors.join(',')}`);
  if (r.roster.length !== peers) problems.push(`roster ${r.roster.join(',')}`);
  // Camera tiles (a shared screen has its own check below and a lower frame rate).
  const screenSsrcs = (r.slots?.video ?? []).filter(s => (s.participant ?? '').startsWith('screen:')).map(s => s.ssrc);
  const video = r.inbound.filter(s => s.kind === 'video' && !screenSsrcs.includes(s.ssrc) && s.frames >= MIN_FRAMES && s.width > 0);
  if (video.length < Math.min(peers - 1, TILES - screenSsrcs.length)) problems.push(`decoded video from ${video.length} of ${Math.min(peers - 1, TILES)} tiles`);
  const audio = r.inbound.filter(s => s.kind === 'audio' && s.packets >= MIN_AUDIO);
  if (audio.length < Math.min(peers - 1, 3)) problems.push(`audio from ${audio.length} of ${peers - 1} others`);
  const carried = [...(r.slots?.audio ?? []), ...(r.slots?.video ?? [])].map(s => s.participant);
  if (carried.includes(r.participant)) problems.push('receives its own media');
  // BUG-063: under loss the node's receiver reports must say so for audio and video (or Opus FEC never starts).
  if (process.env.EXPECT_LOSS === '1') {
    for (const kind of ['remote-audio', 'remote-video']) {
      const reported = r.inbound.filter(s => s.kind === kind);
      if (!reported.some(s => s.lost > 0)) problems.push(`no loss reported for ${kind}`);
    }
  }
  // SHARE=1: the first person shares a screen; everyone else decodes it on a "screen:" tile (T-136).
  if (process.env.SHARE === '1' && !r.name.endsWith('-0')) {
    const screenSlot = (r.slots?.video ?? []).find(s => (s.participant ?? '').startsWith('screen:'));
    const decoded = screenSlot && r.inbound.find(s => s.kind === 'video' && s.ssrc === screenSlot.ssrc);
    if (!decoded || decoded.frames < 30) problems.push(`shared screen not decoded (${decoded?.frames ?? 'no slot'})`);
  }
  const q = quality(r);
  if (q.freeze > MAX_FREEZE) problems.push(`video frozen ${q.freeze}`);
  if (q.conceal > MAX_CONCEAL) problems.push(`audio concealed ${q.conceal}`);
  return problems;
}

const names = (process.env.BROWSERS ?? 'chromium,firefox').split(',');
let ok = true;
for (const bname of names) {
  const kinds = Array.from({ length: PEOPLE }, (_, i) => process.env.MIX === '1' && bname === 'chromium' && i === PEOPLE - 1 ? 'firefox' : bname);
  const browsers = Object.fromEntries(await Promise.all([...new Set(kinds)].map(async k => [k, await launchers[k]()])));
  const call = randomUUID();
  try {
    const pages = [];
    for (const [i, k] of kinds.entries()) {
      const page = await browsers[k].newPage();
      page.on('console', m => { if (m.type() === 'error') console.log(`[${k}#${i}] ${m.text()}`); });
      const extra = (process.env.SIMULCAST === '1' ? '&simulcast=1' : '') + (process.env.LAYER ? `&layer=${process.env.LAYER}` : '')
        + (process.env.LATE === '1' ? '&late=1' : '') + (process.env.SHARE === '1' && i === 0 ? '&share=1' : '');
      await page.goto(`${base}?call=${call}&name=${k}-${i}&tiles=${TILES}&w=${WIDTH}${extra}`);
      await page.waitForFunction(() => typeof window.callResult === 'function', null, { timeout: 30000 });
      pages.push(page);
    }
    const WARMUP = Number(process.env.WARMUP ?? 0);
    const results = await Promise.all(pages.map(p => p.evaluate(([ms, w]) => window.callResult(ms, w), [DURATION, WARMUP])));
    const server = await (await fetch(new URL('status', base))).json();
    const verdicts = results.map((r, i) => ({ who: `${kinds[i]}#${i}`, problems: judge(r, kinds.length) }));
    writeFileSync(`out/call-${bname}-${PEOPLE}${process.env.MIX === '1' ? '-mix' : ''}${outName}.json`, JSON.stringify({ results, server, verdicts }, null, 2));
    for (const v of verdicts) {
      const q = quality(results[verdicts.indexOf(v)]);
      console.log(`${v.who}: ${v.problems.length ? 'FAIL ' + v.problems.join('; ') : 'ok'} (frozen ${q.freeze}, ${q.freezes} freezes, audio concealed ${q.conceal})`);
      if (v.problems.length) ok = false;
    }
    await Promise.all(pages.map(p => p.evaluate(() => window.hangUp())));
  } finally {
    await Promise.all(Object.values(browsers).map(b => b.close()));
  }
}
console.log(ok ? 'CALL: PASS' : 'CALL: FAIL');
process.exit(ok ? 0 : 1);
