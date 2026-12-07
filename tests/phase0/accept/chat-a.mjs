// Acceptance group "chat-a" (docs/doi-chieu-teams.md 8.1, T-001…T-015) through the web app against BlueID dev, at both sizes.
//   PASSWORD=… node accept/chat-a.mjs   (A, B, C: sample members of acme.test; nothing of a real company)
import { runGroup, signIn, api, base, clearDrafts, until } from './lib.mjs';

const [loginA, loginB, loginC, loginD] = ['ana.nguyen@acme.test', 'ana.wang@acme.test', 'chloe.le@acme.test', 'aroha.nguyen@acme.test'];
const run = Date.now() % 100000;
const list = (page) => page.getByRole('complementary', { name: 'Danh sách trò chuyện' });
const phone = (size) => size.width < 600;
/** On a phone the open chat covers the list: back to it. */
async function toList(page, size) {
  if (!phone(size)) return;
  const back = page.getByRole('button', { name: 'Trở lại danh sách trò chuyện' }).filter({ visible: true });
  const newChat = page.getByRole('button', { name: 'Chat mới' }).filter({ visible: true });
  await back.or(newChat).first().waitFor();
  if (await back.count()) await back.first().click();
  await newChat.waitFor();
}
async function chatOptions(page, size, title) {
  await toList(page, size);
  await list(page).getByRole('button', { name: `Tuỳ chọn khác cho ${title}` }).click();
}
async function pickPeople(page, names) {
  const panel = page.getByRole('region', { name: 'Chat mới' });
  for (const name of names) {
    await panel.getByRole('textbox', { name: 'Tìm người' }).fill(name);
    await panel.getByRole('option', { name: new RegExp(name) }).first().click();
  }
  return panel;
}
const send = async (page, text) => {
  const box = page.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('textbox', { name: 'Soạn tin nhắn' });
  await box.click();
  await box.pressSequentially(text);
  await page.keyboard.press('Enter');
  // Sent: shown as one's own message, and the compose box is empty again.
  await page.locator('.bc-chat-message.is-own .bc-message-body').filter({ hasText: text }).last().waitFor();
  await until(async () => (await box.innerText()).trim() === '', 'the compose box empties after sending');
};


/** Opens a chat from the list by its title. */
async function openChat(page, size, title) {
  await toList(page, size);
  // The row's name is its title, perhaps after a presence word and before a subtitle ("1 tin chưa đọc", a draft); its options
  // button's name starts "Tuỳ chọn khác cho".
  const escaped = title.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  await list(page).getByRole('button', { name: new RegExp(`^(?!Tuỳ chọn)(\\S+ )?${escaped}`) }).first().click();
  await page.getByRole('heading', { name: title, exact: true }).waitFor();
}
async function members(page) {
  const panel = page.getByRole('region', { name: 'Người trong chat' });
  // The button toggles the panel: click, give it a moment to open, click again only if it did not.
  await until(async () => {
    if (await panel.isVisible().catch(() => false)) return true;
    await page.getByRole('button', { name: 'Người trong chat' }).click();
    return panel.waitFor({ timeout: 3000 }).then(() => true, () => false);
  }, 'people panel open', 30000);
  return panel;
}
/** No composer control lies under another one (BUG-100: at phone width the send button covered "send later"). */
async function composerClear(page) {
  const boxes = await page.locator('.bc-composer-footer').first().evaluate((footer) =>
    [...footer.querySelectorAll('button, select, input:not([type=file])')].map((el) => { const r = el.getBoundingClientRect(); return { name: el.getAttribute('aria-label') ?? el.textContent.trim(), l: r.left, r: r.right, t: r.top, b: r.bottom }; }));
  for (const [i, one] of boxes.entries()) for (const other of boxes.slice(i + 1)) {
    if (one.l < other.r - 1 && other.l < one.r - 1 && one.t < other.b - 1 && other.t < one.b - 1) throw new Error(`"${one.name}" overlaps "${other.name}"`);
  }
}
const chatsOf = async (page, query = '') => (await api(page, 'GET', `/api/v1/chats${query}`)).body.data;
const messagesOf = async (page, id) => (await api(page, 'GET', `/api/v1/chats/${id}/messages`)).body?.data?.messages;

async function setup(size) {
  const a = await signIn(loginA, size);
  const b = await signIn(loginB, size);
  const c = await signIn(loginC, size);
  const d = await signIn(loginD, size);
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc, md] = [await me(a), await me(b), await me(c), await me(d)];
  for (const p of [a, b, c, d]) await clearDrafts(p);
  await a.goto(`${base}/chat`);
  return { page: a, a, b, c, d, ma, mb, mc, md, group: `Nhóm thử ${run} ${size.name}`,
    close: async () => { for (const p of [a, b, c, d]) await p.context().close(); } };
}

const rows = [
  { id: 'T-001', title: 'Bắt đầu chat 1-1', shot: true, async check(x, size) {
    const { a, mb } = x;
    await toList(a, size);
    await a.getByRole('button', { name: 'Chat mới' }).click();
    const panel = await pickPeople(a, [mb.displayName]);
    await panel.getByRole('button', { name: 'Mở chat' }).first().click();
    await a.getByRole('heading', { name: mb.displayName, exact: true }).waitFor();
    await send(a, `Chào ${run} ${size.name}`);
    // The same chat again, never a second one.
    const direct = (await api(a, 'GET', '/api/v1/chats')).body.data.filter((c) => c.type === 0 && c.title === mb.displayName);
    if (direct.length !== 1) throw new Error(`${direct.length} one-to-one chats with B`);
    x.direct = direct[0].id;
  } },
  { id: 'T-002', title: 'Chat nhóm nhiều người', shot: true, async check(x, size) {
    const { a, mb, mc } = x;
    await toList(a, size);
    await a.getByRole('button', { name: 'Chat mới' }).click();
    const panel = await pickPeople(a, [mb.displayName, mc.displayName]);
    await panel.getByRole('textbox', { name: 'Tên nhóm' }).fill(x.group);
    await panel.getByRole('button', { name: 'Tạo chat nhóm' }).click();
    await a.getByRole('heading', { name: x.group }).waitFor();
    await send(a, `Chào cả nhóm ${run}`);
  } },
  { id: 'T-003', title: 'Đặt tên chat nhóm', async check(x, size) {
    const { a, b } = x;
    const panel = await members(a);
    x.group = `${x.group} đổi tên`;
    await panel.getByRole('textbox', { name: 'Tên nhóm' }).fill(x.group);
    await panel.getByRole('button', { name: 'Đổi tên' }).click();
    await a.getByRole('heading', { name: x.group, exact: true }).waitFor();
    const chat = (await chatsOf(b)).find((c) => c.title === x.group);
    if (!chat) throw new Error('B does not see the new name');
    x.groupId = chat.id;
    if (!(await messagesOf(b, chat.id)).some((m) => m.event)) throw new Error('no system message');
  } },
  { id: 'T-004', title: 'Ảnh của chat nhóm (emoji)', shot: true, async check(x, size) {
    const { a, b } = x;
    const panel = await members(a);
    await panel.getByRole('button', { name: 'Dùng emoji' }).click();
    await a.getByRole('dialog', { name: 'Dùng emoji' }).locator('.bc-emoji-grid button').first().click();
    await until(async () => (await chatsOf(b)).find((c) => c.id === x.groupId)?.imageVersion, 'B sees the group image');
    await toList(a, size);
    await list(a).locator('img').first().waitFor();
    await openChat(a, size, x.group);
  } },
  { id: 'T-005', title: 'Thêm người, không kèm lịch sử', async check(x, size) {
    const { a, d, md } = x;
    const panel = await members(a);
    await panel.getByRole('textbox', { name: 'Tìm người' }).fill(md.displayName);
    await a.getByRole('option', { name: new RegExp(md.displayName) }).first().click();
    await panel.getByRole('radio', { name: 'Không kèm lịch sử' }).check();
    await panel.getByRole('button', { name: 'Thêm', exact: true }).click();
    const seen = await until(() => messagesOf(d, x.groupId), 'D can read the chat');
    await until(async () => (await api(a, 'GET', `/api/v1/chats/${x.groupId}/members`)).body.data.some((m) => m.userId === md.userId), 'D is a member');
    if (seen.some((m) => m.bodyText?.startsWith('Chào cả nhóm'))) throw new Error('D sees history it was not given');
  } },
  { id: 'T-006', title: 'Xoá người khỏi chat (theo chính sách nhắn tin)', async check(x, size) {
    const { a, d, md, ma } = x;
    // Default policy: no remove action is offered (BUG-097).
    let panel = await members(a);
    await panel.getByRole('listitem').filter({ hasText: md.displayName }).waitFor();
    if (await panel.getByRole('button', { name: 'Xoá' }).count()) throw new Error('remove offered although the policy does not allow it');
    // A policy that allows it, for A only, made by the organisation's admin and removed afterwards.
    const admin = await signIn('admin@acme.test', size);
    const policy = (await api(admin, 'POST', '/api/v1/admin/policies', { type: 0, name: `Thử xoá người ${run} ${size.name}`, settings: { allowRemoveGroupChatMembers: true } })).body.data;
    try {
      await api(admin, 'POST', `/api/v1/admin/policies/${policy.id}/assignments`, { userIds: [ma.userId] });
      await a.reload();
      await openChat(a, size, x.group);
      panel = await members(a);
      const row = panel.getByRole('listitem').filter({ hasText: md.displayName });
      await row.getByRole('button', { name: 'Xoá' }).click();
      await row.waitFor({ state: 'detached' });
      const r = await api(d, 'POST', `/api/v1/chats/${x.groupId}/messages`, { clientMessageId: crypto.randomUUID(), text: 'vẫn ở đây?' });
      if (r.status < 400) throw new Error(`removed person could still send (${r.status})`);
    } finally {
      await api(admin, 'DELETE', `/api/v1/admin/policies/assignments/0/${ma.userId}`);
      await api(admin, 'DELETE', `/api/v1/admin/policies/${policy.id}`);
      await admin.context().close();
    }
  } },
  { id: 'T-007', title: 'Rời chat', async check(x, size) {
    const { c, a } = x;
    await c.goto(`${base}/chat`);
    await openChat(c, size, x.group);
    const panel = await members(c);
    c.once('dialog', (dialog) => dialog.accept());
    await panel.getByRole('button', { name: 'Rời chat' }).click();
    await a.waitForTimeout(1000);
    if ((await messagesOf(a, x.groupId)).filter((m) => m.event).length < 2) throw new Error('no "left" system message');
    if ((await messagesOf(c, x.groupId)).length === 0) throw new Error('C cannot read the old messages any more');
    return c;
  } },
  { id: 'T-008', title: 'Chat với chính mình', async check(x, size) {
    const { a } = x;
    await openChat(a, size, 'Chỉ mình tôi');
    await composerClear(a);
    await send(a, `Ghi chú ${run} ${size.name}`);
  } },
  { id: 'T-009', title: 'Ghim chat', async check(x, size) {
    const { a } = x;
    await chatOptions(a, size, x.group);
    await a.getByRole('menuitem', { name: 'Ghim' }).or(a.getByRole('button', { name: 'Ghim', exact: true })).first().click();
    await list(a).getByText('ĐÃ GHIM').waitFor();
    await chatOptions(a, size, x.group);
    await a.getByRole('menuitem', { name: 'Bỏ ghim' }).or(a.getByRole('button', { name: 'Bỏ ghim', exact: true })).first().click();
  } },
  { id: 'T-010', title: 'Ẩn chat, hiện lại khi có tin', async check(x, size) {
    const { a, b } = x;
    await chatOptions(a, size, x.group);
    await a.getByRole('menuitem', { name: 'Ẩn' }).or(a.getByRole('button', { name: 'Ẩn', exact: true })).first().click();
    await list(a).getByRole('button', { name: `Tuỳ chọn khác cho ${x.group}` }).waitFor({ state: 'detached' });
    await api(b, 'POST', `/api/v1/chats/${x.groupId}/messages`, { clientMessageId: crypto.randomUUID(), text: `Quay lại nhé ${run}` });
    await list(a).getByRole('button', { name: `Tuỳ chọn khác cho ${x.group}` }).waitFor({ timeout: 15000 });
  } },
  { id: 'T-011', title: 'Tắt thông báo một chat', shot: true, async check(x, size) {
    const { a } = x;
    await chatOptions(a, size, x.group);
    await a.getByRole('menuitem', { name: 'Tắt thông báo' }).or(a.getByRole('button', { name: 'Tắt thông báo', exact: true })).first().click();
    await list(a).getByRole('group', { name: 'Hiển thị' }).getByRole('button', { name: 'Đã tắt thông báo' }).click();
    await list(a).getByRole('button', { name: `Tuỳ chọn khác cho ${x.group}` }).waitFor();
    await list(a).getByRole('img', { name: 'Đã tắt thông báo' }).first().waitFor();
    await list(a).getByRole('group', { name: 'Hiển thị' }).getByRole('button', { name: 'Tất cả' }).click();
    await chatOptions(a, size, x.group);
    await a.getByRole('menuitem', { name: 'Bật thông báo' }).or(a.getByRole('button', { name: 'Bật thông báo', exact: true })).first().click();
  } },
  { id: 'T-012', title: 'Đánh dấu chưa đọc', async check(x, size) {
    const { a } = x;
    // Read first, so only the mark makes it unread.
    await openChat(a, size, x.group);
    await until(async () => { const c = (await chatsOf(a)).find((c) => c.id === x.groupId); return !c.markedUnread && c.unreadCount === 0; }, 'read before marking');
    await chatOptions(a, size, x.group);
    await a.getByRole('menuitem', { name: 'Đánh dấu chưa đọc' }).or(a.getByRole('button', { name: 'Đánh dấu chưa đọc', exact: true })).first().click();
    const flagged = async () => (await chatsOf(a)).find((c) => c.id === x.groupId);
    await until(async () => { const c = await flagged(); return c.markedUnread || c.unreadCount > 0; }, 'unread after marking');
    // A second session of A sees it unread too.
    const again = await signIn(loginA, size);
    const there = (await chatsOf(again)).find((c) => c.id === x.groupId);
    await again.context().close();
    if (!(there.markedUnread || there.unreadCount > 0)) throw new Error('other session does not see it unread');
    await openChat(a, size, x.group);
    await until(async () => { const c = await flagged(); return !c.markedUnread && c.unreadCount === 0; }, 'read again after opening');
  } },
  { id: 'T-013', title: 'Lọc danh sách', async check(x, size) {
    const { a } = x;
    await toList(a, size);
    const filters = list(a).getByRole('group', { name: 'Hiển thị' });
    for (const name of ['Chưa đọc', 'Chat', 'Cuộc họp', 'Đã tắt thông báo', 'Tất cả']) {
      await filters.getByRole('button', { name, exact: true }).click();
      if (await filters.getByRole('button', { name, exact: true }).getAttribute('aria-pressed') !== 'true') throw new Error(`${name} not pressed`);
    }
    await list(a).getByRole('button', { name: `Tuỳ chọn khác cho ${x.group}` }).waitFor();
  } },
  { id: 'T-014', title: 'Mục tự tạo', shot: true, async check(x, size) {
    const { a } = x;
    await toList(a, size);
    const name = `Mục ${run}`;
    a.once('dialog', (dialog) => dialog.accept(name));
    await list(a).getByRole('button', { name: 'Mục mới' }).click();
    await list(a).getByText(name.toUpperCase()).or(list(a).getByText(name)).first().waitFor();
    await chatOptions(a, size, x.group);
    await a.getByRole('menuitem', { name: `Chuyển tới ${name}` }).or(a.getByRole('button', { name: `Chuyển tới ${name}` })).first().click();
    await list(a).getByRole('button', { name: `Tuỳ chọn cho mục ${name}` }).click();
    a.once('dialog', (dialog) => dialog.accept());
    await a.getByRole('menuitem', { name: 'Xoá mục' }).or(a.getByRole('button', { name: 'Xoá mục' })).first().click();
    await list(a).getByRole('button', { name: `Tuỳ chọn cho mục ${name}` }).waitFor({ state: 'detached' });
    await list(a).getByRole('button', { name: `Tuỳ chọn khác cho ${x.group}` }).waitFor();
  } },
  { id: 'T-015', title: 'Gộp chat và kênh', shot: true, async check(x, size) {
    const { a } = x;
    // A is in a team, so its channels have something to show in the chat list.
    const teams = (await api(a, 'GET', '/api/v1/teams')).body.data ?? [];
    const team = teams[0]?.name ?? (await api(a, 'POST', '/api/v1/teams', { name: `Nhóm chat-a ${run}`, firstChannelName: 'Chung' })).body.data.name;
    const layout = async (label) => {
      await a.goto(`${base}/settings`);
      // An Ant Design select: open it, then choose the option from its pop-up list.
      await a.locator('.ant-select', { has: a.locator('#bc-chat-layout') }).click();
      await a.locator('.ant-select-item-option', { hasText: label }).click();
      await until(async () => (await api(a, 'GET', '/api/v1/me/settings')).body.data.chatLayout === (label.startsWith('Gộp') ? 'combined' : 'separate'), 'layout saved');
    };
    try {
      await layout('Gộp chung trong Chat');
      await a.goto(`${base}/chat`);
      const nav = a.getByRole('navigation', { name: 'Ứng dụng' });
      await nav.getByRole('link', { name: 'Trò chuyện' }).waitFor();
      if (await nav.getByRole('link', { name: 'Nhóm', exact: true }).count()) throw new Error('Teams still in the app bar');
      await toList(a, size);
      await list(a).getByText(/Nhóm và kênh/i).first().waitFor();
      await list(a).getByText(team).first().waitFor();
      await a.screenshot({ path: `${(await import('./lib.mjs')).outDir}chat-a-T-015-combined-${size.name}.png` });
    } finally {
      await layout('Tách riêng (Chat và Nhóm)');
      await a.goto(`${base}/chat`);
    }
    await a.getByRole('navigation', { name: 'Ứng dụng' }).getByRole('link', { name: 'Nhóm', exact: true }).waitFor({ timeout: 15000 });
  } },
];

await runGroup('chat-a', setup, rows, { only: process.env.ONLY?.split(',') });
