// Acceptance group "meeting-a" (docs/doi-chieu-teams.md 9.3: T-150…T-158) through the web app against BlueID dev and the host
// media node, at both sizes, with fake camera and microphone. A organises a meeting going on now; B is invited (let in at
// once, an attendee); C is not invited (waits in the lobby).
//   PASSWORD=… node accept/meeting-a.mjs
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC, loginD } from './chat-lib.mjs';

const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const people = (page) => page.getByRole('complementary', { name: 'Người tham gia' });
const prejoin = (page, title) => page.getByRole('region', { name: `Tham gia ${title}` });
/** Opens the meeting from its code, types the passcode when asked, and stops at the screen before joining. */
async function toPrejoin(page, x, passcode) {
  await page.goto(`${base}/meet/${x.code}`);
  const meet = page.getByRole('region', { name: x.title });
  if (passcode) await meet.getByLabel('Mật mã').fill(x.passcode);
  await meet.getByRole('button', { name: 'Tham gia', exact: true }).click();
  await prejoin(page, x.title).waitFor();
}
async function join(page, x, passcode) {
  await toPrejoin(page, x, passcode);
  await prejoin(page, x.title).getByRole('button', { name: 'Vào ngay' }).click();
}
async function openPeople(page) {
  if (!(await people(page).isVisible().catch(() => false))) await control(page, 'Người tham gia').click();
  await people(page).waitFor();
  // Above the controls, never over them (BUG-115).
  const [panel, controls] = [await people(page).boundingBox(), await callView(page).locator('.bc-call-controls').boundingBox()];
  if (panel.y + panel.height > controls.y + 1) throw new Error('the people panel covers the call controls');
}
async function closePeople(page) {
  if (await people(page).isVisible().catch(() => false)) await control(page, 'Người tham gia').click();
}
const personRow = (page, name) => people(page).getByRole('listitem').filter({ hasText: name }).first();

async function setup(size) {
  const [a, b, c, d] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size), await signIn(loginD, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc, md] = [await me(a), await me(b), await me(c), await me(d)];
  const title = `Họp thử ${run} ${size.name}`;
  const startAt = new Date(Date.now() - 5 * 60000).toISOString();
  const endAt = new Date(Date.now() + 55 * 60000).toISOString();
  const created = (await api(a, 'POST', '/api/v1/meetings', { title, startAt, endAt, timeZone: 'Asia/Ho_Chi_Minh',
    invitees: [{ userId: mb.userId, required: true }] })).body.data;
  const meeting = created.meeting;
  const options = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/options`)).body.data;
  await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, lobbyBypass: 'Invited', presenters: 'Organizers' });
  return { page: a, a, b, c, d, ma, mb, mc, md, title, meeting, code: meeting.joinCode, passcode: created.passcode,
    close: async () => {
      for (const p of [a, b, c]) { const leave = control(p, 'Rời cuộc gọi'); if (await leave.isVisible().catch(() => false)) await leave.click(); }
      await api(a, 'POST', `/api/v1/meetings/${meeting.id}/cancel`);
      for (const p of [a, b, c, d]) await p.context().close();
    } };
}

const rows = [
  { id: 'T-150', title: 'Màn hình trước khi vào: xem trước, chọn thiết bị, bật/tắt, Huỷ, Vào ngay', shot: true, async check(x) {
    const { a } = x;
    await toPrejoin(a, x);
    const screen = prejoin(a, x.title);
    await screen.getByLabel('Camera của bạn').waitFor();
    await until(() => screen.getByLabel('Camera của bạn').evaluate((v) => v.videoWidth > 0), 'the preview shows the camera');
    await screen.getByRole('combobox', { name: /^Micro/ }).waitFor();
    await screen.getByRole('combobox', { name: /^Camera/ }).waitFor();
    // The worded buttons hold their words (BUG-113).
    for (const name of ['Huỷ', 'Vào ngay']) {
      const fit = await screen.getByRole('button', { name, exact: true }).evaluate((el) => el.scrollWidth <= el.clientWidth && el.scrollHeight <= el.clientHeight);
      if (!fit) throw new Error(`the words of "${name}" spill out of the button`);
    }
    await screen.getByRole('button', { name: 'Tắt camera' }).click();
    await screen.getByText('Camera của bạn đang tắt').waitFor();
    await screen.getByRole('button', { name: 'Bật camera' }).click();
    await screen.getByLabel('Camera của bạn').waitFor();
    await screen.getByRole('button', { name: 'Huỷ', exact: true }).click();
    await screen.waitFor({ state: 'detached' });
    await join(a, x);
    await callView(a).getByText('Bạn là người tổ chức').waitFor({ timeout: 30000 });
    return a;
  } },
  { id: 'T-151', title: 'Phòng chờ: người được mời vào thẳng, người khác chờ; từ chối, cho tất cả vào', async check(x) {
    const { a, b, c, d, md } = x;
    await join(b, x);
    await callView(b).getByText('Bạn là người dự').waitFor({ timeout: 30000 });
    // Neither C nor D was invited: both wait; D is turned away, C let in.
    await join(d, x, true);
    await d.getByRole('region', { name: 'Bạn đang chờ được cho vào' }).waitFor({ timeout: 30000 });
    await join(c, x, true);
    await c.getByRole('region', { name: 'Bạn đang chờ được cho vào' }).waitFor({ timeout: 30000 });
    const waiting = a.getByRole('complementary', { name: 'Đang chờ vào (2)' });
    await waiting.getByRole('button', { name: 'Cho tất cả vào' }).waitFor();
    await waiting.getByRole('button', { name: `Không cho ${md.displayName} vào` }).click();
    await d.getByText('Bạn không được cho vào cuộc họp.').waitFor({ timeout: 30000 });
    await a.getByRole('complementary', { name: 'Đang chờ vào (1)' }).getByRole('button', { name: `Cho ${x.mc.displayName} vào`, exact: true }).click();
    await callView(c).getByText('Bạn là người dự').waitFor({ timeout: 30000 });
    await callView(a).getByText('3 người trong cuộc gọi').waitFor({ timeout: 30000 });
  } },
  { id: 'T-152', title: 'Vai trò: người dự không chia sẻ; người tổ chức cho trình bày', async check(x) {
    const { a, b, mb } = x;
    if (await control(b, 'Chia sẻ màn hình').isEnabled().catch(() => false)) throw new Error('an attendee may share');
    await openPeople(a);
    await personRow(a, mb.displayName).getByText('Người dự').waitFor();
    await personRow(a, mb.displayName).getByRole('button', { name: 'Cho trình bày' }).click();
    await callView(b).getByText('Bạn là người trình bày').waitFor({ timeout: 30000 });
    await personRow(a, mb.displayName).getByText('Người trình bày').waitFor();
    await until(() => control(b, 'Chia sẻ màn hình').isEnabled(), 'a presenter may share', 15000);
    await closePeople(a);
  } },
  { id: 'T-153', title: 'Ctrl+Shift+M tắt/bật mic, Ctrl+Shift+O tắt/bật camera', async check(x) {
    const { b } = x;
    await callView(b).click({ position: { x: 5, y: 5 } });
    await b.keyboard.press('Control+Shift+M');
    await control(b, 'Bật tiếng').waitFor();
    await b.keyboard.press('Control+Shift+M');
    await control(b, 'Tắt tiếng').waitFor();
    await b.keyboard.press('Control+Shift+O');
    await control(b, 'Bật camera').waitFor();
    await b.keyboard.press('Control+Shift+O');
    await control(b, 'Tắt camera').waitFor();
  } },
  { id: 'T-157', title: 'Người tham gia: tên, vai trò, mic tắt', async check(x) {
    const { a, b, c, ma, mb, mc } = x;
    await control(c, 'Tắt tiếng').click();
    await openPeople(a);
    await personRow(a, ma.displayName).getByText('Người tổ chức').waitFor();
    await personRow(a, mc.displayName).getByText('Người dự').waitFor();
    await personRow(a, mc.displayName).getByLabel(`Micro của ${mc.displayName} đang tắt`).waitFor({ timeout: 15000 });
    await personRow(a, mb.displayName).waitFor();
    await control(c, 'Bật tiếng').click();
    await closePeople(a);
    void b;
  } },
  { id: 'T-154', title: 'Giơ tay theo thứ tự, người tổ chức hạ tay', async check(x) {
    const { a, b, c, mb, mc } = x;
    await callView(b).click({ position: { x: 5, y: 5 } });
    await b.keyboard.press('Control+Shift+K');
    await control(b, 'Hạ tay').waitFor();
    await control(c, 'Giơ tay').click();
    await openPeople(a);
    await personRow(a, mb.displayName).getByLabel('Đang giơ tay, thứ 1').waitFor({ timeout: 15000 });
    await personRow(a, mc.displayName).getByLabel('Đang giơ tay, thứ 2').waitFor({ timeout: 15000 });
    await personRow(a, mb.displayName).getByRole('button', { name: `Hạ tay của ${mb.displayName}` }).click();
    await control(b, 'Giơ tay').waitFor({ timeout: 15000 });
    await personRow(a, mc.displayName).getByLabel('Đang giơ tay, thứ 1').waitFor({ timeout: 15000 });
    await control(c, 'Hạ tay').click();
    await closePeople(a);
  } },
  { id: 'T-155', title: 'Cảm xúc bay trên màn hình', async check(x) {
    const { a, b } = x;
    // The self view sits above the controls, never over them (BUG-115).
    const [self, controls] = [await callView(b).locator('.bc-call-self').boundingBox(), await callView(b).locator('.bc-call-controls').boundingBox()];
    if (self && self.y + self.height > controls.y + 1) throw new Error('the self view covers the call controls');
    await control(b, 'Cảm xúc').click();
    await b.getByRole('toolbar', { name: 'Cảm xúc' }).getByRole('button', { name: 'Vỗ tay' }).click();
    await callView(a).locator('.bc-call-reaction').filter({ hasText: 'Vỗ tay' }).first().waitFor({ timeout: 10000 });
    await control(b, 'Cảm xúc').click();
  } },
  { id: 'T-156', title: 'Chat trong họp, lưu sau họp; người tổ chức tắt chat', async check(x) {
    const { a, b, c, meeting } = x;
    await control(c, 'Trò chuyện').click();
    const box = callView(c).getByRole('textbox', { name: 'Viết tin nhắn' });
    await box.fill(`trong họp ${run} ${x.size.name}`);
    // Sending waits until the meeting is read (whether its chat is a channel thread): Enter before that does nothing.
    await until(() => callView(c).getByRole('button', { name: 'Gửi', exact: true }).isEnabled(), 'the call chat ready to send');
    await box.press('Enter');
    await control(b, 'Trò chuyện').click();
    await callView(b).getByText(`trong họp ${run} ${x.size.name}`).first().waitFor();
    // Kept in the meeting's chat.
    const messages = (await api(a, 'GET', `/api/v1/chats/${meeting.conversationId}/messages?beforeSequence=${Number.MAX_SAFE_INTEGER}`)).body.data.messages;
    if (!JSON.stringify(messages).includes(`trong họp ${run} ${x.size.name}`)) throw new Error('not kept in the meeting chat');
    // The organiser turns the chat off: the compose box closes at once.
    const options = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/options`)).body.data;
    await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, chat: 'Off' });
    await callView(b).getByText('Người tổ chức đã tắt chat của cuộc họp.').waitFor({ timeout: 20000 });
    if (await callView(b).getByRole('textbox', { name: 'Viết tin nhắn' }).count()) throw new Error('the box stays open');
    await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, chat: 'On' });
    await control(b, 'Trò chuyện').click();
    await control(c, 'Trò chuyện').click();
  } },
  { id: 'T-158', title: 'Chia sẻ màn hình: viền, thanh Dừng, người xem phóng to; người dự không có nút', async check(x) {
    const { a, b, c, mb } = x;
    await control(b, 'Chia sẻ màn hình').click();
    await control(b, 'Dừng chia sẻ').waitFor({ timeout: 15000 });
    await b.locator('.bc-call-presenting').waitFor();
    await b.locator('.bc-call-presenting-bar').getByRole('button', { name: 'Dừng chia sẻ', exact: true }).waitFor();
    await callView(a).getByText(`Màn hình của ${mb.displayName}`).first().waitFor({ timeout: 20000 });
    const zoom = callView(a).getByRole('group', { name: 'Phóng to màn hình chia sẻ' });
    await zoom.getByRole('button', { name: 'Phóng to' }).click();
    await zoom.getByRole('button', { name: 'Thu nhỏ' }).waitFor();
    if (await control(c, 'Chia sẻ màn hình').isEnabled().catch(() => false)) throw new Error('an attendee may share');
    await b.locator('.bc-call-presenting-bar').getByRole('button', { name: 'Dừng chia sẻ', exact: true }).click();
    await control(b, 'Chia sẻ màn hình').waitFor();
  } },
  { id: 'T-959', title: 'Hai người chia sẻ màn hình cùng lúc: người xem thấy cả hai, chọn một; tắt tuỳ chọn thì chỉ còn người chia sẻ sau', shot: true, async check(x) {
    const { a, b, c, ma, mb } = x;
    const screens = (page) => callView(page).locator('.bc-call-screen, .bc-call-screen-other').locator('video').evaluateAll((all) => all.filter((v) => v.videoWidth > 0
      && v.getBoundingClientRect().width > 100).map((v) => v.getAttribute('aria-label')));
    await a.waitForTimeout(3500); // a share that ended a moment ago keeps its place for three seconds
    await control(a, 'Chia sẻ màn hình').click();
    await control(a, 'Dừng chia sẻ').waitFor({ timeout: 15000 });
    await callView(c).getByText(`Màn hình của ${ma.displayName}`).first().waitFor({ timeout: 20000 });
    await control(b, 'Chia sẻ màn hình').click();
    await control(b, 'Dừng chia sẻ').waitFor({ timeout: 15000 });
    await until(async () => (await screens(c)).length === 2, 'both screens moving for the attendee', 20000);
    await c.screenshot({ path: `${(await import('./lib.mjs')).outDir}meeting-a-T-959-${x.size.name}-both.png` });
    await callView(c).getByRole('button', { name: 'Chỉ xem màn hình này' }).nth(1).click();
    await until(async () => (await screens(c)).join() === `Màn hình của ${mb.displayName}`, 'the second screen alone', 15000);
    await callView(c).getByRole('button', { name: 'Xem cả hai màn hình' }).click();
    await until(async () => (await screens(c)).length === 2, 'both again', 15000);
    const options = (await api(a, 'GET', `/api/v1/meetings/${x.meeting.id}/options`)).body.data;
    const saved = await api(a, 'PUT', `/api/v1/meetings/${x.meeting.id}/options`, { ...options, simultaneousSharing: false });
    if (saved.status !== 200) throw new Error(`options ${saved.status}`);
    await callView(a).getByText(`${mb.displayName} đã bắt đầu chia sẻ nên phần chia sẻ của bạn đã dừng.`).waitFor({ timeout: 15000 });
    await control(a, 'Chia sẻ màn hình').waitFor();
    await until(async () => (await screens(c)).join() === `Màn hình của ${mb.displayName}`, 'only the later screen', 15000);
    // With one screen at a time, whoever starts takes over.
    await a.waitForTimeout(1500);
    await control(a, 'Chia sẻ màn hình').click();
    await callView(b).getByText(`${ma.displayName} đã bắt đầu chia sẻ nên phần chia sẻ của bạn đã dừng.`).waitFor({ timeout: 15000 });
    await control(a, 'Dừng chia sẻ').click();
    return c;
  } },
];

await runGroup('meeting-a', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
