// Acceptance group "chat-b" (docs/doi-chieu-teams.md 8.1, T-016…T-030): composing and acting on messages, through the web
// app against BlueID dev, at both sizes.
//   PASSWORD=… node accept/chat-b.mjs   (A, B, C: sample members of acme.test; nothing of a real company)
import { runGroup, signIn, api, base, clearDrafts, until } from './lib.mjs';
import { loginA, loginB, loginC, list, phone, toList, send, openChat, composerClear, chatsOf, messagesOf, allTools, showActions } from './chat-lib.mjs';

const run = Date.now() % 100000;
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64');
const composer = (page) => page.getByRole('form', { name: 'Soạn tin nhắn' });
const box = (page) => composer(page).getByRole('textbox', { name: 'Soạn tin nhắn' });
const own = (page, text) => page.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
const theirs = (page, text) => page.locator('.bc-chat-message:not(.is-own)').filter({ hasText: text }).last();
/** A message's action: hover it first, the actions show on hover or focus. */
async function act(page, message, label) {
  await showActions(message);
  // The bar of actions is on screen in full (BUG-103 kept it on one row above the message).
  const bar = await message.locator('.bc-chat-actions').boundingBox();
  const width = page.viewportSize().width;
  if (bar && (bar.x < 0 || bar.x + bar.width > width + 1)) throw new Error(`message actions off screen (${Math.round(bar.x)}–${Math.round(bar.x + bar.width)} of ${width})`);
  await message.getByRole('button', { name: label, exact: true }).click();
}
/** The newest message B can read in the chat, as the API gives it (what another person's app would show). */
const lastOf = async (page, id) => (await messagesOf(page, id)).filter((m) => !m.event).at(-1);
async function setFormatting(page, on) {
  await allTools(page);
  const toggle = composer(page).getByRole('button', { name: 'Định dạng', exact: true });
  if ((await toggle.getAttribute('aria-pressed')) !== String(on)) await toggle.click();
}

async function setup(size) {
  const a = await signIn(loginA, size);
  const b = await signIn(loginB, size);
  const c = await signIn(loginC, size);
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc] = [await me(a), await me(b), await me(c)];
  for (const p of [a, b]) await clearDrafts(p);
  const group = `Soạn thử ${run} ${size.name}`;
  const created = (await api(a, 'POST', '/api/v1/chats/group', { title: group, participantIds: [mb.userId, mc.userId] })).body.data;
  const hello = `Chào A ${run} ${size.name}`;
  await api(b, 'POST', `/api/v1/chats/${created.id}/messages`, { clientMessageId: crypto.randomUUID(), text: hello });
  await a.goto(`${base}/chat?c=${created.id}`);
  await a.getByRole('heading', { name: group, exact: true }).waitFor();
  await c.context().close();
  return { page: a, a, b, ma, mb, group, groupId: created.id, hello };
}

const rows = [
  { id: 'T-016', title: 'Định dạng chữ đầy đủ', shot: true, async check(x) {
    const { a, b, groupId } = x;
    await setFormatting(a, true);
    const toolbar = a.getByRole('toolbar', { name: 'Định dạng' });
    await box(a).click();
    await toolbar.getByRole('button', { name: 'Đậm' }).click();
    await box(a).pressSequentially(`đậm ${run}`);
    await toolbar.getByRole('button', { name: 'Đậm' }).click();
    await toolbar.getByRole('button', { name: 'Nghiêng' }).click();
    await box(a).pressSequentially(' nghiêng');
    await toolbar.getByRole('button', { name: 'Nghiêng' }).click();
    await a.keyboard.press('Enter');
    await toolbar.getByRole('button', { name: 'Danh sách dấu đầu dòng' }).click();
    await box(a).pressSequentially('mục một');
    await a.keyboard.press('Enter');
    await a.keyboard.press('Enter');
    a.once('dialog', (dialog) => dialog.accept('https://example.com/bluechat'));
    await box(a).pressSequentially('liên kết');
    await a.keyboard.press('Shift+Home');
    await toolbar.getByRole('button', { name: 'Liên kết' }).click();
    await a.keyboard.press('End');
    await a.keyboard.press('Enter');
    await toolbar.getByRole('button', { name: 'Chèn bảng' }).click();
    await box(a).pressSequentially('ô bảng');
    // The expanded box keeps Enter for new lines; Ctrl+Enter sends.
    await a.keyboard.press('Control+Enter');
    await own(a, `đậm ${run}`).waitFor();
    await setFormatting(a, false);
    const html = await until(async () => { const m = await lastOf(b, groupId); return m?.bodyHtml?.includes(`đậm ${run}`) && m.bodyHtml; }, 'B receives it');
    for (const tag of ['<strong>', '<em>', '<ul>', '<table>', 'href="https://example.com/bluechat"']) {
      if (!html.includes(tag)) throw new Error(`${tag} missing in ${html.slice(0, 300)}`);
    }
    const shown = own(a, `đậm ${run}`);
    for (const css of ['strong', 'em', 'ul li', 'table td', 'a[href="https://example.com/bluechat"]']) await shown.locator(css).first().waitFor();
  } },
  { id: 'T-017', title: 'Khối mã có tô màu', async check(x) {
    const { a, b, groupId } = x;
    await box(a).click();
    await box(a).pressSequentially('```js ');
    await box(a).pressSequentially(`const n${run} = 1;`);
    await a.keyboard.press('Control+Enter');
    const shown = own(a, `const n${run}`);
    await shown.locator('pre code').waitFor();
    // Highlighted by language: highlight.js marks keywords.
    await shown.locator('pre code .hljs-keyword').first().waitFor();
    const html = await until(async () => { const m = await lastOf(b, groupId); return m?.bodyHtml?.includes(`n${run}`) && m.bodyHtml; }, 'B receives it');
    if (!/<pre><code class="language-js/.test(html)) throw new Error(`no language-js code block: ${html.slice(0, 200)}`);
  } },
  { id: 'T-018', title: 'Gõ tắt định dạng (Markdown)', async check(x) {
    const { a } = x;
    await box(a).click();
    await box(a).pressSequentially(`**đậm${run}** và _nghiêng${run}_ `);
    await a.keyboard.press('Enter');
    const first = own(a, `đậm${run}`);
    await first.locator('strong', { hasText: `đậm${run}` }).waitFor();
    await first.locator('em', { hasText: `nghiêng${run}` }).waitFor();
    await box(a).click();
    await box(a).pressSequentially(`> trích${run}`);
    await a.keyboard.press('Control+Enter');
    await own(a, `trích${run}`).locator('blockquote').waitFor();
  } },
  { id: 'T-019', title: 'Emoji, dán và kéo thả ảnh', shot: true, async check(x) {
    const { a } = x;
    // Emoji from the picker goes into the text.
    await composer(a).getByRole('button', { name: 'Chọn emoji' }).click();
    const first = composer(a).getByRole('group', { name: 'Chọn emoji' }).getByRole('button', { name: /^Chèn / }).first();
    const picked = await first.innerText();
    await first.click();
    await box(a).pressSequentially(` emoji ${run}`);
    await a.keyboard.press('Enter');
    await own(a, `emoji ${run}`).filter({ hasText: picked.trim() }).waitFor();
    // A screenshot pasted, then a file dropped, become attachments.
    const editor = box(a);
    for (const [how, name] of [['paste', `dan-${run}.png`], ['drop', `tha-${run}.png`]]) {
      await editor.evaluate((el, { how, name, bytes }) => {
        const data = new DataTransfer();
        data.items.add(new File([new Uint8Array(bytes)], name, { type: 'image/png' }));
        el.dispatchEvent(how === 'paste'
          ? new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true })
          : new DragEvent('drop', { dataTransfer: data, bubbles: true, cancelable: true }));
      }, { how, name, bytes: [...PNG] });
      await composer(a).getByText(name).waitFor();
    }
    await box(a).click();
    await box(a).pressSequentially(`ảnh ${run}`);
    await a.keyboard.press('Enter');
    await until(async () => (await own(a, `ảnh ${run}`).locator('img').count()) >= 2, 'both images shown in the message', 30000);
    // Stickers: the organisation's own library opens from the compose box.
    await allTools(a);
    await composer(a).getByRole('button', { name: 'Sticker' }).click();
    await a.getByRole('dialog', { name: /Sticker/ }).or(a.getByRole('region', { name: /Sticker/ })).first().waitFor();
    await a.keyboard.press('Escape');
  } },
  { id: 'T-020', title: 'Gửi tệp, tải xuống theo quyền', async check(x) {
    const { a, b, groupId } = x;
    const text = `Báo cáo ${run}\n`;
    await composer(a).getByLabel('Tệp đính kèm', { exact: true }).setInputFiles([
      { name: `bao-cao-${run}.txt`, mimeType: 'text/plain', buffer: Buffer.from(text) },
      { name: `hinh-${run}.png`, mimeType: 'image/png', buffer: PNG },
    ]);
    await composer(a).getByText(`bao-cao-${run}.txt`).waitFor();
    await box(a).click();
    await box(a).pressSequentially(`tệp ${run}`);
    await a.keyboard.press('Enter');
    const shown = own(a, `tệp ${run}`);
    await shown.locator('img').first().waitFor({ timeout: 30000 });
    await shown.getByRole('button', { name: `Tải xuống bao-cao-${run}.txt` }).waitFor();
    // B, a member, downloads the same bytes through the app; someone outside the chat cannot.
    await b.goto(`${base}/chat?c=${groupId}`);
    const button = theirs(b, `tệp ${run}`).getByRole('button', { name: `Tải xuống bao-cao-${run}.txt` });
    await button.waitFor({ timeout: 30000 });
    const [download] = await Promise.all([b.waitForEvent('download'), button.click()]);
    const got = (await import('node:fs')).readFileSync(await download.path(), 'utf8');
    if (got !== text) throw new Error(`downloaded ${JSON.stringify(got.slice(0, 50))}`);
    if (download.suggestedFilename() !== `bao-cao-${run}.txt`) throw new Error(`file name ${download.suggestedFilename()}`);
    const fileId = (await messagesOf(b, groupId)).find((m) => m.bodyText?.includes(`tệp ${run}`)).attachments.find((f) => f.name.endsWith('.txt')).fileId;
    const outsider = await signIn('aroha.nguyen@acme.test', x.size);
    try {
      const denied = (await api(outsider, 'GET', `/api/v1/files/${fileId}/content`)).status;
      if (denied < 400) throw new Error(`someone outside the chat downloaded it (${denied})`);
    } finally { await outsider.context().close(); }
    // A program is refused.
    await composer(a).getByLabel('Tệp đính kèm', { exact: true }).setInputFiles([{ name: `chay-${run}.exe`, mimeType: 'application/octet-stream', buffer: Buffer.concat([Buffer.from('MZ'), Buffer.alloc(200)]) }]);
    await box(a).click();
    await box(a).pressSequentially(`chương trình ${run}`);
    await a.keyboard.press('Enter');
    await composer(a).getByRole('alert').or(a.getByRole('alert')).first().waitFor();
    if ((await messagesOf(a, groupId)).some((m) => m.bodyText?.includes(`chương trình ${run}`) && m.attachments?.length)) throw new Error('the program was sent');
    for (const remove of await composer(a).getByRole('button', { name: /^Bỏ / }).all()) await remove.click();
    await box(a).click();
    await a.keyboard.press('Control+A');
    await a.keyboard.press('Delete');
  } },
  { id: 'T-967', title: 'Tệp chưa gửi còn nguyên khi sang chat khác rồi quay lại', async check(x, size) {
    const { a, b, groupId, group } = x;
    const name = `cho-gui-${run}.txt`;
    await composer(a).getByLabel('Tệp đính kèm', { exact: true }).setInputFiles([{ name, mimeType: 'text/plain', buffer: Buffer.from('chờ gửi') }]);
    await composer(a).getByRole('button', { name: `Bỏ ${name}` }).waitFor();
    await openChat(a, size, 'Chỉ mình tôi');
    if (await composer(a).getByRole('button', { name: `Bỏ ${name}` }).count()) throw new Error('the file followed to another chat');
    await openChat(a, size, group);
    await composer(a).getByRole('button', { name: `Bỏ ${name}` }).waitFor();
    await composer(a).getByRole('button', { name: 'Gửi', exact: true }).click();
    await until(async () => JSON.stringify(await lastOf(b, groupId)).includes(name), 'B gets the file');
    if (await composer(a).getByRole('button', { name: `Bỏ ${name}` }).count()) throw new Error('the sent file is still in the box');
  } },
  { id: 'T-021', title: 'Sửa tin đã gửi', async check(x) {
    const { a, b, groupId } = x;
    await send(a, `bản đầu ${run}`);
    await act(a, own(a, `bản đầu ${run}`), 'Sửa tin nhắn');
    const edit = a.getByRole('textbox', { name: 'Sửa tin nhắn của bạn' });
    await edit.click();
    await a.keyboard.press('Control+A');
    await edit.pressSequentially(`bản sửa ${run}`);
    await a.locator('.bc-chat-edit').getByRole('button', { name: 'Lưu', exact: true }).click();
    await own(a, `bản sửa ${run}`).getByText('Đã sửa').waitFor();
    await until(async () => (await messagesOf(b, groupId)).some((m) => m.bodyText?.includes(`bản sửa ${run}`) && m.editedAt), 'B sees the edit');
  } },
  { id: 'T-022', title: 'Xoá tin, hoàn tác', async check(x) {
    const { a, b, groupId } = x;
    await send(a, `sẽ xoá ${run}`);
    const id = (await messagesOf(a, groupId)).find((m) => m.bodyText?.includes(`sẽ xoá ${run}`)).id;
    await act(a, own(a, `sẽ xoá ${run}`), 'Xoá tin nhắn');
    const gone = a.locator('.bc-chat-message.is-deleted.is-own').last();
    await gone.getByText('Tin nhắn này đã bị xoá.').waitFor();
    await until(async () => (await messagesOf(b, groupId)).find((m) => m.id === id)?.isDeleted, 'B sees it deleted');
    await gone.getByRole('button', { name: 'Hoàn tác' }).click();
    await own(a, `sẽ xoá ${run}`).waitFor();
    await until(async () => !(await messagesOf(b, groupId)).find((m) => m.id === id)?.isDeleted, 'B sees it back');
  } },
  { id: 'T-023', title: 'Trả lời một tin (trích dẫn)', async check(x) {
    const { a, b, groupId, hello } = x;
    await act(a, theirs(a, hello), 'Trả lời');
    await a.getByText(/Đang trả lời/).waitFor();
    await send(a, `trả lời ${run}`);
    await own(a, `trả lời ${run}`).locator('.bc-chat-quote', { hasText: hello }).waitFor();
    const reply = await until(async () => (await messagesOf(b, groupId)).find((m) => m.bodyText?.includes(`trả lời ${run}`)), 'B gets the reply');
    if (!reply.replyTo) throw new Error('the reply has no quoted message');
  } },
  { id: 'T-024', title: 'Chuyển tiếp tin', async check(x) {
    const { a, hello } = x;
    await act(a, theirs(a, hello), 'Chuyển tiếp');
    const bar = a.getByRole('group', { name: 'Chuyển tiếp' });
    await bar.waitFor();
    const target = bar.getByRole('combobox', { name: 'Chuyển tiếp tới' });
    const self = await target.locator('option').filter({ hasText: 'Chỉ mình tôi' }).first().getAttribute('value');
    await target.selectOption(self);
    await bar.getByRole('textbox', { name: 'Thêm ghi chú (không bắt buộc)' }).fill(`xem này ${run}`);
    await bar.getByRole('button', { name: 'Chuyển tiếp', exact: true }).click();
    await bar.waitFor({ state: 'detached' });
    const copy = await until(async () => (await messagesOf(a, self)).find((m) => m.bodyText?.includes(`xem này ${run}`)), 'the copy in "Just me"');
    if (!copy.forwarded?.length && !copy.forwarded) throw new Error('not marked as forwarded');
    await openChat(a, x.size, 'Chỉ mình tôi');
    // Named by the writer's name, though "Just me" does not know B (BUG-102).
    await a.locator('.bc-chat-forwarded').filter({ hasText: hello }).last().getByText(`Chuyển tiếp từ ${x.mb.displayName}`).waitFor();
    // The time on the copy leads to the original (T-980).
    await a.locator('.bc-chat-forwarded').filter({ hasText: hello }).last().locator('.bc-chat-source').click();
    await a.waitForURL((url) => url.pathname === '/chat' && url.searchParams.get('c') === x.groupId && url.searchParams.has('m'), { timeout: 15000 });
    await theirs(a, hello).waitFor();
  } },
  { id: 'T-025', title: 'Thả cảm xúc', async check(x) {
    const { a, b, groupId, hello } = x;
    const message = theirs(a, hello);
    await act(a, message, 'Thả cảm xúc');
    const quick = message.getByRole('group', { name: 'Thả cảm xúc' }).getByRole('button', { name: /^Thả / }).first();
    await quick.click();
    await message.locator('.bc-chat-reactions [aria-pressed="true"]').waitFor();
    await until(async () => (await messagesOf(b, groupId)).find((m) => m.bodyText === hello)?.reactions?.length > 0, 'B sees the reaction');
    // Pressing the chip again takes it back.
    await message.locator('.bc-chat-reactions [aria-pressed="true"]').click();
    await until(async () => (await messagesOf(b, groupId)).find((m) => m.bodyText === hello)?.reactions?.length === 0, 'reaction taken back');
  } },
  { id: 'T-026', title: 'Ghim tin cho mọi người', shot: true, async check(x) {
    const { a, b, groupId, hello } = x;
    await act(a, theirs(a, hello), 'Ghim cho mọi người');
    await a.getByRole('button', { name: 'Tới tin đã ghim' }).waitFor();
    await b.goto(`${base}/chat?c=${groupId}`);
    await b.getByRole('button', { name: 'Tới tin đã ghim' }).filter({ hasText: hello }).waitFor();
    await b.getByRole('button', { name: 'Tới tin đã ghim' }).click();
  } },
  { id: 'T-027', title: 'Lưu tin, mục Đã lưu', async check(x, size) {
    const { a, hello } = x;
    const saved = a.waitForResponse((r) => r.request().method() === 'PUT' && r.url().endsWith('/saved'), { timeout: 15000 });
    await act(a, theirs(a, hello), 'Lưu tin nhắn');
    if ((await saved.catch(() => null))?.status() !== 200) throw new Error('pressing "Lưu tin nhắn" saved nothing');
    await toList(a, size);
    await list(a).getByRole('button', { name: 'Đã lưu' }).click();
    await a.locator('.bc-chat-saved-item').filter({ hasText: hello }).first().waitFor();
    // Taking it out of Saved.
    await a.goto(`${base}/chat`);
    await openChat(a, size, x.group);
  } },
  { id: 'T-028', title: 'Khung soạn mở rộng với nút Định dạng', async check(x) {
    const { a } = x;
    const before = (await composer(a).boundingBox()).height;
    await setFormatting(a, true);
    await a.getByRole('toolbar', { name: 'Định dạng' }).waitFor();
    const after = (await composer(a).boundingBox()).height;
    if (after <= before) throw new Error(`the box did not grow (${before} → ${after})`);
    await composerClear(a);
    await setFormatting(a, false);
    await a.getByRole('toolbar', { name: 'Định dạng' }).waitFor({ state: 'detached' });
  } },
  { id: 'T-029', title: 'Nháp theo chat, đồng bộ thiết bị', async check(x, size) {
    const { a, group, groupId } = x;
    const text = `nháp ${run} ${size.name}`;
    await box(a).click();
    await box(a).pressSequentially(text);
    await until(async () => (await api(a, 'GET', '/api/v1/chats/drafts')).body.data?.some((d) => d.conversationId === groupId && d.text?.includes(text)), 'draft saved on the server');
    // The list shows it as a draft once another chat is open; another sign-in of the same person gets it in the box.
    await openChat(a, size, 'Chỉ mình tôi');
    await toList(a, size);
    await list(a).getByText(`Nháp: ${text}`).waitFor();
    const other = await signIn(loginA, size);
    try {
      await other.goto(`${base}/chat?c=${groupId}`);
      await other.getByRole('heading', { name: group, exact: true }).waitFor();
      await until(async () => (await box(other).innerText()).includes(text), 'the draft on the other device');
    } finally { await other.context().close(); }
    await openChat(a, size, group);
    await until(async () => (await box(a).innerText()).includes(text), 'the draft back in the box');
    await box(a).click();
    await a.keyboard.press('End');
    await a.keyboard.press('Enter');
    await own(a, text).waitFor();
    await until(async () => !(await api(a, 'GET', '/api/v1/chats/drafts')).body.data?.some((d) => d.conversationId === groupId && d.text), 'draft cleared after sending');
  } },
  { id: 'T-030', title: 'Hẹn giờ gửi', shot: true, async check(x) {
    const { a, b, groupId } = x;
    const at = (minutes) => a.evaluate((m) => {
      const d = new Date(Date.now() + m * 60000);
      const p = (n) => String(n).padStart(2, '0');
      return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
    }, minutes);
    const schedule = async (text, minutes) => {
      await box(a).click();
      await box(a).pressSequentially(text);
      await allTools(a);
      await composer(a).getByRole('button', { name: 'Gửi sau' }).click();
      await composer(a).getByLabel('Gửi lúc').fill(await at(minutes));
      await composer(a).getByRole('button', { name: /Hẹn giờ/ }).click();
      await a.getByRole('list', { name: 'Tin nhắn hẹn giờ' }).getByText(text).waitFor();
    };
    // One far ahead: changed, then cancelled. One two minutes ahead: sent by the server on time.
    await schedule(`hẹn xa ${run}`, 120);
    const scheduled = a.getByRole('list', { name: 'Tin nhắn hẹn giờ' }).getByRole('listitem').filter({ hasText: `hẹn xa ${run}` });
    await scheduled.getByRole('button', { name: 'Sửa' }).click();
    // While editing, the text is in a box, so the row is found by its box.
    const editing = a.getByRole('list', { name: 'Tin nhắn hẹn giờ' }).getByRole('listitem').filter({ has: a.getByRole('textbox', { name: 'Nội dung tin' }) });
    await editing.getByRole('textbox', { name: 'Nội dung tin' }).fill(`hẹn xa đã sửa ${run}`);
    // Every control of the row is on screen (BUG-101: at phone width Save and Cancel were past the right edge).
    const width = a.viewportSize().width;
    for (const control of await editing.locator('textarea, input, button').all()) {
      const r = await control.boundingBox();
      if (r.x < 0 || r.x + r.width > width + 1) throw new Error(`${await control.evaluate((el) => el.getAttribute('aria-label') ?? el.textContent)} is off screen (${Math.round(r.x)}–${Math.round(r.x + r.width)} of ${width})`);
    }
    await editing.getByRole('button', { name: 'Lưu' }).click();
    await a.getByRole('list', { name: 'Tin nhắn hẹn giờ' }).getByRole('textbox', { name: 'Nội dung tin' }).waitFor({ state: 'detached' });
    const changed = a.getByRole('list', { name: 'Tin nhắn hẹn giờ' }).getByRole('listitem').filter({ hasText: `hẹn xa đã sửa ${run}` });
    await changed.waitFor();
    await changed.getByRole('button', { name: /Huỷ/ }).click();
    await changed.waitFor({ state: 'detached' });
    await schedule(`hẹn gần ${run}`, 2);
    await until(async () => (await messagesOf(b, groupId)).some((m) => m.bodyText?.includes(`hẹn gần ${run}`)), 'the scheduled message arrives', 200000);
    await own(a, `hẹn gần ${run}`).waitFor({ timeout: 30000 });
  } },
];

await runGroup('chat-b', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check({ ...x, size }, size) })), { only: process.env.ONLY?.split(',') });
