// Phase 6 browser test (docs/00 D33 lát 3): three browsers join one call on the real media node (tools/CallLab) and each
// must decode the other two people's video and receive their audio, never their own.
// Start: dotnet run --project tools/CallLab   then: node call-browsers.mjs   → out/call-<browser>.json, exit 1 on failure.
// BROWSERS=chromium,firefox (default both); MIX=1 puts one Firefox among Chromium peers.
import { chromium, firefox } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';
import { randomUUID } from 'node:crypto';

const base = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
mkdirSync('out', { recursive: true });
const launchers = {
  chromium: () => chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream'] }),
  firefox: () => firefox.launch({ firefoxUserPrefs: {
    'media.navigator.streams.fake': true, 'media.navigator.permission.disabled': true,
    'media.peerconnection.ice.obfuscate_host_addresses': false } }),
};
const MIN_FRAMES = 90;   // ≥ 3 s of each remote video at 30 fps after 10 s
const MIN_AUDIO = 150;   // ≥ 3 s of 20 ms Opus packets per remote voice

function judge(r, peers) {
  const problems = [];
  if (r.connection !== 'connected') problems.push(`connection ${r.connection}`);
  if (r.errors.length) problems.push(`errors ${r.errors.join(',')}`);
  if (r.roster.length !== peers) problems.push(`roster ${r.roster.join(',')}`);
  const video = r.inbound.filter(s => s.kind === 'video' && s.frames >= MIN_FRAMES && s.width > 0);
  if (video.length < peers - 1) problems.push(`decoded video from ${video.length} of ${peers - 1} others`);
  const audio = r.inbound.filter(s => s.kind === 'audio' && s.packets >= MIN_AUDIO);
  if (audio.length < Math.min(peers - 1, 3)) problems.push(`audio from ${audio.length} of ${peers - 1} others`);
  const carried = [...(r.slots?.audio ?? []), ...(r.slots?.video ?? [])].map(s => s.participant);
  if (carried.includes(r.participant)) problems.push('receives its own media');
  return problems;
}

const names = (process.env.BROWSERS ?? 'chromium,firefox').split(',');
let ok = true;
for (const bname of names) {
  const kinds = process.env.MIX === '1' && bname === 'chromium' ? ['chromium', 'chromium', 'firefox'] : [bname, bname, bname];
  const browsers = Object.fromEntries(await Promise.all([...new Set(kinds)].map(async k => [k, await launchers[k]()])));
  const call = randomUUID();
  try {
    const pages = [];
    for (const [i, k] of kinds.entries()) {
      const page = await browsers[k].newPage();
      page.on('console', m => { if (m.type() === 'error') console.log(`[${k}#${i}] ${m.text()}`); });
      await page.goto(`${base}?call=${call}&name=${k}-${i}&tiles=2`);
      await page.waitForFunction(() => typeof window.callResult === 'function', null, { timeout: 30000 });
      pages.push(page);
    }
    const results = await Promise.all(pages.map(p => p.evaluate(() => window.callResult(10000))));
    const server = await (await fetch(new URL('status', base))).json();
    const verdicts = results.map((r, i) => ({ who: `${kinds[i]}#${i}`, problems: judge(r, kinds.length) }));
    writeFileSync(`out/call-${bname}${process.env.MIX === '1' ? '-mix' : ''}.json`, JSON.stringify({ results, server, verdicts }, null, 2));
    for (const v of verdicts) {
      console.log(`${v.who}: ${v.problems.length ? 'FAIL ' + v.problems.join('; ') : 'ok'}`);
      if (v.problems.length) ok = false;
    }
    await Promise.all(pages.map(p => p.evaluate(() => window.hangUp())));
  } finally {
    await Promise.all(Object.values(browsers).map(b => b.close()));
  }
}
console.log(ok ? 'CALL: PASS' : 'CALL: FAIL');
process.exit(ok ? 0 : 1);
