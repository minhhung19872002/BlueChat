// Acceptance group "files" (docs/doi-chieu-teams.md 8.7: T-120…T-124) through the web app against BlueID dev, at both sizes.
// Resuming an interrupted upload and the byte-signature checks are judged by FileUploadTests (integration) as well.
//   PASSWORD=… node accept/files.mjs   (A and B share a chat; C is outside it: sample members of acme.test)
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC } from './chat-lib.mjs';

const run = Date.now() % 100000;
const list = (page) => page.getByRole('region', { name: 'Danh sách tệp' });
const views = (page) => page.getByRole('group', { name: 'Những tệp nào' });
const item = (page, name) => list(page).getByRole('button', { name: new RegExp(name.replace(/[.]/g, '\\.')) }).first();
const detail = (page, name) => page.getByRole('complementary', { name });
const composer = (page) => page.getByRole('form', { name: 'Soạn tin nhắn' });
// A 1×1 PNG: an image the server recognises from its bytes.
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64');
const pdf = Buffer.from(['%PDF-1.4', '1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj', '2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj',
  '3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj', 'trailer<</Root 1 0 R>>', '%%EOF', ''].join('\n'));
/** A tenth of a second of silence as 8 kHz mono WAV. */
const wav = (() => {
  const data = Buffer.alloc(1600), head = Buffer.alloc(44);
  head.write('RIFF', 0); head.writeUInt32LE(36 + data.length, 4); head.write('WAVEfmt ', 8); head.writeUInt32LE(16, 16);
  head.writeUInt16LE(1, 20); head.writeUInt16LE(1, 22); head.writeUInt32LE(8000, 24); head.writeUInt32LE(16000, 28);
  head.writeUInt16LE(2, 32); head.writeUInt16LE(16, 34); head.write('data', 36); head.writeUInt32LE(data.length, 40);
  return Buffer.concat([head, data]);
})();

/** A sends files in the chat with B through the compose box. */
async function sendFiles(x, files, text) {
  const { a } = x;
  await a.goto(`${base}/chat?c=${x.direct}`);
  await a.getByRole('heading', { name: x.mb.displayName, exact: true }).waitFor();
  await composer(a).getByLabel('Tệp đính kèm').setInputFiles(files);
  const box = composer(a).getByRole('textbox', { name: 'Soạn tin nhắn' });
  await box.click();
  await box.pressSequentially(text);
  await a.keyboard.press('Enter');
}
async function filesScreen(page, view = 'Gần đây') {
  await page.goto(`${base}/files`);
  await views(page).getByRole('button', { name: view }).click();
  await until(async () => (await views(page).getByRole('button', { name: view }).getAttribute('aria-pressed')) === 'true', view);
}
/** On a phone the details open over the list; this brings the list back. */
async function back(page) {
  const button = page.getByRole('button', { name: 'Trở lại danh sách tệp' });
  if (await button.isVisible().catch(() => false)) await button.click();
}

async function setup(size) {
  const [a, b, c] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc] = [await me(a), await me(b), await me(c)];
  const direct = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
  const names = { text: `ghi-chu-${run}-${size.name}.txt`, image: `anh-${run}-${size.name}.png`, pdf: `tai-lieu-${run}-${size.name}.pdf`,
    audio: `ghi-am-${run}-${size.name}.wav` };
  return { page: a, a, b, c, ma, mb, mc, direct, names };
}

const rows = [
  { id: 'T-120', title: 'Tải lên, tải xuống tệp', shot: true, async check(x) {
    const { a, b, names } = x;
    await sendFiles(x, [{ name: names.text, mimeType: 'text/plain', buffer: Buffer.from(`nội dung ${run}`) },
      { name: names.image, mimeType: 'image/png', buffer: png }, { name: names.pdf, mimeType: 'application/pdf', buffer: pdf },
      { name: names.audio, mimeType: 'audio/wav', buffer: wav }], `tệp ${run}`);
    await a.locator('.bc-chat-message.is-own').filter({ hasText: names.text }).first().waitFor({ timeout: 30000 });
    // B, who reads the chat, downloads it from the Files screen.
    await filesScreen(b);
    await item(b, names.text).click();
    const [download] = await Promise.all([b.waitForEvent('download'), detail(b, names.text).getByRole('button', { name: 'Tải xuống', exact: true }).click()]);
    const got = await download.path().then((p) => import('node:fs').then((fs) => fs.readFileSync(p, 'utf8')));
    if (got !== `nội dung ${run}`) throw new Error(`downloaded ${got}`);
  } },
  { id: 'T-121', title: 'Xem trước văn bản, ảnh, PDF, âm thanh', async check(x) {
    const { b, names } = x;
    await filesScreen(b);
    await item(b, names.text).click();
    await detail(b, names.text).getByRole('button', { name: 'Xem trước', exact: true }).click();
    await b.getByLabel(`Xem trước ${names.text}`).getByText(`nội dung ${run}`).waitFor();
    await back(b);
    await item(b, names.image).click();
    await detail(b, names.image).getByRole('button', { name: 'Xem trước', exact: true }).click();
    await detail(b, names.image).getByRole('img', { name: names.image }).waitFor();
    if (!(await detail(b, names.image).getByRole('img', { name: names.image }).evaluate((img) => img.complete && img.naturalWidth === 1))) throw new Error('the image did not load');
    await back(b);
    await item(b, names.pdf).click();
    await detail(b, names.pdf).getByRole('button', { name: 'Xem trước', exact: true }).click();
    await detail(b, names.pdf).locator(`iframe[title="Bản xem trước của ${names.pdf}"]`).waitFor();
    await back(b);
    await item(b, names.audio).click();
    await detail(b, names.audio).getByRole('button', { name: 'Xem trước', exact: true }).click();
    const audio = detail(b, names.audio).locator(`audio[aria-label="${names.audio}"]`);
    await audio.waitFor();
    await until(() => audio.evaluate((el) => el.readyState >= 1 && el.duration > 0), 'the audio loads');
  } },
  { id: 'T-123', title: 'Màn hình Tệp: gần đây, tôi đã chia sẻ, lọc, sắp xếp', async check(x) {
    const { a, b, names } = x;
    await filesScreen(a, 'Tôi đã chia sẻ');
    await item(a, names.text).waitFor();
    await filesScreen(b, 'Tôi đã chia sẻ');
    if (await item(b, names.text).count()) throw new Error('B sees A\'s file as shared by B');
    await filesScreen(a, 'Gần đây');
    await list(a).getByLabel('Tìm tệp').fill(`anh-${run}`);
    await item(a, names.image).waitFor();
    if (await item(a, names.text).count()) throw new Error('the name filter kept another file');
    await list(a).getByLabel('Tìm tệp').fill('');
    await list(a).getByRole('combobox', { name: 'Sắp xếp tệp' }).selectOption({ label: 'Tên tệp' });
    await item(a, names.image).waitFor();
    // C reads neither chat nor file.
    await filesScreen(x.c, 'Gần đây');
    if (await item(x.c, names.text).count()) throw new Error('C sees the file');
  } },
  { id: 'T-122', title: 'Phiên bản, đổi tên, sao chép liên kết, xoá tệp', async check(x) {
    const { a, b, names } = x;
    await a.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: base });
    await filesScreen(a, 'Tôi đã chia sẻ');
    await item(a, names.text).click();
    // A new version keeps the file where it is; B downloads the new content; the old one comes back by restoring it.
    await detail(a, names.text).getByLabel(`Tải lên phiên bản mới của ${names.text}`).setInputFiles({ name: names.text, mimeType: 'text/plain', buffer: Buffer.from(`bản hai ${run}`) });
    await detail(a, names.text).getByRole('status').getByText('Đã lưu phiên bản.').waitFor({ timeout: 30000 });
    await detail(a, names.text).getByRole('button', { name: 'Lịch sử phiên bản' }).click();
    const history = detail(a, names.text).getByRole('list', { name: `Các phiên bản của ${names.text}` });
    await history.getByText(/Phiên bản 2 \(hiện tại\)/).waitFor();
    await filesScreen(b);
    await item(b, names.text).click();
    const [newer] = await Promise.all([b.waitForEvent('download'), detail(b, names.text).getByRole('button', { name: 'Tải xuống', exact: true }).click()]);
    if (await newer.path().then((p) => import('node:fs').then((fs) => fs.readFileSync(p, 'utf8'))) !== `bản hai ${run}`) throw new Error('B did not get the new version');
    await back(b);
    await history.getByRole('listitem').filter({ hasText: 'Phiên bản 1' }).getByRole('button', { name: 'Khôi phục' }).click();
    await history.getByText(/Phiên bản 3 \(hiện tại\)/).waitFor({ timeout: 30000 });
    await back(a);
    await filesScreen(a, 'Tôi đã chia sẻ');
    await item(a, names.text).click();
    await detail(a, names.text).getByRole('button', { name: 'Sao chép liên kết' }).click();
    await a.getByRole('status').getByText(/Đã sao chép liên kết/).waitFor();
    const renamed = `doi-ten-${run}-${x.size.name}.txt`;
    a.once('dialog', (dialog) => dialog.accept(renamed));
    await detail(a, names.text).getByRole('button', { name: 'Đổi tên', exact: true }).click();
    await back(a);
    await item(a, renamed).waitFor();
    await filesScreen(b);
    await item(b, renamed).waitFor();
    // A program's name is refused.
    await filesScreen(a, 'Tôi đã chia sẻ');
    await item(a, renamed).click();
    a.once('dialog', (dialog) => dialog.accept(`chay-${run}.exe`));
    await detail(a, renamed).getByRole('button', { name: 'Đổi tên', exact: true }).click();
    await a.getByRole('status').getByText('Không đổi được tên tệp. Hãy thử tên khác.').waitFor();
    a.once('dialog', (dialog) => dialog.accept());
    await detail(a, renamed).getByRole('button', { name: 'Xoá', exact: true }).click();
    await until(async () => { await filesScreen(b); return (await item(b, renamed).count()) === 0; }, 'gone for B', 30000);
  } },
  { id: 'T-124', title: 'Chặn tệp chương trình', async check(x) {
    const { a } = x;
    await sendFiles(x, [{ name: `cai-dat-${run}.exe`, mimeType: 'application/octet-stream', buffer: Buffer.from('MZ\x90\x00\x03\x00\x00\x00') }], `chương trình ${run}`);
    // Said above the compose box, with "Thử lại" and "Bỏ".
    await a.getByText(`Chưa gửi được cai-dat-${run}.exe`).waitFor({ timeout: 30000 });
    const messages = (await api(a, 'GET', `/api/v1/chats/${x.direct}/messages`)).body.data.messages;
    if (messages.some((m) => JSON.stringify(m).includes(`cai-dat-${run}.exe`))) throw new Error('the program was sent');
    await a.getByRole('button', { name: 'Bỏ', exact: true }).first().click();
  } },
];

await runGroup('files', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
