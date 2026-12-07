// The organisation's stickers (docs/00 D82) end to end on the host-run dev stack against BlueID dev (CLAUDE.md "Sign in through
// BlueID dev"): A adds a sticker, finds it, sends it to B; B sees its image (also at 375 px); the messaging policy's two switches
// for B; A removes it and the sent message still shows it. Labels are matched in English and Vietnamese.
//   WEB_URL=http://localhost:5173 LOGIN_A=admin@acme.test LOGIN_B=ana.wang@acme.test PASSWORD=… node stickers-blueid.mjs
// → out/stickers-*.png and out/stickers.json; exit 1 on failure. A needs the admin role (policies); the policy it makes is removed.
import { chromium } from 'playwright';
import { mkdirSync, writeFileSync } from 'node:fs';
import { deflateSync } from 'node:zlib';

const base = process.env.WEB_URL ?? 'http://localhost:5173';
const [loginA, loginB, password] = [process.env.LOGIN_A ?? 'admin@acme.test', process.env.LOGIN_B ?? 'ana.wang@acme.test', process.env.PASSWORD];
if (!password) throw new Error('PASSWORD is required (BlueID dev sample password)');
mkdirSync('out', { recursive: true });
const steps = [];
const step = (name, detail = '') => { steps.push({ name, detail }); console.log(`ok  ${name} ${detail}`); };

/** A 96×96 PNG (a blue disc on transparency), made here so the test carries no image file. */
function png() {
  const size = 96;
  const rows = [];
  for (let y = 0; y < size; y++) {
    const row = Buffer.alloc(1 + size * 4);
    for (let x = 0; x < size; x++) {
      const inside = (x - 48) ** 2 + (y - 48) ** 2 < 40 ** 2;
      row.set(inside ? [0x1e, 0x6f, 0xd9, 0xff] : [0, 0, 0, 0], 1 + x * 4);
    }
    rows.push(row);
  }
  const crcTable = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
  const crc = (buffer) => { let c = 0xffffffff; for (const byte of buffer) c = crcTable[(c ^ byte) & 0xff] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
  const chunk = (type, data) => {
    const head = Buffer.alloc(8); head.writeUInt32BE(data.length, 0); head.write(type, 4, 'ascii');
    const tail = Buffer.alloc(4); tail.writeUInt32BE(crc(Buffer.concat([head.subarray(4), data])), 0);
    return Buffer.concat([head, data, tail]);
  };
  const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(size, 0); ihdr.writeUInt32BE(size, 4); ihdr.set([8, 6, 0, 0, 0], 8);
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), chunk('IHDR', ihdr),
    chunk('IDAT', deflateSync(Buffer.concat(rows))), chunk('IEND', Buffer.alloc(0))]);
}

// BlueID dev serves a certificate from its own Caddy CA.
const browser = await chromium.launch({ args: ['--ignore-certificate-errors'] });
async function signIn(login, viewport = { width: 1366, height: 768 }) {
  const context = await browser.newContext({ viewport, hasTouch: viewport.width < 600, ignoreHTTPSErrors: true });
  const page = await context.newPage();
  await page.goto(base);
  await page.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).click();
  await page.waitForURL((url) => url.origin !== new URL(base).origin, { timeout: 30000 });
  await page.locator('input[type=email], input[name=username], input[autocomplete=username]').first().fill(login);
  const secret = page.locator('input[type=password]');
  if (!(await secret.isVisible().catch(() => false))) { await page.keyboard.press('Enter'); await secret.waitFor(); }
  await secret.fill(password);
  await page.keyboard.press('Enter');
  await page.waitForURL((url) => url.origin === new URL(base).origin && !url.pathname.startsWith('/signin'), { timeout: 30000 })
    .catch(async (error) => { await page.screenshot({ path: `out/stickers-signin-${login.split('@')[0]}.png` }); throw new Error(`${login} stayed at ${page.url()}`, { cause: error }); });
  await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
  return page;
}
const api = (page, method, path, body) => page.evaluate(async ([m, p, b]) => {
  const res = await fetch(p, { method: m, headers: { 'Content-Type': 'application/json', 'X-BlueChat-Csrf': '1' }, body: b ? JSON.stringify(b) : undefined });
  return { status: res.status, body: await res.json().catch(() => null) };
}, [method, path, body]);
const stickerButton = (page) => page.getByRole('button', { name: /^Sticker(s)?$/ });
const picker = (page) => page.getByRole('dialog', { name: /^Sticker(s)?$/ });

let policyId = null;
let failed = null;
const a = await signIn(loginA);
const b = await signIn(loginB);
const bId = (await api(b, 'GET', '/api/v1/me')).body.data.userId;
const name = `Thử vẫy tay ${Date.now() % 100000}`;
try {
  const chat = (await api(a, 'POST', '/api/v1/chats/direct', { userId: bId })).body.data.id;

  // Add: A types half a sentence, opens the stickers, adds one with a name and an image.
  await a.goto(`${base}/chat?c=${chat}`);
  // The composer's own editor (the sticker picker adds a name field later).
  const box = a.locator('form.bc-composer').getByRole('textbox').first();
  await box.click();
  await box.pressSequentially('nửa câu');
  await stickerButton(a).click();
  await picker(a).waitFor();
  await picker(a).getByRole('textbox', { name: /^(Sticker name|Tên sticker)$/ }).fill(name);
  await picker(a).getByLabel(/^(Sticker image|Ảnh sticker)$/).setInputFiles({ name: 'wave.png', mimeType: 'image/png', buffer: png() });
  await picker(a).getByRole('button', { name: /^(Add sticker|Thêm sticker)$/ }).click();
  const send = picker(a).getByRole('button', { name: new RegExp(`^(Send sticker|Gửi sticker) ${name}$`) });
  await send.waitFor({ timeout: 10000 });
  step('added', name);

  // Find: a search by part of the name keeps only it.
  await picker(a).getByRole('searchbox').fill('vẫy tay ' + name.split(' ').at(-1));
  if (await picker(a).getByRole('button', { name: /^(Send sticker|Gửi sticker) / }).count() !== 1) throw new Error('search should leave one sticker');
  step('found by name');
  await a.screenshot({ path: 'out/stickers-picker.png' });

  // Send: one message holding the sticker; what A was typing stays.
  await send.click();
  // A sticker in the conversation, not one of the picker's tiles.
  const inChat = (page) => page.locator("xpath=//img[contains(@class,'bc-sticker') and not(ancestor::*[contains(@class,'bc-sticker-picker')])]");
  await inChat(a).last().waitFor({ timeout: 10000 });
  if (!(await box.innerText()).includes('nửa câu')) throw new Error('the typed text was lost');
  step('sent', 'typed text kept');
  await a.screenshot({ path: 'out/stickers-sent.png' });

  // B sees its image, at 375 px too.
  const phone = await signIn(loginB, { width: 375, height: 812 });
  await phone.goto(`${base}/chat?c=${chat}`);
  const seen = phone.getByRole('img', { name }).last();
  await seen.waitFor({ timeout: 15000 });
  const width = (await seen.boundingBox()).width;
  if (width > 375) throw new Error(`sticker ${width}px wide at 375 px`);
  await phone.screenshot({ path: 'out/stickers-375.png' });
  step('received at 375 px', `${Math.round(width)} px wide`);

  // Policy: stickers off for B — no library, no sending; then on but no adding.
  const sticker = (await api(a, 'GET', '/api/v1/stickers')).body.data.stickers.find((item) => item.name === name);
  const messaging = (await api(a, 'GET', '/api/v1/admin/policies')).body.data.filter((p) => p.type === 0 || p.type === 'Messaging');
  if (messaging.length === 0) {
    // The first policy of a type becomes everyone's default: make a neutral one first so the test one is not.
    await api(a, 'POST', '/api/v1/admin/policies', { type: 0, name: 'Global', settings: {} });
  }
  const created = await api(a, 'POST', '/api/v1/admin/policies', { type: 0, name: `Sticker test ${Date.now() % 100000}`, settings: { allowStickers: false } });
  if (created.status !== 200) throw new Error(`policy: ${created.status} ${JSON.stringify(created.body)}`);
  policyId = created.body.data.id;
  await api(a, 'POST', `/api/v1/admin/policies/${policyId}/assignments`, { userIds: [bId] });
  await b.goto(`${base}/chat?c=${chat}`);
  await stickerButton(b).click();
  await picker(b).getByText(/^(Stickers are turned off for you\.|Sticker đã bị tắt với bạn\.)$/).waitFor({ timeout: 10000 });
  const refused = await api(b, 'POST', `/api/v1/chats/${chat}/messages`, { clientMessageId: crypto.randomUUID(), text: name,
    html: `<p><span data-type="sticker" data-id="${sticker.key}">${name}</span></p>` });
  if (refused.status !== 400 || refused.body?.code !== 'sticker_invalid') throw new Error(`send with stickers off: ${refused.status}`);
  step('policy: stickers off', 'no library, send refused (sticker_invalid)');
  await api(a, 'PUT', `/api/v1/admin/policies/${policyId}`, { type: 0, name: created.body.data.name, settings: { allowUploadStickers: false } });
  await b.reload();
  await b.getByRole('navigation').first().waitFor();
  await stickerButton(b).click();
  await picker(b).getByRole('button', { name: new RegExp(`^(Send sticker|Gửi sticker) ${name}$`) }).waitFor({ timeout: 10000 });
  if (await picker(b).getByRole('button', { name: /^(Add sticker|Thêm sticker)$/ }).count() !== 0) throw new Error('adding should be off');
  step('policy: adding off', 'library shown, no add form');

  // Remove: A (who added it) takes it out; it leaves the library, the sent message still shows it.
  await a.reload();
  await a.getByRole('navigation').first().waitFor();
  await stickerButton(a).click();
  await picker(a).getByRole('button', { name: new RegExp(`^(Remove sticker|Gỡ sticker) ${name}$`) }).click();
  await picker(a).getByRole('button', { name: new RegExp(`^(Send sticker|Gửi sticker) ${name}$`) }).waitFor({ state: 'detached', timeout: 10000 });
  await a.keyboard.press('Escape');
  await inChat(a).last().waitFor({ timeout: 10000 });
  step('removed', 'gone from the library, still in the chat');
} catch (error) {
  failed = String(error?.stack ?? error);
  console.error(failed);
  await a.screenshot({ path: 'out/stickers-failure-a.png' }).catch(() => undefined);
  await b.screenshot({ path: 'out/stickers-failure-b.png' }).catch(() => undefined);
} finally {
  if (policyId) {
    await api(a, 'DELETE', `/api/v1/admin/policies/assignments/Messaging/${bId}`);
    await api(a, 'DELETE', `/api/v1/admin/policies/${policyId}`);
  }
  writeFileSync('out/stickers.json', JSON.stringify({ at: new Date().toISOString(), steps, failed }, null, 2));
  await browser.close();
}
process.exit(failed ? 1 : 0);
