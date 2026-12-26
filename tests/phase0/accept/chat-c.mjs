// Acceptance group "chat-c" (docs/doi-chieu-teams.md 8.1: T-031, T-033, T-034, T-037…T-045): importance, mentions, receipts,
// typing, previews, polls, cards, chat tabs, search and the first unread message, through the web app against BlueID dev.
//   PASSWORD=… node accept/chat-c.mjs   (A, B, C: sample members of acme.test; nothing of a real company)
import { runGroup, signIn, api, base, clearDrafts, until } from './lib.mjs';
import { loginA, loginB, loginC, openChat, messagesOf, allTools, showActions } from './chat-lib.mjs';

const run = Date.now() % 100000;
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64');
/** A one-page PDF with no fonts or scripts. */
const PDF = Buffer.from('%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n');
/** A tenth of a second of silence as 8 kHz mono WAV. */
const WAV = (() => {
  const samples = 800, data = Buffer.alloc(samples * 2), head = Buffer.alloc(44);
  head.write('RIFF', 0); head.writeUInt32LE(36 + data.length, 4); head.write('WAVEfmt ', 8); head.writeUInt32LE(16, 16);
  head.writeUInt16LE(1, 20); head.writeUInt16LE(1, 22); head.writeUInt32LE(8000, 24); head.writeUInt32LE(16000, 28);
  head.writeUInt16LE(2, 32); head.writeUInt16LE(16, 34); head.write('data', 36); head.writeUInt32LE(data.length, 40);
  return Buffer.concat([head, data]);
})();
const composer = (page) => page.getByRole('form', { name: 'Soạn tin nhắn' });
const box = (page) => composer(page).getByRole('textbox', { name: 'Soạn tin nhắn' });
const own = (page, text) => page.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
const theirs = (page, text) => page.locator('.bc-chat-message:not(.is-own)').filter({ hasText: text }).last();
const say = (page, id, text) => api(page, 'POST', `/api/v1/chats/${id}/messages`, { clientMessageId: crypto.randomUUID(), text });
async function type(page, text) {
  await box(page).click();
  await box(page).pressSequentially(text);
}
async function sendTyped(page, text, marker = text) {
  await type(page, text);
  await page.keyboard.press('Enter');
  await own(page, marker).waitFor();
}
const open = async (page, x) => {
  await page.goto(`${base}/chat?c=${x.groupId}`);
  await page.getByRole('heading', { name: x.group, exact: true }).waitFor();
};

async function setup(size) {
  const a = await signIn(loginA, size);
  const b = await signIn(loginB, size);
  const c = await signIn(loginC, size);
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc] = [await me(a), await me(b), await me(c)];
  for (const p of [a, b]) await clearDrafts(p);
  const group = `Tin thử ${run} ${size.name}`;
  const created = (await api(a, 'POST', '/api/v1/chats/group', { title: group, participantIds: [mb.userId, mc.userId] })).body.data;
  await say(b, created.id, `Chào A ${run} ${size.name}`);
  const x = { page: a, a, b, c, ma, mb, group, groupId: created.id };
  await open(a, x);
  return x;
}

const rows = [
  { id: 'T-031', title: 'Đánh dấu tin quan trọng', async check(x) {
    const { a, b, groupId } = x;
    await allTools(a);
    await composer(a).getByRole('combobox', { name: 'Mức ưu tiên' }).selectOption({ label: 'Quan trọng' });
    await sendTyped(a, `quan trọng ${run}`);
    const message = own(a, `quan trọng ${run}`);
    await message.getByText('QUAN TRỌNG!').waitFor();
    await until(async () => (await messagesOf(b, groupId)).find((m) => m.bodyText?.includes(`quan trọng ${run}`))?.importance === 1, 'B gets it as important');
    // Back to standard by editing it.
    await showActions(message);
    await message.getByRole('button', { name: 'Sửa tin nhắn', exact: true }).click();
    await a.locator('.bc-chat-edit').getByRole('combobox', { name: 'Mức ưu tiên' }).selectOption({ label: 'Thường' });
    await a.locator('.bc-chat-edit').getByRole('button', { name: 'Lưu', exact: true }).click();
    await own(a, `quan trọng ${run}`).getByText('QUAN TRỌNG!').waitFor({ state: 'detached' });
    await until(async () => (await messagesOf(b, groupId)).find((m) => m.bodyText?.includes(`quan trọng ${run}`))?.importance === 0, 'B sees it standard again');
    if (await composer(a).getByRole('combobox', { name: 'Mức ưu tiên' }).inputValue() !== '0') throw new Error('the compose box kept the importance');
  } },
  { id: 'T-033', title: 'Nhắc tên @người', async check(x) {
    const { a, b, groupId, mb } = x;
    await type(a, `@${mb.displayName.split(' ')[0]}`);
    const option = a.getByRole('listbox').getByRole('option', { name: new RegExp(mb.displayName) }).first();
    await option.click();
    await box(a).pressSequentially(` xem giúp ${run}`);
    await a.keyboard.press('Enter');
    await own(a, `xem giúp ${run}`).locator('[data-type="mention"], .bc-mention, .mention').first().waitFor();
    const sent = await until(async () => (await messagesOf(b, groupId)).find((m) => m.bodyText?.includes(`xem giúp ${run}`)), 'B gets it');
    if (!sent.mentions?.some((m) => m.userId === mb.userId)) throw new Error(`B is not mentioned: ${JSON.stringify(sent.mentions)}`);
    // B is told in the activity feed.
    await b.goto(`${base}/activity`);
    await b.getByText(new RegExp(`đã nhắc tới bạn`)).first().waitFor();
    await b.getByText(`xem giúp ${run}`).first().waitFor();
  } },
  { id: 'T-034', title: '@mọi người', async check(x) {
    const { a, b, groupId } = x;
    await type(a, '@Mọi');
    await a.getByRole('listbox').getByRole('option', { name: /Mọi người/ }).first().click();
    await box(a).pressSequentially(` họp nhé ${run}`);
    await a.keyboard.press('Enter');
    await own(a, `họp nhé ${run}`).waitFor();
    const sent = await until(async () => (await messagesOf(b, groupId)).find((m) => m.bodyText?.includes(`họp nhé ${run}`)), 'B gets it');
    if (!sent.mentions?.some((m) => m.kind === 'everyone' || m.everyone || m.type === 'everyone')) throw new Error(`no everyone mention: ${JSON.stringify(sent.mentions)}`);
  } },
  { id: 'T-037', title: 'Đã gửi / đã xem', async check(x) {
    const { a, b } = x;
    await sendTyped(a, `đọc chưa ${run}`);
    const mark = own(a, `đọc chưa ${run}`).locator('.bc-chat-status-mark');
    await mark.filter({ hasText: 'Đã gửi' }).waitFor();
    // In a group "Seen" waits for everyone; who has read it shows on asking.
    await open(b, x);
    await theirs(b, `đọc chưa ${run}`).waitFor();
    await until(async () => {
      await mark.click();
      const shown = await own(a, `đọc chưa ${run}`).getByText(new RegExp(`Đã đọc: .*${x.mb.displayName}`)).waitFor({ timeout: 3000 }).then(() => true, () => false);
      if (!shown) await mark.click();
      return shown;
    }, 'B among the readers', 20000);
    await open(x.c, x);
    await theirs(x.c, `đọc chưa ${run}`).waitFor();
    await own(a, `đọc chưa ${run}`).locator('.bc-chat-status-mark').filter({ hasText: 'Đã xem' }).waitFor({ timeout: 30000 });
  } },
  { id: 'T-038', title: 'Đang gõ', async check(x) {
    const { a, b } = x;
    await open(b, x);
    await type(b, 'đang viết');
    await a.getByText(`${x.mb.displayName} đang nhập…`).waitFor();
    await box(b).press('Control+A');
    await box(b).press('Delete');
    await a.getByText(`${x.mb.displayName} đang nhập…`).waitFor({ state: 'detached', timeout: 15000 });
  } },
  { id: 'T-039', title: 'Xem trước liên kết', async check(x) {
    const { a } = x;
    await sendTyped(a, `https://example.com/?r=${run}${x.size.name}`, `example.com/?r=${run}`);
    await own(a, `example.com/?r=${run}`).locator('.bc-link-preview').waitFor({ timeout: 30000 });
    // A private address is not fetched (SSRF): no preview.
    await sendTyped(a, `http://127.0.0.1:5180/?r=${run}`, `127.0.0.1:5180/?r=${run}`);
    await a.waitForTimeout(4000);
    if (await own(a, `127.0.0.1:5180/?r=${run}`).locator('.bc-link-preview').count()) throw new Error('a private address got a preview');
  } },
  { id: 'T-040', title: 'Xem ảnh, phát âm thanh, xem PDF trong chat', shot: true, async check(x) {
    const { a } = x;
    await composer(a).getByLabel('Tệp đính kèm', { exact: true }).setInputFiles([
      { name: `anh-${run}.png`, mimeType: 'image/png', buffer: PNG },
      { name: `tai-lieu-${run}.pdf`, mimeType: 'application/pdf', buffer: PDF },
      { name: `ghi-am-${run}.wav`, mimeType: 'audio/wav', buffer: WAV },
    ]);
    await composer(a).getByText(`ghi-am-${run}.wav`).waitFor();
    await sendTyped(a, `ba tệp ${run}`);
    const message = own(a, `ba tệp ${run}`);
    await message.getByRole('img', { name: `anh-${run}.png` }).waitFor({ timeout: 30000 });
    // A small image's own buttons stay on the screen (BUG-218).
    const bar = await message.locator('.bc-image-actions').boundingBox();
    if (bar.x < 0 || bar.x + bar.width > a.viewportSize().width) throw new Error(`image actions off screen (${Math.round(bar.x)})`);
    await message.getByRole('button', { name: `Phát ghi-am-${run}.wav` }).click();
    await message.locator(`audio[aria-label="ghi-am-${run}.wav"]`).waitFor();
    await message.getByRole('button', { name: `Xem tai-lieu-${run}.pdf tại đây` }).click();
    await message.locator('iframe.bc-attachment-pdf-frame').waitFor();
  } },
  { id: 'T-041', title: 'Thăm dò trong chat', shot: true, async check(x) {
    const { a, b } = x;
    await allTools(a);
    await composer(a).getByRole('button', { name: 'Thăm dò mới' }).click();
    const form = a.getByRole('dialog').or(a.locator('form').filter({ has: a.getByRole('textbox', { name: 'Câu hỏi' }) })).first();
    await form.getByRole('textbox', { name: 'Câu hỏi' }).fill(`Ăn trưa ở đâu ${run}?`);
    await form.getByRole('textbox', { name: 'Lựa chọn 1' }).fill('Cơm');
    await form.getByRole('textbox', { name: 'Lựa chọn 2' }).fill('Phở');
    await form.getByRole('checkbox', { name: 'Chia sẻ kết quả với người trả lời' }).check();
    await form.getByRole('button', { name: 'Gửi', exact: true }).click();
    const poll = (page) => page.getByRole('group', { name: `Thăm dò: Ăn trưa ở đâu ${run}?` }).or(page.locator('.bc-chat-message').filter({ hasText: `Ăn trưa ở đâu ${run}?` })).last();
    await poll(a).waitFor();
    await open(b, x);
    await poll(b).getByRole('radio', { name: /Phở/ }).check();
    await poll(b).getByRole('button', { name: 'Gửi lựa chọn' }).click();
    await poll(b).getByText('Bạn đã chọn').or(poll(b).getByRole('button', { name: 'Đổi lựa chọn' })).first().waitFor();
    await poll(a).getByText('1 lượt trả lời').waitFor({ timeout: 20000 });
    await poll(a).getByRole('button', { name: 'Đóng thăm dò' }).click();
    await poll(a).getByText('Đã đóng').waitFor();
    await poll(b).getByText('Đã đóng').waitFor({ timeout: 20000 });
  } },
  { id: 'T-042', title: 'Thẻ ứng dụng (Adaptive Card) qua webhook', shot: true, async check(x) {
    const { a, groupId } = x;
    const hook = (await api(a, 'POST', '/api/v1/webhooks', { name: `CI ${run}`, conversationId: groupId })).body.data;
    try {
      const card = { type: 'message', attachments: [{ contentType: 'application/vnd.microsoft.card.adaptive', content: {
        type: 'AdaptiveCard', version: '1.5', body: [
          { type: 'TextBlock', text: `Bản dựng ${run} lỗi`, weight: 'bolder', size: 'large' },
          { type: 'FactSet', facts: [{ title: 'Nhánh', value: 'main' }] },
          { type: 'TextBlock', id: 'more', text: `Chi tiết ${run}`, isVisible: false },
        ],
        actions: [
          { type: 'Action.OpenUrl', title: 'Mở', url: 'https://example.com/build' },
          { type: 'Action.ToggleVisibility', title: 'Thêm', targetElements: ['more'] },
        ] } }] };
      const url = new URL(hook.url, base).toString();
      const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(card) });
      if (!r.ok) throw new Error(`webhook post ${r.status} ${await r.text()}`);
      const shown = a.locator('.bc-chat-message').filter({ hasText: `Bản dựng ${run} lỗi` }).last();
      await shown.waitFor({ timeout: 20000 });
      await shown.getByText('main').waitFor();
      await shown.getByRole('link', { name: 'Mở' }).waitFor();
      if (await shown.getByText(`Chi tiết ${run}`).isVisible()) throw new Error('a hidden element shows');
      await shown.getByRole('button', { name: 'Thêm' }).click();
      await shown.getByText(`Chi tiết ${run}`).waitFor();
    } finally {
      await api(a, 'DELETE', `/api/v1/webhooks/${hook.id}`);
    }
  } },
  { id: 'T-043', title: 'Tab Tệp, Ảnh trong chat', async check(x) {
    const { a } = x;
    const tabs = a.getByRole('tablist', { name: 'Các mục của chat' });
    await tabs.getByRole('tab', { name: 'Tệp' }).click();
    const panel = a.getByRole('tabpanel', { name: 'Tệp' });
    await panel.getByText(`tai-lieu-${run}.pdf`).first().waitFor();
    await panel.getByText(`anh-${run}.png`).or(panel.getByRole('img', { name: `anh-${run}.png` })).first().waitFor();
    await tabs.getByRole('tab', { name: 'Ảnh' }).click();
    const photos = a.getByRole('tabpanel', { name: 'Ảnh' });
    await photos.getByText(`anh-${run}.png`).or(photos.getByRole('img', { name: `anh-${run}.png` })).first().waitFor();
    if (await photos.getByText(`tai-lieu-${run}.pdf`).count()) throw new Error('a PDF among the photos');
    await tabs.getByRole('tab', { name: 'Trò chuyện' }).click();
  } },
  { id: 'T-044', title: 'Tìm trong chat (Ctrl+F), nhảy tới tin cũ', async check(x) {
    const { a, b, groupId } = x;
    // Something old enough to be outside the first page.
    await say(b, groupId, `mốc cũ ${run} ${x.size.name}`);
    for (let i = 0; i < 55; i++) await say(b, groupId, `lấp đầy ${i}`);
    await open(a, x);
    await a.locator('.bc-chat-message').filter({ hasText: 'lấp đầy 54' }).waitFor();
    await a.keyboard.press('Control+f');
    const search = a.getByRole('search').getByRole('textbox', { name: 'Tìm trong chat này' });
    await search.waitFor();
    // Without the accent marks, as people often type.
    await search.fill(`moc cu ${run}`);
    const hit = a.locator('.bc-chat-search-results').getByRole('button').filter({ hasText: `${run}` }).first();
    await hit.click();
    await theirs(a, `mốc cũ ${run} ${x.size.name}`).waitFor();
    await theirs(a, `mốc cũ ${run} ${x.size.name}`).evaluate((el) => new Promise((resolve, reject) => {
      const r = el.getBoundingClientRect();
      return r.bottom > 0 && r.top < innerHeight ? resolve() : reject(new Error('the found message is not on screen'));
    }));
  } },
  { id: 'T-045', title: 'Nhảy tới tin chưa đọc đầu tiên', async check(x) {
    const { a, b, groupId } = x;
    // A looks at another chat while B writes.
    const self = (await api(a, 'POST', '/api/v1/chats/self')).body.data.id;
    await a.goto(`${base}/chat?c=${self}`);
    await a.getByRole('heading', { name: 'Chỉ mình tôi', exact: true }).waitFor();
    await say(b, groupId, `chưa đọc đầu ${run} ${x.size.name}`);
    for (let i = 0; i < 60; i++) await say(b, groupId, `tiếp ${i}`);
    await open(a, x);
    const first = theirs(a, `chưa đọc đầu ${run} ${x.size.name}`);
    await a.locator('.bc-chat-message').filter({ hasText: 'tiếp 59' }).waitFor();
    const jump = a.getByRole('button', { name: 'Tới tin nhắn chưa đọc đầu tiên' });
    await jump.click();
    await first.waitFor();
    await first.evaluate((el) => { const r = el.getBoundingClientRect(); if (!(r.bottom > 0 && r.top < innerHeight)) throw new Error('not on screen'); });
  } },
];

await runGroup('chat-c', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check({ ...x, size }, size) })), { only: process.env.ONLY?.split(',') });
