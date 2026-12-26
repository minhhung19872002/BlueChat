// Phase 7 browser test: the real web call client (web/preview/LabCall.tsx) in Chromium against the real media node
// (tools/CallLab), for what goes through the node in a meeting: tiles, raised hands in order, reactions, mic/camera states,
// the spotlight, the connection-quality indicator and the "you're muted" notice (T-154, T-155, T-157, T-162, T-166, T-167).
// Start: dotnet run --project tools/CallLab   and   cd web && npx vite --port 5391   then: node web-meeting-lab.mjs
import { chromium } from 'playwright';
import { randomUUID } from 'node:crypto';

const lab = process.env.CALL_URL ?? 'http://127.0.0.1:5298/';
const web = process.env.WEB_URL ?? 'http://localhost:5391/';
const call = randomUUID();
// A steady tone as each person's microphone (Chromium's own fake mic only beeps briefly), a different pitch per person:
// with the same tone on both sides, echo cancellation takes the far end's tone for an echo and removes the near one too.
const { mkdirSync, writeFileSync } = await import('node:fs');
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
async function browserWith(hz) {
  const b = await chromium.launch({ args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream',
    '--autoplay-policy=no-user-gesture-required', `--use-file-for-fake-audio-capture=${tone(hz)}`] });
  browsers.push(b);
  return b;
}
const problems = [];
const check = (ok, what) => { if (!ok) problems.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

async function person(name, perm, role, hz) {
  const { ticket, participant } = await (await fetch(`${lab}ticket?call=${call}&name=${encodeURIComponent(name)}&perm=${perm}`)).json();
  const signal = lab.replace(/^http/, 'ws') + 'media/ws';
  const page = await (await (await browserWith(hz)).newContext({ locale: 'en-US' })).newPage();
  // Every control on the bar, as before T-944, so the steps below find them there.
  await page.addInitScript(() => localStorage.setItem('bc.call.controls', JSON.stringify({ order: ['share'], unpinned: [] })));
  page.on('console', (m) => { if (m.type() === 'error') console.log(`[${name}] ${m.text()}`); });
  await page.goto(`${web}preview.html?lab&signal=${encodeURIComponent(signal)}&ticket=${encodeURIComponent(ticket)}&participant=${participant}&role=${role}&call=${call}&name=${encodeURIComponent(name)}&perm=${perm}&lab-url=${encodeURIComponent(lab)}`);
  return { page, participant, name, context: page.context() };
}

const wait = (page, fn, arg, ms = 15000) => page.waitForFunction(fn, arg, { timeout: ms }).then(() => true, () => false);

try {
  const ann = await person('Ann', 'moderate', 0, 220);
  const bob = await person('Bob', '', 2, 330);
  // The preview's language is Vietnamese: the checks look at classes and icons, not labels.
  check(await wait(bob.page, () => document.querySelectorAll('.bc-call-tile').length === 1 && document.querySelector('.bc-call-tile video') !== null), 'Bob sees Ann\'s video tile');
  check(await wait(ann.page, () => document.querySelector('.bc-call-tile video') !== null), 'Ann sees Bob\'s video tile');

  // Hands in order: Bob first, then Ann; both see the same order.
  await bob.page.keyboard.press('Control+Shift+K');
  await ann.page.locator('.bc-call-controls button:has-text("✋")').click();
  check(await wait(ann.page, () => document.querySelector('.bc-call-tile .bc-call-hand')?.textContent?.includes('1') === true), 'Ann sees Bob\'s hand first');
  check(await wait(bob.page, () => document.querySelector('.bc-call-tile .bc-call-hand')?.textContent?.includes('2') === true), 'Bob sees Ann\'s hand second');

  // Real-time text (T-639): Ann turns it on (after confirming), it opens for Bob too; what she types shows on his side as she types it,
  // and becomes a line of the feed when she stops.
  ann.page.once('dialog', (dialog) => dialog.accept());
  await ann.page.locator('.bc-call-controls button:has-text("RTT")').click();
  check(await wait(bob.page, () => document.querySelector('.bc-call-rtt') !== null, undefined, 5000), 'RTT opens for Bob once Ann turns it on');
  await ann.page.locator('.bc-call-rtt textarea').pressSequentially('Xin chao', { delay: 40 });
  check(await wait(bob.page, () => document.querySelector('.bc-call-rtt-typing')?.textContent?.includes('Xin chao') === true, undefined, 5000), 'Bob sees Ann\'s text as she types');
  check(await wait(bob.page, () => document.querySelector('.bc-call-rtt-feed')?.textContent?.includes('Xin chao') === true
    && document.querySelector('.bc-call-rtt-typing') === null, undefined, 5000), 'Ann\'s text joins Bob\'s feed when she stops typing');
  // Its header also has the text style and the window of its own since T-845: the close button is the one with the cross.
  for (const { page } of [ann, bob]) {
    await page.locator('.bc-call-rtt header button').filter({ has: page.locator('.anticon-close') }).click();
    check(await wait(page, () => document.querySelector('.bc-call-rtt') === null, undefined, 5000), 'the RTT panel closes');
  }

  // Attendee chat (T-647): Ann writes one line; it reaches Bob through the node with her name, and she sees her own as hers.
  const commentsButton = (page) => page.locator('.bc-call-controls button').filter({ has: page.locator('.anticon-comment') });
  await commentsButton(ann.page).click();
  await commentsButton(bob.page).click();
  await ann.page.locator('.bc-call-comments input').fill('Chao moi nguoi');
  await ann.page.locator('.bc-call-comments input').press('Enter');
  check(await wait(bob.page, () => /Ann\s*Chao moi nguoi/.test(document.querySelector('.bc-call-comments ol')?.textContent ?? ''), undefined, 5000),
    'Bob reads Ann\'s comment with her name');
  check(await wait(ann.page, () => document.querySelector('.bc-call-comments ol li')?.textContent?.includes('Chao moi nguoi') === true, undefined, 5000),
    'Ann sees her comment come back');
  await commentsButton(ann.page).click();
  await commentsButton(bob.page).click();

  // A reaction from Ann flies on Bob's screen.
  await ann.page.locator('.bc-call-controls button').filter({ has: ann.page.locator('.anticon-like') }).click();
  await ann.page.locator('.bc-call-reaction-bar button').first().click();
  check(await wait(bob.page, () => document.querySelector('.bc-call-reaction') !== null, undefined, 5000), 'Bob sees Ann\'s reaction');

  // Bob turns his camera off: Ann learns it from the node (hide-camera-off then hides him).
  await bob.page.keyboard.press('Control+Shift+O');
  await ann.page.locator('.bc-call-controls button').filter({ has: ann.page.locator('.anticon-appstore') }).click();
  await ann.page.locator('.bc-call-view-menu input[type=checkbox]').nth(2).check();
  check(await wait(ann.page, () => document.querySelectorAll('.bc-call-grid .bc-call-tile').length === 0), 'Ann hides Bob once his camera is off');
  await ann.page.locator('.bc-call-view-menu input[type=checkbox]').nth(2).uncheck();

  // Ann (organiser) spotlights Bob: the star appears once the node has sent the spotlight back to everyone.
  await ann.page.locator('.bc-call-tile').first().hover();
  await ann.page.locator('.bc-call-tile-actions button').nth(1).click();
  check(await wait(ann.page, () => document.querySelector('.bc-call-tile .anticon-star[aria-label]') !== null), 'the spotlight reaches everyone (Ann sees it come back from the node)');

  // Connection quality from getStats, and the muted-talking notice from the fake microphone's tone.
  check(await wait(ann.page, () => document.querySelector('.bc-call-quality-good') !== null, undefined, 10000), 'Ann\'s connection reads good on loopback');
  await ann.page.keyboard.press('Control+Shift+M');
  check(await wait(ann.page, () => [...document.querySelectorAll('.bc-call-notice')].length > 0, undefined, 8000), 'Ann is told she is talking while muted');

  // Reconnecting (spec 9.3): Ann's signalling socket drops (as when the network or the node goes away; Chromium's offline
  // mode leaves loopback alone, so the socket is closed from the page). Her client gets a new ticket and a new peer
  // connection with the same microphone and camera, the node lets it replace the old one, and Bob sees her video again.
  const frames = () => bob.page.evaluate(() => {
    const v = document.querySelector('.bc-call-grid video');
    return v ? v.getVideoPlaybackQuality().totalVideoFrames : 0;
  });
  await ann.page.evaluate(() => { window.oldPeer = window.labConnection.pc; window.labConnection.ws.close(); });
  check(await wait(ann.page, () => window.labConnection.snapshot.state === 'reconnecting', undefined, 5000), 'Ann sees she is reconnecting');
  check(await wait(ann.page, () => window.labConnection.snapshot.state === 'connected' && window.labConnection.pc !== window.oldPeer, undefined, 30000),
    'Ann is connected again on a new peer connection');
  check(await ann.page.evaluate(() => window.labConnection.snapshot.hands.includes(window.labConnection.self)), 'Ann\'s raised hand came back with her');
  const before = await frames();
  await bob.page.waitForTimeout(3000);
  check((await frames()) > before + 30, 'Bob receives Ann\'s video again');
  check(await wait(ann.page, () => document.querySelector('.bc-call-grid video') !== null), 'Ann sees Bob again');

  // A bigger page (T-375): Bob shows sixteen people at a time; his client offers again with more receive-only video sections, the
  // node answers with a slot for each, and Ann's video keeps playing.
  const sections = () => bob.page.evaluate(() => (window.labConnection.pc.remoteDescription?.sdp.match(/^m=video/gm) ?? []).length);
  const sectionsBefore = await sections();
  await bob.page.locator('.bc-call-controls button').filter({ has: bob.page.locator('.anticon-appstore') }).click();
  // The menu has other lists too (where the gallery goes): this one offers page sizes.
  await bob.page.locator('.bc-call-view-menu select:has(option[value="16"])').selectOption('16');
  check(await wait(bob.page, () => (window.labConnection.pc.remoteDescription?.sdp.match(/^m=video/gm) ?? []).length >= 18, undefined, 10000),
    'Bob\'s client offers more video slots and the node answers them');
  const framesBig = await frames();
  await bob.page.waitForTimeout(3000);
  check((await frames()) > framesBig + 30, `Bob still receives Ann's video with the bigger page (sections ${sectionsBefore} → ${await sections()})`);

  // Speaking with the hand up (T-378): Bob's microphone hears his tone, so the notice comes and his hand goes down by itself.
  await bob.page.evaluate(() => { if (!window.labConnection.snapshot.micOn) window.labConnection.setMic(true); window.labConnection.setHand(true); });
  check(await wait(bob.page, () => [...document.querySelectorAll('.bc-call-notice')].some((n) => n.textContent.includes('tay sẽ được hạ')), undefined, 8000),
    'Bob is told his hand will be lowered after he spoke');
  check(await wait(ann.page, () => !window.labConnection.snapshot.hands.some((h) => h !== window.labConnection.self), undefined, 10000),
    'Bob\'s hand goes down by itself and Ann sees it');
} finally {
  await Promise.all(browsers.map((b) => b.close()));
}
if (problems.length) {
  console.log(`\n${problems.length} problem(s)`);
  process.exit(1);
}
console.log('\nall good');
