// Acceptance group "meeting-d" (docs/doi-chieu-teams.md 9.3: T-174…T-179) through the web app against BlueID dev and the host
// media node, at both sizes, with fake camera and microphone. A organises a meeting going on now and B is invited; a guest
// without an account comes in by name and passcode through the lobby. Recording, reconnecting, then after the meeting its
// attendance, recap and the recording's player.
//   PASSWORD=… node accept/meeting-d.mjs
import { runGroup, signIn, api, base, until, launch } from './lib.mjs';
import { loginA, loginB, pressControl } from './chat-lib.mjs';

const run = Date.now() % 100000;
// Someone signed out reads English, the default language (docs/00 D136); the people signed in have chosen Vietnamese.
const callView = (page) => page.getByRole('region', { name: /^(Cuộc gọi|Call)$/ });
const LEAVE = /^(Rời cuộc gọi|Leave the call)$/;
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const people = (page) => page.getByRole('complementary', { name: 'Người tham gia' });
const item = (page, title) => page.locator('.bc-calendar-meetings li').filter({ hasText: title }).first();
/** One of a meeting's actions, also one kept behind "Tuỳ chọn khác" (T-947). */
async function pressAction(page, title, name) {
  await item(page, title).waitFor();
  const button = item(page, title).getByRole('button', { name, exact: true });
  if (!(await button.isVisible())) await item(page, title).getByRole('button', { name: 'Tuỳ chọn khác', expanded: false }).click();
  await button.click();
}
async function seesVideo(page, name, what) {
  const video = callView(page).locator('.bc-call-grid figure').filter({ has: page.locator('figcaption', { hasText: name }) }).locator('video');
  await until(() => video.evaluate((v) => v.videoWidth > 0 && v.readyState >= 2).catch(() => false), `${what}: ${name}'s video`, 30000);
}
async function join(page, x) {
  await page.goto(`${base}/meet/${x.code}`);
  await page.getByRole('region', { name: x.title }).getByRole('button', { name: 'Tham gia', exact: true }).click();
  await page.getByRole('region', { name: `Tham gia ${x.title}` }).getByRole('button', { name: 'Vào ngay' }).click();
  await callView(page).getByText(/^Bạn là /).waitFor({ timeout: 30000 });
}

async function setup(size) {
  const [a, b] = [await signIn(loginA, size), await signIn(loginB, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb] = [await me(a), await me(b)];
  const title = `Họp ghi hình ${run} ${size.name}`;
  const created = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: new Date(Date.now() - 5 * 60000).toISOString(),
    endAt: new Date(Date.now() + 55 * 60000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh', invitees: [{ userId: mb.userId, required: true }] })).body.data;
  const meeting = created.meeting;
  const options = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/options`)).body.data;
  await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, lobbyBypass: 'Invited', presenters: 'Organizers' });
  // A guest: the same browser, a context that never signed in.
  const guestContext = await (await launch()).newContext({ viewport: { width: size.width, height: size.height }, deviceScaleFactor: 1,
    hasTouch: size.width < 600, isMobile: size.width < 600, locale: 'vi-VN', permissions: ['microphone', 'camera'] });
  const guest = await guestContext.newPage();
  const x = { page: a, a, b, guest, ma, mb, title, meeting, code: meeting.joinCode, passcode: created.passcode, size,
    guestName: `Khách ${run}`,
    close: async () => {
      for (const p of [a, b, guest]) { const leave = control(p, LEAVE); if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined); }
      await api(a, 'POST', `/api/v1/meetings/${meeting.id}/cancel`);
      for (const p of [a, b]) await p.context().close();
      await guestContext.close();
    } };
  await join(a, x);
  await join(b, x);
  await seesVideo(a, mb.displayName, 'A sees');
  return x;
}

const rows = [
  { id: 'T-178', title: 'Khách không tài khoản vào bằng tên và mật mã, qua phòng chờ, "Chưa xác minh"', shot: true, async check(x) {
    const { a, guest, guestName } = x;
    await guest.goto(`${base}/meet/${x.code}`);
    const form = guest.getByRole('main', { name: 'Join the meeting' });
    await form.getByLabel('Your name').fill(guestName);
    await form.getByLabel('Passcode').fill(x.passcode);
    await form.getByRole('button', { name: 'Continue' }).click();
    await guest.getByRole('button', { name: 'Join now' }).click();
    await guest.getByText('Someone in the meeting will let you in soon.').waitFor({ timeout: 30000 });
    const waiting = a.getByRole('complementary', { name: 'Đang chờ vào (1)' });
    await waiting.getByText(guestName).waitFor({ timeout: 20000 });
    await waiting.getByRole('button', { name: `Cho ${guestName} vào`, exact: true }).click();
    await callView(guest).waitFor({ timeout: 30000 });
    await seesVideo(guest, x.ma.displayName, 'the guest sees');
    await control(a, 'Người tham gia').click();
    await people(a).getByRole('listitem').filter({ hasText: guestName }).getByText('Chưa xác minh').waitFor({ timeout: 15000 });
    await control(a, 'Người tham gia').click();
    await callView(a).getByText('3 người trong cuộc gọi').waitFor({ timeout: 20000 });
  } },
  { id: 'T-174', title: 'Ghi hình, biểu ngữ "đang ghi" cho mọi người', async check(x) {
    const { a, b, guest } = x;
    await pressControl(a, 'Bắt đầu ghi');
    // What to record is asked first.
    await callView(a).getByRole('button', { name: 'Xác nhận', exact: true }).click();
    for (const p of [a, b]) await callView(p).getByText('Cuộc họp đang được ghi').waitFor({ timeout: 20000 });
    // The guest is told too (BUG-118).
    await callView(guest).getByText('This meeting is being recorded').waitFor({ timeout: 20000 });
    await a.waitForTimeout(12000);
    await pressControl(a, 'Dừng ghi');
    for (const p of [a, b]) await callView(p).getByText('Cuộc họp đang được ghi').waitFor({ state: 'detached', timeout: 20000 });
  } },
  { id: 'T-179', title: 'Mất mạng rồi nối lại, vẫn là cùng một người', async check(x) {
    const { a, b, mb } = x;
    await b.context().setOffline(true);
    await callView(b).getByText('Mất kết nối, đang kết nối lại…').waitFor({ timeout: 30000 });
    await b.waitForTimeout(5000);
    await b.context().setOffline(false);
    await callView(b).getByText('Mất kết nối, đang kết nối lại…').waitFor({ state: 'detached', timeout: 120000 });
    await callView(b).getByText('Bạn là người dự').waitFor();
    // One person still, not a second copy of B.
    await callView(a).getByText('3 người trong cuộc gọi').waitFor({ timeout: 30000 });
    await seesVideo(a, mb.displayName, 'after reconnecting A sees');
  } },
  { id: 'T-176', title: 'Báo cáo điểm danh, tải CSV', async check(x) {
    const { a, b, guest, ma, mb, guestName } = x;
    for (const p of [guest, b, a]) await control(p, LEAVE).click();
    await a.goto(`${base}/calendar`);
    await pressAction(a, x.title, 'Điểm danh');
    const report = a.getByRole('dialog', { name: `Điểm danh · ${x.title}` });
    for (const name of [ma.displayName, mb.displayName, guestName]) await report.getByRole('rowheader', { name }).waitFor({ timeout: 30000 });
    const [download] = await Promise.all([a.waitForEvent('download'), report.getByRole('button', { name: 'Tải CSV' }).click()]);
    const csv = await (await download.createReadStream()).toArray().then((chunks) => Buffer.concat(chunks).toString('utf8'));
    for (const name of [ma.displayName, mb.displayName, guestName]) if (!csv.includes(name)) throw new Error(`${name} is not in the CSV`);
    await report.getByRole('button', { name: 'Đóng' }).click();
  } },
  { id: 'T-177', title: 'Tổng kết sau họp: lần họp, chat, ghi chú, hỏi đáp, bản ghi', async check(x) {
    const { a } = x;
    await a.goto(`${base}/calendar`);
    const recap = a.getByRole('dialog', { name: `Tổng kết · ${x.title}` });
    // The recording is prepared after the meeting: reopen until it is ready.
    await until(async () => {
      if (await recap.isVisible().catch(() => false)) await recap.getByRole('button', { name: 'Đóng' }).click();
      await pressAction(a, x.title, 'Tổng kết');
      await recap.getByRole('region', { name: 'Các buổi họp' }).waitFor();
      return recap.getByRole('button', { name: 'Xem bản ghi' }).isVisible();
    }, 'the recording is ready', 120000);
    await recap.getByRole('region', { name: 'Các buổi họp' }).getByText('3 người').waitFor();
    await recap.getByRole('region', { name: 'Chat' }).waitFor();
    await recap.getByRole('region', { name: 'Hỏi đáp' }).waitFor();
  } },
  { id: 'T-175', title: 'Trình phát bản ghi nhiều luồng', async check(x) {
    const { a } = x;
    await a.getByRole('dialog', { name: `Tổng kết · ${x.title}` }).getByRole('button', { name: 'Xem bản ghi' }).click();
    const player = a.getByRole('region', { name: 'Bản ghi' });
    await player.waitFor({ timeout: 20000 });
    const cameras = player.getByLabel('Camera', { exact: true });
    await until(async () => (await cameras.count()) >= 2, 'a camera stream for each person with video', 20000);
    await player.getByRole('button', { name: 'Phát' }).click();
    await a.waitForTimeout(3000);
    const moved = await cameras.first().evaluate((v) => v.currentTime);
    if (!(moved > 0.5)) throw new Error(`the recording does not play (${moved})`);
    await player.getByRole('button', { name: 'Tạm dừng' }).click();
  } },
];

await runGroup('meeting-d', setup, rows, { only: process.env.ONLY?.split(',') });
