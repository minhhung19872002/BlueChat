// Helpers for the chat acceptance groups (web app in Vietnamese, acme.test sample people).
import { api, until } from './lib.mjs';

export const [loginA, loginB, loginC, loginD] = ['ana.nguyen@acme.test', 'ana.wang@acme.test', 'chloe.le@acme.test', 'aroha.nguyen@acme.test'];
export const list = (page) => page.getByRole('complementary', { name: 'Danh sách chat' });
export const phone = (size) => size.width < 600;
/** On a phone the open chat covers the list: back to it. */
export async function toList(page, size) {
  if (!phone(size)) return;
  const back = page.getByRole('button', { name: 'Trở lại danh sách chat' }).filter({ visible: true });
  const newChat = page.getByRole('button', { name: 'Chat mới' }).filter({ visible: true });
  await back.or(newChat).first().waitFor();
  if (await back.count()) await back.first().click();
  await newChat.first().waitFor();
}
export async function chatOptions(page, size, title) {
  // Right after loading, a phone may open the last chat over the list a moment later: go back and try again until the menu opens.
  await until(async () => {
    await toList(page, size);
    const opened = await list(page).getByRole('button', { name: `Tuỳ chọn khác cho ${title}` }).click({ timeout: 5000 }).then(() => true, () => false);
    return opened && await page.getByRole('menu').first().waitFor({ timeout: 2000 }).then(() => true, () => false);
  }, `options of ${title}`, 30000);
}
export async function pickPeople(page, names) {
  const panel = page.getByRole('region', { name: 'Chat mới' });
  for (const name of names) {
    await panel.getByRole('textbox', { name: 'Đến', exact: true }).fill(name);
    await panel.getByRole('option', { name: new RegExp(name) }).first().click();
  }
  return panel;
}
/** The first message makes the chat (T-993); people who already have one get it as soon as the message box is reached. */
export async function startChat(page, text) {
  const panel = page.getByRole('region', { name: 'Chat mới' });
  await panel.getByRole('textbox', { name: 'Soạn tin nhắn' }).click();
  await panel.waitFor({ state: 'detached', timeout: 3000 }).catch(() => undefined);
  await send(page, text);
}
export const send = async (page, text) => {
  const box = page.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('textbox', { name: 'Soạn tin nhắn' });
  await box.click();
  await box.pressSequentially(text);
  await page.keyboard.press('Enter');
  // Sent: shown as one's own message, and the compose box is empty again.
  await page.locator('.bc-chat-message.is-own .bc-message-body').filter({ hasText: text }).last().waitFor();
  await until(async () => (await box.innerText()).trim() === '', 'the compose box empties after sending');
};


/** The compose box's other tools: a phone keeps them behind "+" (T-922). */
export async function allTools(page) {
  const more = page.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('button', { name: 'Thêm công cụ' });
  if (await more.isVisible() && await more.getAttribute('aria-expanded') !== 'true') await more.click();
}
/** Shows a message's actions: on hover, or by a tap on a touch screen, which has no hover. */
export async function showActions(message) {
  await message.scrollIntoViewIfNeeded();
  await message.hover();
  if (!(await message.locator('.bc-chat-actions').isVisible())) await message.click({ position: { x: 5, y: 5 } });
}
/** A button in a team's row of the team list: with a mouse it comes with the pointer (BUG-204). */
export async function teamTool(page, team, name) {
  const row = page.getByRole('complementary', { name: 'Nhóm và kênh' }).locator('.bc-team-row').filter({ hasText: team }).first();
  await row.hover();
  await row.getByRole('button', { name }).click();
}
/** Presses one of the call's controls, also one kept behind "Tuỳ chọn khác". */
export async function pressControl(page, name) {
  const call = page.getByRole('region', { name: 'Cuộc gọi' });
  const button = call.getByRole('button', { name, exact: true }).last();
  if (!(await button.isVisible())) await call.getByRole('button', { name: 'Tuỳ chọn khác', exact: true }).last().click();
  await button.click();
}
/** Opens a chat from the list by its title. */
export async function openChat(page, size, title) {
  await toList(page, size);
  // The row's name is its title, perhaps after a presence word and before a subtitle ("1 tin chưa đọc", a draft); its options
  // button's name starts "Tuỳ chọn khác cho".
  const escaped = title.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  // Right after loading, a phone may open the last chat over the list a moment later, even after the row was clicked: go back
  // and try again until this chat's heading shows.
  const row = list(page).getByRole('button', { name: new RegExp(`^(?!Tuỳ chọn)(\\S+ )?${escaped}`) }).first();
  const heading = page.getByRole('heading', { name: title, exact: true });
  await until(async () => {
    await toList(page, size);
    const clicked = await row.click({ timeout: 5000 }).then(() => true, () => false);
    return clicked && await heading.waitFor({ timeout: 5000 }).then(() => true, () => false);
  }, `open ${title}`, 45000);
}
export async function members(page) {
  const panel = page.getByRole('region', { name: 'Người trong chat' });
  // The button toggles the panel: click, give it a moment to open, click again only if it did not.
  await until(async () => {
    if (await panel.isVisible().catch(() => false)) return true;
    const button = page.getByRole('button', { name: 'Người trong chat' });
    // A phone keeps it behind "more" (T-922).
    if (!(await button.isVisible())) await page.getByRole('button', { name: 'Tuỳ chọn khác cho chat này' }).click();
    await button.click();
    return panel.waitFor({ timeout: 3000 }).then(() => true, () => false);
  }, 'people panel open', 30000);
  return panel;
}
/** No composer control lies under another one (BUG-100: at phone width the send button covered "send later"). */
export async function composerClear(page) {
  const boxes = await page.locator('.bc-composer-footer').first().evaluate((footer) =>
    [...footer.querySelectorAll('button, select, input:not([type=file])')].map((el) => { const r = el.getBoundingClientRect(); return { name: el.getAttribute('aria-label') ?? el.textContent.trim(), l: r.left, r: r.right, t: r.top, b: r.bottom }; }));
  for (const [i, one] of boxes.entries()) for (const other of boxes.slice(i + 1)) {
    if (one.l < other.r - 1 && other.l < one.r - 1 && one.t < other.b - 1 && other.t < one.b - 1) throw new Error(`"${one.name}" overlaps "${other.name}"`);
  }
}
export const chatsOf = async (page, query = '') => (await api(page, 'GET', `/api/v1/chats${query}`)).body.data;
export const messagesOf = async (page, id) => (await api(page, 'GET', `/api/v1/chats/${id}/messages`)).body?.data?.messages;
