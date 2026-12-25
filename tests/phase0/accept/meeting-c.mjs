// Acceptance group "meeting-c" (docs/doi-chieu-teams.md 9.3: T-168…T-173) through the web app against BlueID dev and the host
// media node, at both sizes, with fake camera and microphone. A organises a meeting going on now; B and C are invited and come
// straight in as attendees. Breakout rooms, a poll and Q&A in the room, and the meeting's shared notes.
//   PASSWORD=… node accept/meeting-c.mjs
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC, pressControl } from './chat-lib.mjs';

const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const panel = (page, name) => page.getByRole('complementary', { name, exact: true });
const count = (page, n) => callView(page).getByText(n === 1 ? 'Đang chờ người khác vào…' : `${n} người trong cuộc gọi`);

async function join(page, x) {
  await page.goto(`${base}/meet/${x.code}`);
  await page.getByRole('region', { name: x.title }).getByRole('button', { name: 'Tham gia', exact: true }).click();
  await page.getByRole('region', { name: `Tham gia ${x.title}` }).getByRole('button', { name: 'Vào ngay' }).click();
  await callView(page).getByText(/^Bạn là /).waitFor({ timeout: 30000 });
}
async function open(page, name) {
  if (!(await panel(page, name).isVisible().catch(() => false))) await pressControl(page, name);
  await panel(page, name).waitFor();
  return panel(page, name);
}
async function close(page, name) {
  if (await panel(page, name).isVisible().catch(() => false)) await panel(page, name).getByRole('button', { name: 'Đóng', exact: true }).first().click();
}
/** Every other person's tile shows moving video. */
async function seesEveryone(page, names, what) {
  for (const name of names) {
    const video = callView(page).locator('.bc-call-grid figure').filter({ has: page.locator('figcaption', { hasText: name }) }).locator('video');
    await until(() => video.evaluate((v) => v.videoWidth > 0 && !v.paused && v.readyState >= 2).catch(() => false), `${what}: ${name}'s video`, 30000);
  }
}
const room = (page, n) => panel(page, 'Phòng nhóm').getByRole('listitem').filter({ hasText: `Phòng ${n}` }).first();

async function setup(size) {
  const [a, b, c] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc] = [await me(a), await me(b), await me(c)];
  const title = `Họp nhóm nhỏ ${run} ${size.name}`;
  const created = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: new Date(Date.now() - 5 * 60000).toISOString(),
    endAt: new Date(Date.now() + 55 * 60000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh',
    invitees: [mb, mc].map((m) => ({ userId: m.userId, required: true })) })).body.data;
  const meeting = created.meeting;
  const options = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/options`)).body.data;
  await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, lobbyBypass: 'Invited', presenters: 'Organizers', qaModerated: true });
  const x = { page: a, a, b, c, ma, mb, mc, title, meeting, code: meeting.joinCode, size,
    close: async () => {
      for (const p of [a, b, c]) { const leave = control(p, 'Rời cuộc gọi'); if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined); }
      await api(a, 'POST', `/api/v1/meetings/${meeting.id}/cancel`);
      for (const p of [a, b, c]) await p.context().close();
    } };
  for (const p of [a, b, c]) await join(p, x);
  await count(a, 3).waitFor({ timeout: 30000 });
  await seesEveryone(a, [mb.displayName, mc.displayName], 'A sees');
  return x;
}

const rows = [
  { id: 'T-168', title: 'Phòng nhóm: tự chia người vào 2 phòng', shot: true, async check(x) {
    const { a, mb, mc } = x;
    const rooms = await open(a, 'Phòng nhóm');
    await rooms.getByLabel('Số phòng').fill('2');
    await rooms.getByLabel('Tự chia người').check();
    await rooms.getByRole('button', { name: 'Tạo phòng' }).click();
    // Split evenly: one of B and C in each room.
    for (const n of [1, 2]) await room(a, n).waitFor();
    const texts = [await room(a, 1).innerText(), await room(a, 2).innerText()];
    const where = (name) => texts.findIndex((t) => t.includes(name));
    if (where(mb.displayName) < 0 || where(mc.displayName) < 0 || where(mb.displayName) === where(mc.displayName)) {
      throw new Error(`not split evenly: ${JSON.stringify(texts)}`);
    }
    x.roomOfB = where(mb.displayName) + 1;
  } },
  { id: 'T-170', title: 'Phòng nhóm: chuyển người, mở, người tổ chức vào/ra, đóng tất cả', async check(x) {
    const { a, b, c, mc } = x;
    const rooms = await open(a, 'Phòng nhóm');
    // C moves to B's room.
    await rooms.getByRole('group', { name: 'Ai vào phòng nào' }).getByLabel(mc.displayName).selectOption({ label: `Phòng ${x.roomOfB}` });
    await until(async () => (await room(a, x.roomOfB).innerText()).includes(mc.displayName), 'C in B\'s room', 15000);
    await rooms.getByRole('button', { name: 'Mở các phòng' }).click();
    // B and C leave the main room by themselves and meet in their room; A stays.
    await count(b, 2).waitFor({ timeout: 30000 });
    await count(c, 2).waitFor({ timeout: 30000 });
    await count(a, 1).waitFor({ timeout: 30000 });
    // A breakout room is entered with the camera and microphone off (T-693); C turns the camera on.
    await control(c, 'Bật camera').click();
    await seesEveryone(b, [mc.displayName], 'in the room, B sees');
    // The organiser drops in, and back.
    await room(a, x.roomOfB).getByRole('button', { name: 'Vào', exact: true }).click();
    await count(b, 3).waitFor({ timeout: 30000 });
    await (await open(a, 'Phòng nhóm')).getByRole('button', { name: 'Về phòng chính' }).click();
    await count(b, 2).waitFor({ timeout: 30000 });
    await (await open(a, 'Phòng nhóm')).getByRole('button', { name: 'Đóng các phòng' }).click();
    await count(a, 3).waitFor({ timeout: 45000 });
    await seesEveryone(a, [x.mb.displayName, mc.displayName], 'back in the main room, A sees');
    await seesEveryone(b, [x.ma.displayName, mc.displayName], 'back in the main room, B sees');
    void c;
  } },
  { id: 'T-169', title: 'Phòng nhóm: hẹn giờ, tin tới mọi phòng, hết giờ về phòng chính', async check(x) {
    const { a, b } = x;
    const rooms = await open(a, 'Phòng nhóm');
    await rooms.getByLabel('Đóng sau (phút)').fill('1');
    await rooms.getByRole('button', { name: 'Mở các phòng' }).click();
    await count(b, 2).waitFor({ timeout: 30000 });
    await b.getByRole('timer', { name: 'Thời gian còn lại của phòng' }).waitFor({ timeout: 15000 });
    const words = `Còn ít phút ${run} ${x.size.name}`;
    await rooms.getByRole('textbox', { name: 'Gửi tin tới mọi phòng' }).fill(words);
    await rooms.getByRole('button', { name: 'Gửi', exact: true }).click();
    await b.locator('.bc-call-announce').filter({ hasText: words }).waitFor({ timeout: 20000 });
    // The timer closes the rooms; everyone is back in the main room.
    await count(a, 3).waitFor({ timeout: 150000 });
    await seesEveryone(a, [x.mb.displayName, x.mc.displayName], 'back when the time is up, A sees');
    await close(a, 'Phòng nhóm');
  } },
  { id: 'T-171', title: 'Thăm dò trong họp', async check(x) {
    const { a, b } = x;
    const question = `Chọn giờ nghỉ ${run} ${x.size.name}`;
    const chat = await open(a, 'Trò chuyện');
    await chat.getByRole('button', { name: 'Thăm dò mới' }).click();
    const dialog = a.getByRole('dialog', { name: 'Thăm dò mới' });
    await dialog.getByRole('textbox', { name: 'Câu hỏi' }).fill(question);
    await dialog.getByRole('textbox', { name: 'Lựa chọn 1' }).fill('10 giờ');
    await dialog.getByRole('textbox', { name: 'Lựa chọn 2' }).fill('11 giờ');
    await dialog.getByRole('button', { name: 'Gửi' }).click();
    const bChat = await open(b, 'Trò chuyện');
    const poll = bChat.getByRole('region', { name: `Thăm dò: ${question}` });
    await poll.waitFor({ timeout: 20000 });
    await poll.getByLabel('11 giờ').check();
    await poll.getByRole('button', { name: 'Gửi lựa chọn' }).click();
    await panel(a, 'Trò chuyện').getByRole('region', { name: `Thăm dò: ${question}` }).getByText('1 lượt trả lời').waitFor({ timeout: 20000 });
    await close(a, 'Trò chuyện');
    await close(b, 'Trò chuyện');
  } },
  { id: 'T-172', title: 'Hỏi & đáp có kiểm duyệt, bình chọn, đã trả lời', async check(x) {
    const { a, b, c } = x;
    const question = `Khi nào có tài liệu ${run} ${x.size.name}?`;
    const cQa = await open(c, 'Hỏi & đáp');
    await cQa.getByRole('textbox', { name: 'Đặt câu hỏi' }).fill(question);
    await cQa.getByRole('button', { name: 'Hỏi', exact: true }).click();
    await cQa.getByText('Câu hỏi của bạn đang chờ duyệt').first().waitFor({ timeout: 15000 });
    const bQa = await open(b, 'Hỏi & đáp');
    const aQa = await open(a, 'Hỏi & đáp');
    const waiting = aQa.getByRole('region', { name: 'Chờ duyệt' });
    await waiting.getByText(question).waitFor({ timeout: 20000 });
    if (await bQa.getByText(question).count()) throw new Error('an attendee sees a question waiting for moderation');
    await waiting.getByRole('listitem').filter({ hasText: question }).getByRole('button', { name: 'Đăng' }).click();
    const item = bQa.getByRole('listitem').filter({ hasText: question }).first();
    await item.waitFor({ timeout: 20000 });
    await item.getByRole('button', { name: 'Bình chọn câu hỏi này (0)' }).click();
    await item.getByRole('button', { name: 'Bỏ bình chọn (1)' }).waitFor({ timeout: 15000 });
    await aQa.getByRole('listitem').filter({ hasText: question }).first().getByRole('button', { name: 'Đánh dấu đã trả lời' }).click();
    await item.getByText('Đã trả lời').waitFor({ timeout: 20000 });
    for (const p of [a, b, c]) await close(p, 'Hỏi & đáp');
  } },
  { id: 'T-173', title: 'Ghi chú cuộc họp soạn chung', shot: true, async check(x) {
    const { a, b, meeting } = x;
    const words = `Việc cần làm ${run} ${x.size.name}`;
    const notes = await open(a, 'Ghi chú cuộc họp');
    await notes.getByRole('button', { name: 'Sửa ghi chú' }).click();
    // The editor is named for what it holds: the meeting's notes, not a channel's (BUG-116).
    const editor = notes.locator('[role="textbox"][aria-multiline="true"]');
    await editor.waitFor();
    const label = await editor.getAttribute('aria-label');
    if (/kênh/.test(label ?? '')) throw new Error(`the meeting notes editor is labelled "${label}"`);
    await editor.click();
    await a.keyboard.type(words);
    await notes.getByRole('button', { name: 'Lưu', exact: true }).click();
    await notes.getByText(words).waitFor({ timeout: 15000 });
    const bNotes = await open(b, 'Ghi chú cuộc họp');
    await bNotes.getByText(words).waitFor({ timeout: 20000 });
    await x.b.screenshot({ path: `accept/out/meeting-c-notes-${x.size.name}.png` });
    // Kept with the meeting after it.
    const saved = await api(b, 'GET', `/api/v1/meetings/${meeting.id}/notes`);
    if (!JSON.stringify(saved.body).includes(words)) throw new Error(`notes not kept: ${saved.status}`);
    await close(a, 'Ghi chú cuộc họp');
    await close(b, 'Ghi chú cuộc họp');
  } },
];

await runGroup('meeting-c', setup, rows, { only: process.env.ONLY?.split(',') });
