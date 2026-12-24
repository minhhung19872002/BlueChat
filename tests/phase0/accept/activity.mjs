// Acceptance group "activity" (docs/doi-chieu-teams.md 8.4 activity and notifications, 8.5 presence: T-090…T-106) through
// the web app against BlueID dev, at both sizes. Server-only parts (Web Push encryption, the missed-activity email, the
// in-a-meeting state from the calendar) are judged by the integration tests named in the rows.
//   PASSWORD=… node accept/activity.mjs   (A and B: sample members of acme.test)
import { runGroup, signIn, api, base, until, fits } from './lib.mjs';
import { loginA, loginB, chatOptions, toList } from './chat-lib.mjs';

const run = Date.now() % 100000;
const feed = (page) => page.getByRole('complementary', { name: 'Dòng hoạt động' });
const activityOf = async (page, filter = 'All') => (await api(page, 'GET', `/api/v1/activity?filter=${filter}`)).body.data ?? [];
const settingsOf = async (page) => (await api(page, 'GET', '/api/v1/me/settings')).body.data;
const presenceOf = async (page, id) => (await api(page, 'GET', `/api/v1/presence?ids=${id}`)).body.data?.[0];
const myPresence = async (page) => (await api(page, 'GET', '/api/v1/presence/me')).body.data;
const accountMenu = async (page) => {
  // Nothing left open by an earlier step may cover the button.
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: /Trình đơn tài khoản/ }).click();
};
/** Sets an on/off switch to the wanted state (it saves at once). */
async function setSwitch(page, name, on) {
  const sw = page.getByRole('switch', { name });
  if (((await sw.getAttribute('aria-checked')) === 'true') !== on) await sw.click();
  await until(async () => ((await sw.getAttribute('aria-checked')) === 'true') === on, `${name} ${on}`);
}
/** The other person's status dot as B sees it in the chat with A (main content; B's own dot is in the app bar). */
const dotOf = (page, label) => page.locator('main').getByRole('img', { name: label }).first();
/** Makes a tab look hidden (or visible again) to the page, as when the window is minimised. */
const setHidden = (page, hidden) => page.evaluate((h) => {
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => (h ? 'hidden' : 'visible') });
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => h });
  document.dispatchEvent(new Event('visibilitychange'));
}, hidden);
async function status(page, name) {
  await accountMenu(page);
  const item = page.getByRole('menuitem', { name, exact: true });
  // A tap opens the submenu; tap again if it closed instead.
  await until(async () => {
    if (!(await item.isVisible())) await page.getByRole('menuitem', { name: /^Trạng thái/ }).click();
    await page.waitForTimeout(300);
    return item.isVisible();
  }, 'status submenu');
  await item.click();
}
async function statusSettings(page, tab) {
  await accountMenu(page);
  await page.getByRole('menuitem', { name: 'Cài đặt trạng thái' }).click();
  const dialog = page.getByRole('dialog', { name: 'Cài đặt trạng thái' });
  // The dialog may still be opening: click until the tab is the chosen one.
  await until(async () => {
    await dialog.getByRole('tab', { name: tab }).click();
    await page.waitForTimeout(300);
    return (await dialog.getByRole('tab', { name: tab }).getAttribute('aria-selected')) === 'true';
  }, `the ${tab} tab`);
  return dialog;
}
/** B opens the one-to-one chat with A, where A's status, message and out-of-office note show. */
async function bWithA(x) {
  await x.b.goto(`${base}/chat?c=${x.direct}`);
  await x.b.getByRole('heading', { name: x.ma.displayName, exact: true }).waitFor();
}
/** The status dot sits on the person's picture in the chat list; on a phone the list is behind the open chat. */
async function dotInList(x, label) {
  await toList(x.b, x.size);
  await dotOf(x.b, label).waitFor({ timeout: 75000 });
}
const toast = (page, text) => page.locator('.ant-notification-notice').filter({ hasText: text }).first();

async function setup(size) {
  const [a, b] = [await signIn(loginA, size), await signIn(loginB, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb] = [await me(a), await me(b)];
  const direct = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
  // A clean start: nothing set by an earlier run.
  await api(a, 'PUT', '/api/v1/presence/status', { status: null });
  await api(a, 'PUT', '/api/v1/presence/message', { message: null });
  await api(a, 'PUT', '/api/v1/presence/out-of-office', { start: null, end: null, message: null });
  const settings = await settingsOf(a);
  await api(a, 'PUT', '/api/v1/me/settings', { ...settings, missedActivityEmail: 'hourly', quietHours: { ...settings.quietHours, enabled: false, days: [] } });
  await api(a, 'DELETE', `/api/v1/chats/${direct}/mute`);
  await api(a, 'POST', '/api/v1/activity/read-all');
  await a.goto(`${base}/activity`);
  // Closed after each size: an open tab of B keeps beating as an active device (T-101, T-106).
  const x = { page: a, a, b, ma, mb, direct, teams: [], close: async () => {
    // Teams made by the rows go even when a row fails.
    for (const id of x.teams) await api(b, 'DELETE', `/api/v1/teams/${id}`).catch(() => undefined);
    await a.context().close(); await b.context().close();
  } };
  return x;
}

const rows = [
  { id: 'T-090', title: 'Dòng hoạt động: nhắc tên, cảm xúc, được thêm vào nhóm', shot: true, async check(x, size) {
    const { a, b, ma } = x;
    // B mentions A in their chat, reacts to A's message and adds A to a team.
    const mine = (await api(a, 'POST', `/api/v1/chats/${x.direct}/messages`, { clientMessageId: crypto.randomUUID(), text: `tin của A ${run}` })).body.data;
    await b.goto(`${base}/chat?c=${x.direct}`);
    await b.getByRole('heading', { name: ma.displayName, exact: true }).waitFor();
    const box = b.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('textbox', { name: 'Soạn tin nhắn' });
    await box.click();
    const option = b.getByRole('listbox').getByRole('option', { name: ma.displayName });
    // The suggestions come once the chat's people are loaded; type the mention again if they were not yet.
    await until(async () => {
      await box.press('Control+a');
      await box.press('Delete');
      await box.pressSequentially(`xem giúp ${run} @${ma.displayName.split(' ')[0]}`);
      return option.waitFor({ timeout: 4000 }).then(() => true, () => false);
    }, 'mention suggestions', 30000);
    await option.click();
    await box.press('Enter');
    await api(b, 'POST', `/api/v1/chats/${x.direct}/messages/${mine.id}/reactions`, { emoji: '👍' });
    const team = (await api(b, 'POST', '/api/v1/teams', { name: `Hoạt động ${run} ${size.name}`, firstChannelName: 'Chung', memberIds: [ma.userId] })).body.data;
    x.teams.push(team.id);
    await a.goto(`${base}/activity`);
    for (const text of [`${x.mb.displayName} đã nhắc tới bạn`, `${x.mb.displayName} đã thả 👍 vào tin của bạn`, `${x.mb.displayName} đã thêm bạn vào`]) {
      await feed(a).getByRole('button', { name: new RegExp(text) }).first().waitFor({ timeout: 30000 });
    }
    // An entry opens where it happened.
    await feed(a).getByRole('button', { name: new RegExp(`${x.mb.displayName} đã nhắc tới bạn`) }).first().click();
    await a.getByRole('button', { name: 'Mở tới nơi đó' }).click();
    await a.waitForURL((url) => url.pathname === '/chat' && url.searchParams.get('c') === x.direct);
    await a.locator('.bc-chat-message').filter({ hasText: `xem giúp ${run}` }).first().waitFor();
  } },
  { id: 'T-091', title: 'Lọc hoạt động theo loại', async check(x) {
    const { a } = x;
    await a.goto(`${base}/activity`);
    const filter = feed(a).getByRole('combobox', { name: 'Lọc hoạt động' });
    await filter.selectOption({ label: 'Lượt nhắc' });
    await feed(a).getByRole('button', { name: /đã nhắc tới bạn/ }).first().waitFor();
    if (await feed(a).getByRole('button', { name: /đã thả|đã thêm bạn vào/ }).count()) throw new Error('other kinds under "mentions"');
    await filter.selectOption({ label: 'Cảm xúc' });
    await feed(a).getByRole('button', { name: /đã thả/ }).first().waitFor();
    if (await feed(a).getByRole('button', { name: /đã nhắc tới bạn/ }).count()) throw new Error('mentions under "reactions"');
    await filter.selectOption({ label: 'Tất cả hoạt động' });
  } },
  { id: 'T-092', title: 'Đánh dấu đã đọc; số đếm trên thanh ứng dụng', async check(x) {
    const { a, b } = x;
    await a.goto(`${base}/activity`);
    const reaction = (await activityOf(a, 'Unread')).find((e) => e.kind === 6);
    await feed(a).getByRole('button', { name: /đã thả/ }).first().click();
    await until(async () => !(await activityOf(a, 'Unread')).some((e) => e.id === reaction?.id), 'read when chosen');
    const back = a.getByRole('button', { name: 'Trở lại hoạt động' });
    if (await back.isVisible().catch(() => false)) await back.click();
    const all = feed(a).getByRole('button', { name: 'Đánh dấu tất cả đã đọc' });
    if (await all.isEnabled()) await all.click();
    await until(async () => (await activityOf(a, 'Unread')).length === 0, 'all read');
    // A new entry while A is elsewhere shows on the app bar and clears when the feed opens.
    await a.goto(`${base}/files`);
    const mine = (await api(a, 'POST', `/api/v1/chats/${x.direct}/messages`, { clientMessageId: crypto.randomUUID(), text: `thêm ${run}` })).body.data;
    await api(b, 'POST', `/api/v1/chats/${x.direct}/messages/${mine.id}/reactions`, { emoji: '❤️' });
    const badge = a.getByLabel(/hoạt động mới/);
    await badge.waitFor({ timeout: 30000 });
    await a.getByRole('link', { name: /Hoạt động/ }).first().click();
    await badge.waitFor({ state: 'detached' });
  } },
  { id: 'T-094', title: 'Thông báo trên màn hình khi đang mở ứng dụng', async check(x) {
    const { a, b } = x;
    await a.goto(`${base}/files`);
    await a.waitForTimeout(1500);
    await api(b, 'POST', `/api/v1/chats/${x.direct}/messages`, { clientMessageId: crypto.randomUUID(), text: `nổi lên ${run}` });
    const note = toast(a, `nổi lên ${run}`);
    await note.waitFor({ timeout: 30000 });
    // The pop-up fits the screen: no sideways scroll while it shows (BUG-106).
    const fit = await fits(a);
    if (!fit.ok) throw new Error(`the pop-up does not fit: ${JSON.stringify(fit)}`);
    // …and nothing covers it, the phone's bottom app bar included .
    await a.waitForTimeout(800);
    const shown = await note.evaluate((el) => {
      const r = el.getBoundingClientRect();
      const top = document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2);
      return { inside: r.top >= 0 && r.bottom <= innerHeight, mine: Boolean(top && el.contains(top)), bottom: r.bottom, height: innerHeight };
    });
    if (!shown.inside || !shown.mine) throw new Error(`the pop-up is hidden: ${JSON.stringify(shown)}`);
    await note.click();
    await a.waitForURL(/\/chat\?c=/);
  } },
  { id: 'T-096', title: 'Tắt thông báo theo chat', async check(x, size) {
    const { a, b, mb } = x;
    // From the list itself: a chat opened by its link would come back over the list on a phone.
    await a.goto(`${base}/chat`);
    await chatOptions(a, size, mb.displayName);
    await a.getByRole('menuitem', { name: 'Tắt thông báo' }).click();
    await until(async () => (await api(a, 'GET', '/api/v1/chats')).body.data.find((c) => c.id === x.direct)?.mutedUntil, 'muted');
    await a.goto(`${base}/files`);
    await a.waitForTimeout(1500);
    await api(b, 'POST', `/api/v1/chats/${x.direct}/messages`, { clientMessageId: crypto.randomUUID(), text: `im lặng ${run}` });
    await a.waitForTimeout(5000);
    if (await toast(a, `im lặng ${run}`).count()) throw new Error('a muted chat popped up');
    await api(a, 'DELETE', `/api/v1/chats/${x.direct}/mute`);
  } },
  { id: 'T-093', title: 'Thông báo đẩy (bật trên thiết bị)', async check(x) {
    // Encryption, VAPID and delivery: WebPushTests (integration). Here: the switch is offered in Settings.
    const { a } = x;
    await a.goto(`${base}/settings#notifications`);
    await a.getByRole('switch', { name: 'Thông báo trên thiết bị này' }).waitFor();
    // Where the server has a push key it hands it out; dev runs without one (Bc:Push unset).
    const config = (await api(a, 'GET', '/api/v1/push/config')).body.data;
    if (config.enabled && !/^[A-Za-z0-9_-]{80,}$/.test(config.publicKey ?? '')) throw new Error(`bad key ${config.publicKey}`);
  } },
  { id: 'T-095', title: 'Giờ yên lặng', async check(x) {
    const { a } = x;
    await a.goto(`${base}/settings#notifications`);
    await setSwitch(a, 'Giờ yên lặng', true);
    await a.getByLabel('Hằng ngày từ').fill('21:30');
    await until(async () => { const q = (await settingsOf(a)).quietHours; return q.enabled && q.start === '21:30'; }, 'quiet hours saved');
    await a.getByRole('checkbox', { name: 'Chủ Nhật' }).first().check();
    await until(async () => ((await settingsOf(a)).quietHours.days ?? []).length === 1, 'quiet day saved');
    await a.getByRole('checkbox', { name: 'Chủ Nhật' }).first().uncheck();
    await setSwitch(a, 'Giờ yên lặng', false);
    await until(async () => !(await settingsOf(a)).quietHours.enabled, 'quiet hours off');
  } },
  { id: 'T-097', title: 'Thư tóm tắt hoạt động bị bỏ lỡ: tần suất', async check(x) {
    const { a } = x;
    await a.goto(`${base}/settings#notifications`);
    const pick = async (label) => {
      await a.locator('#bc-missed').locator('xpath=ancestor::div[contains(@class,"ant-select")][1]').click();
      await a.locator('.ant-select-item-option').filter({ hasText: label }).click();
    };
    await pick('Hằng ngày');
    await until(async () => (await settingsOf(a)).missedActivityEmail === 'daily', 'daily saved');
    await pick('Mỗi giờ một lần');
    await until(async () => (await settingsOf(a)).missedActivityEmail === 'hourly', 'hourly saved');
  } },
  { id: 'T-100', title: 'Trạng thái chọn tay', shot: true, async check(x) {
    const { a, b } = x;
    await bWithA(x);
    await status(a, 'Bận');
    await dotInList(x, 'Bận');
    await status(a, 'Hiện là ngoại tuyến');
    await dotInList(x, 'Ngoại tuyến');
    await status(a, 'Đặt lại trạng thái');
    await until(async () => (await presenceOf(b, x.ma.userId))?.availability === 0, 'A available again', 30000);
  } },
  { id: 'T-102', title: 'Đặt trạng thái có thời hạn', async check(x) {
    const { a, b } = x;
    const dialog = await statusSettings(a, 'Thời hạn');
    await dialog.getByRole('combobox', { name: 'Trạng thái', exact: true }).selectOption({ label: 'Không làm phiền' });
    await dialog.getByRole('combobox', { name: 'Đặt lại trạng thái sau' }).selectOption({ label: '2 giờ' });
    await dialog.getByRole('button', { name: 'Xong' }).click();
    const mine = await until(async () => { const p = await myPresence(a); return p?.setStatus === 2 && p.setStatusUntil && p; }, 'set with an end');
    const hours = (new Date(mine.setStatusUntil) - Date.now()) / 3600000;
    if (hours < 1.9 || hours > 2.05) throw new Error(`ends in ${hours} h`);
    await bWithA(x);
    await dotInList(x, 'Không làm phiền');
    await api(a, 'PUT', '/api/v1/presence/status', { status: null });
  } },
  { id: 'T-103', title: 'Lời nhắn trạng thái có hạn, hiện khi người khác nhắn', async check(x) {
    const { a, b } = x;
    await accountMenu(a);
    await a.getByRole('menuitem', { name: 'Đặt lời nhắn trạng thái' }).click();
    const dialog = a.getByRole('dialog', { name: 'Đặt lời nhắn trạng thái' });
    await dialog.getByRole('textbox', { name: 'Lời nhắn trạng thái' }).fill(`Đang tập trung ${run}`);
    await dialog.getByRole('checkbox', { name: 'Hiện khi người khác nhắn cho tôi' }).check();
    await dialog.locator('.ant-select').click();
    await a.locator('.ant-select-item-option').filter({ hasText: /^1 giờ$/ }).click();
    await dialog.getByRole('button', { name: 'Xong' }).click();
    const mine = await until(async () => { const p = await myPresence(a); return p?.messageUntil && p; }, 'message with an end');
    if (Math.abs(new Date(mine.messageUntil) - Date.now() - 3600000) > 120000) throw new Error(`clears at ${mine.messageUntil}`);
    await bWithA(x);
    await b.getByText(`${x.ma.displayName}: Đang tập trung ${run}`).first().waitFor({ timeout: 30000 });
    await accountMenu(a);
    await a.getByRole('menuitem', { name: 'Đặt lời nhắn trạng thái' }).click();
    await dialog.getByRole('button', { name: 'Xoá lời nhắn' }).click();
    await until(async () => !(await myPresence(a))?.presence?.message, 'message cleared');
  } },
  { id: 'T-104', title: 'Vắng mặt có lời nhắn', async check(x) {
    const { a, b } = x;
    const dialog = await statusSettings(a, 'Vắng mặt');
    const panel = dialog.getByRole('tabpanel', { name: 'Vắng mặt' });
    await panel.getByRole('checkbox', { name: 'Bật vắng mặt' }).check();
    await panel.getByRole('textbox', { name: 'Lời nhắn mọi người thấy' }).fill(`Nghỉ phép ${run}`);
    await panel.getByRole('button', { name: 'Lưu' }).click();
    await until(async () => (await myPresence(a))?.presence?.outOfOffice, 'out of office on');
    await a.keyboard.press('Escape');
    await bWithA(x);
    await b.getByText(new RegExp(`${x.ma.displayName} đang vắng mặt. Nghỉ phép ${run}`)).first().waitFor({ timeout: 30000 });
    await dotInList(x, /Vắng mặt/);
    const again = await statusSettings(a, 'Vắng mặt');
    await again.getByRole('checkbox', { name: 'Bật vắng mặt' }).uncheck();
    await again.getByRole('button', { name: 'Lưu' }).click();
    await until(async () => !(await myPresence(a))?.presence?.outOfOffice, 'out of office off');
    await a.keyboard.press('Escape');
  } },
  { id: 'T-105', title: 'Ưu tiên liên hệ khi Không làm phiền', async check(x) {
    const { a, mb } = x;
    const dialog = await statusSettings(a, 'Ưu tiên liên hệ');
    const panel = dialog.getByRole('tabpanel', { name: 'Ưu tiên liên hệ' });
    await panel.getByRole('textbox', { name: 'Thêm người' }).fill(mb.displayName);
    await panel.getByRole('listitem').filter({ hasText: mb.displayName }).getByRole('button', { name: 'Thêm' }).click();
    await panel.getByRole('list', { name: 'Ưu tiên liên hệ' }).getByText(mb.displayName).waitFor();
    await until(async () => (await myPresence(a))?.priorityAccess?.includes(mb.userId), 'saved');
    await panel.getByRole('list', { name: 'Ưu tiên liên hệ' }).getByRole('listitem').filter({ hasText: mb.displayName }).getByRole('button', { name: 'Gỡ' }).click();
    await until(async () => !(await myPresence(a))?.priorityAccess?.includes(mb.userId), 'removed');
    await a.keyboard.press('Escape');
  } },
  { id: 'T-101', title: 'Trạng thái tự động: đi vắng khi ẩn cửa sổ', async check(x) {
    // In a call / in a meeting: PresenceTests (integration, from the media node and the calendar).
    const { a, b } = x;
    await a.goto(`${base}/chat?c=${x.direct}`);
    await a.getByRole('heading', { name: x.mb.displayName, exact: true }).waitFor();
    await setHidden(b, true);
    // A device that went quiet keeps counting for up to 90 s (heartbeat), so allow two minutes.
    await until(async () => (await presenceOf(a, x.mb.userId))?.availability === 4, 'B away', 120000);
    await toList(a, x.size);
    // The page asks again at least every 60 s (presenceStore REFRESH_MS) besides the change events.
    await dotOf(a, 'Đi vắng').waitFor({ timeout: 75000 });
    await setHidden(b, false);
    await b.mouse.move(10, 10);
    await b.keyboard.press('Shift');
    await until(async () => (await presenceOf(a, x.mb.userId))?.availability === 0, 'B available again', 30000);
  } },
  { id: 'T-106', title: 'Gộp trạng thái nhiều thiết bị', async check(x) {
    const { a, b } = x;
    await setHidden(b, true);
    await until(async () => (await presenceOf(a, x.mb.userId))?.availability === 4, 'B away', 120000);
    // A second device (another tab) in use: the most recently active one decides.
    const other = await b.context().newPage();
    await other.goto(`${base}/files`);
    await other.keyboard.press('Shift');
    await until(async () => (await presenceOf(a, x.mb.userId))?.availability === 0, 'B available from the other device', 30000);
    await other.close();
    await setHidden(b, false);
    await b.keyboard.press('Shift');
  } },
  { id: 'T-cleanup', title: 'Dọn dữ liệu thử', async check(x) {
    await api(x.a, 'PUT', '/api/v1/presence/status', { status: null });
  } },
];

await runGroup('activity', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
