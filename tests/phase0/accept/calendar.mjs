// Acceptance group "calendar" (docs/doi-chieu-teams.md 9.2: T-140…T-145, T-147, T-148) through the web app against BlueID dev, at both
// sizes. The invitation mails (iCalendar REQUEST/CANCEL, SEQUENCE) are judged by MeetingsTests as well.
//   PASSWORD=… node accept/calendar.mjs   (A organises; B is invited; both sample members of acme.test)
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC } from './chat-lib.mjs';

const run = Date.now() % 100000;
const dialog = (page, name) => page.getByRole('dialog', { name });
/** Tomorrow in the browser's own calendar (yyyy-mm-dd), so the meeting lands on a day of its own. */
const tomorrow = () => { const d = new Date(Date.now() + 86400000); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
const meetingsOf = async (page, days = 40) => (await api(page, 'GET',
  `/api/v1/meetings?from=${encodeURIComponent(new Date(Date.now() - 86400000).toISOString())}&to=${encodeURIComponent(new Date(Date.now() + days * 86400000).toISOString())}`)).body.data ?? [];
const meetingNamed = async (page, title) => (await meetingsOf(page)).filter((m) => m.title === title);
/** Opens the calendar on tomorrow's agenda (week view: tomorrow's day button; it may be next week). */
async function agenda(page) {
  await page.goto(`${base}/calendar`);
  const days = page.getByRole('group', { name: 'Chọn ngày' });
  await days.waitFor();
  const label = new Intl.DateTimeFormat('vi-VN', { day: 'numeric' }).format(new Date(Date.now() + 86400000));
  let day = days.getByRole('button', { name: new RegExp(`\\b${label}\\b`) });
  if (!(await day.count())) {
    await page.getByRole('button', { name: 'Tuần sau' }).click();
    day = days.getByRole('button', { name: new RegExp(`\\b${label}\\b`) });
  }
  await day.first().click();
}
const item = (page, title) => page.locator('.bc-calendar-meetings li').filter({ hasText: title }).first();

async function newMeeting(page, { title, time = '09:00', repeat, people = [], channel, details }) {
  await page.goto(`${base}/calendar`);
  await page.getByRole('button', { name: 'Cuộc họp mới' }).click();
  const form = dialog(page, 'Cuộc họp mới');
  await form.getByLabel('Tiêu đề', { exact: true }).fill(title);
  await form.getByLabel('Ngày', { exact: true }).fill(tomorrow());
  await form.getByLabel('Bắt đầu', { exact: true }).fill(time);
  if (repeat) await form.locator('label', { hasText: /^Lặp lại/ }).locator('select').selectOption({ label: repeat.label });
  if (repeat?.count) await form.getByRole('spinbutton', { name: 'Số buổi họp' }).fill(String(repeat.count));
  for (const person of people) {
    await form.getByLabel('Người dự').first().fill(person.query);
    await form.locator('.bc-meeting-found').getByRole('button', { name: person.pick }).first().click();
    if (person.optional) await form.getByRole('list', { name: 'Người dự' }).getByRole('listitem').filter({ hasText: person.label ?? person.pick })
      .getByRole('checkbox', { name: 'Bắt buộc' }).uncheck();
  }
  if (channel) await form.getByLabel('Thêm kênh').selectOption({ label: channel });
  if (details) await form.getByLabel('Nội dung', { exact: true }).fill(details);
  await form.getByRole('button', { name: 'Gửi', exact: true }).click();
  const done = dialog(page, 'Đã lên lịch cuộc họp');
  await done.waitFor();
  return done;
}

async function setup(size) {
  const [a, b] = [await signIn(loginA, size), await signIn(loginB, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb] = [await me(a), await me(b)];
  const team = (await api(a, 'POST', '/api/v1/teams', { name: `Lịch thử ${run} ${size.name}`, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
  const titles = { plain: `Họp thử ${run} ${size.name}`, weekly: `Giao ban ${run} ${size.name}`, channel: `Họp kênh ${run} ${size.name}` };
  await a.goto(`${base}/calendar`);
  return { page: a, a, b, ma, mb, team, titles, close: async () => { await a.context().close(); await b.context().close(); } };
}

const rows = [
  { id: 'T-140', title: 'Tạo cuộc họp: người dự trong và ngoài tổ chức, bắt buộc/tuỳ chọn', shot: true, async check(x) {
    const { a, b, mb, titles } = x;
    const done = await newMeeting(a, { title: titles.plain, details: `Bàn kế hoạch ${run}`, people: [
      { query: mb.displayName, pick: mb.displayName, optional: true },
      { query: `khach${run}@example.com`, pick: `Mời khach${run}@example.com`, label: `khach${run}@example.com` },
    ] });
    // The join code and passcode show once.
    await done.getByText('Mã cuộc họp').waitFor();
    await done.getByText('Mật mã', { exact: true }).waitFor();
    x.passcode = (await done.locator('dt', { hasText: 'Mật mã' }).locator('xpath=following-sibling::dd[1]').innerText()).trim();
    await done.getByRole('button', { name: 'Xong' }).click();
    const [made] = await until(() => meetingNamed(a, titles.plain).then((l) => l.length && l), 'created');
    const full = (await api(a, 'GET', `/api/v1/meetings/${made.id}`)).body.data;
    const guest = full.invitees.find((i) => i.email === `khach${run}@example.com`);
    if (!guest || guest.required !== true) throw new Error(`the outside guest should be required: ${JSON.stringify(full.invitees)}`);
    const bRow = full.invitees.find((i) => i.userId === mb.userId);
    if (!bRow || bRow.required !== false) throw new Error(`B should be optional: ${JSON.stringify(full.invitees)}`);
    if (full.descriptionHtml == null || !full.descriptionHtml.includes(`Bàn kế hoạch ${run}`)) throw new Error('the details are missing');
    if (full.timeZone == null) throw new Error('no time zone kept');
    await until(() => meetingNamed(b, titles.plain).then((l) => l.length > 0), 'B is invited');
  } },
  { id: 'T-145', title: 'Lịch họp: tuần/tháng, trả lời lời mời', async check(x) {
    const { a, b, titles } = x;
    await agenda(b);
    const row = item(b, titles.plain);
    await row.waitFor();
    await row.getByRole('button', { name: 'Chấp nhận' }).click();
    await until(async () => (await meetingNamed(b, titles.plain))[0]?.myResponse === 1, 'accepted');
    await row.getByRole('button', { name: 'Chấp nhận' }).and(b.locator('[aria-pressed=true]')).waitFor();
    // The month shows the day with its meeting.
    await b.getByRole('group', { name: 'Kiểu xem' }).getByRole('button', { name: 'Tháng' }).click();
    const grid = b.getByRole('grid');
    await grid.getByRole('gridcell', { name: /1 cuộc họp|\d+ cuộc họp/ }).first().waitFor();
    await b.getByRole('group', { name: 'Kiểu xem' }).getByRole('button', { name: 'Tuần', exact: true }).click();
    // One button joins: it opens the screen before joining (devices, camera and mic: T-150).
    await agenda(b);
    await item(b, titles.plain).getByRole('button', { name: 'Tham gia', exact: true }).click();
    await b.getByRole('region', { name: `Tham gia ${titles.plain}` }).waitFor();
    await b.goto(`${base}/calendar`);
    // The organiser sees no answer buttons on their own meeting.
    await agenda(a);
    await item(a, titles.plain).waitFor();
    if (await item(a, titles.plain).getByRole('button', { name: 'Chấp nhận' }).count()) throw new Error('the organiser is asked to answer');
  } },
  { id: 'T-141', title: 'Họp lặp lại', async check(x) {
    const { a, mb, titles } = x;
    const done = await newMeeting(a, { title: titles.weekly, time: '10:00', repeat: { label: 'Hằng tuần', count: 3 }, people: [{ query: mb.displayName, pick: mb.displayName }] });
    await done.getByRole('button', { name: 'Xong' }).click();
    const all = await until(async () => { const l = await meetingNamed(a, titles.weekly); return l.length === 3 && l; }, 'three occurrences');
    const gaps = all.map((m) => new Date(m.startAt).getTime()).sort().map((t, i, arr) => (i ? (t - arr[i - 1]) / 86400000 : 7)).slice(1);
    if (!gaps.every((g) => Math.abs(g - 7) < 0.1)) throw new Error(`not weekly: ${gaps}`);
    await agenda(a);
    // Its rule in words (T-979), as "Chủ Nhật hằng tuần, 3 lần".
    await item(a, titles.weekly).locator('.bc-calendar-repeat').filter({ hasText: /, 3 lần/ }).waitFor();
    // One occurrence can be cancelled alone.
    a.once('dialog', (d) => d.accept());
    await item(a, titles.weekly).getByRole('button', { name: 'Tuỳ chọn khác', expanded: false }).click(); // T-947
    await item(a, titles.weekly).getByRole('button', { name: 'Huỷ buổi này', exact: true }).click();
    await until(async () => (await meetingNamed(a, titles.weekly)).filter((m) => !m.cancelled).length === 2, 'one cancelled');
  } },
  { id: 'T-142', title: 'Họp trong kênh', async check(x) {
    const { a, b, team, titles } = x;
    const done = await newMeeting(a, { title: titles.channel, time: '14:00', channel: `${team.name} › Chung` });
    await done.getByRole('button', { name: 'Xong' }).click();
    // Everyone who reads the channel finds it there as a post (no invitation to the whole team: D49).
    await b.goto(`${base}/teams?team=${team.id}&channel=${team.channels[0].id}`);
    await b.getByRole('region', { name: 'Chung' }).getByText(titles.channel).first().waitFor();
  } },
  { id: 'T-148', title: 'Tuỳ chọn cuộc họp', async check(x) {
    const { a, titles } = x;
    await agenda(a);
    await item(a, titles.plain).getByRole('button', { name: 'Tuỳ chọn khác', expanded: false }).click(); // T-947
    await item(a, titles.plain).getByRole('button', { name: 'Tuỳ chọn cuộc họp' }).click();
    const options = dialog(a, 'Tuỳ chọn cuộc họp');
    await options.getByLabel('Ai được vào thẳng, không qua phòng chờ?').selectOption({ label: 'Chỉ người tổ chức' });
    await options.getByLabel('Ai được trình bày?').selectOption({ label: 'Chỉ người tổ chức' });
    await options.getByRole('checkbox', { name: 'Cho người dự bật camera' }).uncheck();
    await options.getByRole('button', { name: 'Lưu', exact: true }).click();
    const id = (await meetingNamed(a, titles.plain))[0].id;
    const saved = await until(async () => { const o = (await api(a, 'GET', `/api/v1/meetings/${id}/options`)).body.data; return o?.lobbyBypass === 'Organizers' && o; }, 'saved');
    if (saved.presenters !== 'Organizers' || saved.attendeeCamera !== false) throw new Error(JSON.stringify(saved));
  } },
  { id: 'T-147', title: 'Tham gia bằng mã cuộc họp và mật mã', async check(x) {
    const { a, b, titles } = x;
    const id = (await meetingNamed(a, titles.plain))[0].id;
    const code = (await api(a, 'GET', `/api/v1/meetings/${id}`)).body.data.joinCode;
    await b.goto(`${base}/meet/${code}`);
    await b.getByText(titles.plain).first().waitFor();
    await b.goto(`${base}/meet/000000000000`);
    await b.getByText('Không có cuộc họp nào mang mã này.').waitFor();
    // C was not invited: the code alone is not enough, the passcode is asked for and checked.
    const c = await signIn(loginC, x.size);
    try {
      await c.goto(`${base}/meet/${code}`);
      const page = c.getByRole('region', { name: titles.plain });
      const join = page.getByRole('button', { name: 'Tham gia', exact: true });
      await page.getByLabel('Mật mã').fill('sai-mat-ma');
      await join.click();
      await page.getByRole('alert').waitFor();
      await page.getByLabel('Mật mã').fill(x.passcode);
      await join.click();
      await c.getByRole('region', { name: `Tham gia ${titles.plain}` }).waitFor();
    } finally {
      await c.context().close();
    }
  } },
  { id: 'T-960', title: '(T-961 kèm) Một buổi của chuỗi có tiêu đề, nội dung, giờ riêng; người được mời thấy đúng buổi đó và được báo', shot: true, async check(x) {
    const { a, b, mb } = x;
    const title = `Chuỗi thử ${run} ${x.size.name}`, own = `${title} – buổi trình diễn`;
    const start = new Date(`${tomorrow()}T09:00:00+07:00`);
    const made = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: start.toISOString(), endAt: new Date(start.getTime() + 1800000).toISOString(),
      timeZone: 'Asia/Ho_Chi_Minh', recurrence: 'FREQ=DAILY;COUNT=3', invitees: [{ userId: mb.userId, required: true }] })).body.data.meeting;
    try {
      await agenda(a);
      await item(a, title).getByRole('button', { name: 'Sửa buổi này' }).click();
      const form = dialog(a, 'Sửa buổi này');
      await form.getByLabel('Tiêu đề', { exact: true }).fill(own);
      await form.getByLabel('Nội dung', { exact: true }).fill('Mang theo bản trình diễn');
      await form.getByLabel('Bắt đầu', { exact: true }).fill('10:30');
      await a.screenshot({ path: `${(await import('./lib.mjs')).outDir}calendar-T-960-${x.size.name}-form.png` });
      await form.getByRole('button', { name: 'Gửi cập nhật' }).click();
      await form.waitFor({ state: 'hidden' });
      await item(a, own).waitFor();
      const seen = (await meetingsOf(b)).filter((m) => m.id === made.id).map((m) => [m.title, new Date(m.startAt).getTime() - start.getTime()]);
      if (JSON.stringify(seen) !== JSON.stringify([[own, 5400000], [title, 86400000], [title, 172800000]])) throw new Error(`B sees ${JSON.stringify(seen)}`);
      await agenda(b);
      await item(b, own).waitFor();
      // T-961: B reads what it is about and who comes.
      await item(b, own).getByText('Chi tiết', { exact: true }).click();
      await item(b, own).locator('.bc-meeting-details-text').getByText('Mang theo bản trình diễn').waitFor();
      await item(b, own).getByText(`Người tổ chức: ${x.ma.displayName}`).waitFor();
      await item(b, own).getByRole('listitem').filter({ hasText: mb.displayName }).waitFor();
      const told = (await api(b, 'GET', '/api/v1/activity?limit=50')).body.data ?? [];
      if (!JSON.stringify(told).includes(own.slice(0, 40))) throw new Error('B is not told');
    } finally {
      await api(a, 'POST', `/api/v1/meetings/${made.id}/cancel`);
    }
    return b;
  } },
  { id: 'T-1013', title: 'Bớt người khỏi riêng một buổi rồi mời lại (T-960): người đó chỉ mất đúng buổi ấy', async check(x) {
    const { a, b, mb } = x;
    const title = `Bớt người ${run} ${x.size.name}`;
    const start = new Date(`${tomorrow()}T15:00:00+07:00`);
    const made = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: start.toISOString(), endAt: new Date(start.getTime() + 1800000).toISOString(),
      timeZone: 'Asia/Ho_Chi_Minh', recurrence: 'FREQ=DAILY;COUNT=3', invitees: [{ userId: mb.userId, required: true }] })).body.data.meeting;
    const days = async (page) => (await meetingsOf(page)).filter((m) => m.id === made.id).map((m) => Math.round((new Date(m.startAt) - start) / 86400000)).join();
    const edit = async (change) => {
      await agenda(a);
      await item(a, title).getByRole('button', { name: 'Sửa buổi này' }).click();
      const form = dialog(a, 'Sửa buổi này');
      await change(form);
      await form.getByRole('button', { name: 'Gửi cập nhật' }).click();
      await form.waitFor({ state: 'hidden' });
    };
    try {
      await edit((form) => form.getByRole('button', { name: `Bỏ ${mb.displayName}` }).click());
      await until(async () => (await days(b)) === '1,2', 'B has the other two');
      if ((await days(a)) !== '0,1,2') throw new Error('the organiser lost an occurrence');
      await edit(async (form) => {
        await form.getByLabel('Thêm người vào buổi này').fill(mb.displayName);
        await form.locator('.bc-meeting-found').getByRole('button', { name: mb.displayName }).first().click();
      });
      await until(async () => (await days(b)) === '0,1,2', 'B has all three again');
    } finally {
      await api(a, 'POST', `/api/v1/meetings/${made.id}/cancel`);
    }
  } },
  { id: 'T-143', title: 'Huỷ cuộc họp cho mọi người', async check(x) {
    // The mails themselves (REQUEST, CANCEL, SEQUENCE): MeetingsTests.
    const { a, b, titles } = x;
    await agenda(a);
    a.once('dialog', (d) => d.accept());
    await item(a, titles.plain).getByRole('button', { name: 'Tuỳ chọn khác', expanded: false }).click(); // T-947
    await item(a, titles.plain).getByRole('button', { name: 'Huỷ cuộc họp' }).click();
    await until(async () => (await meetingNamed(b, titles.plain))[0]?.cancelled, 'cancelled for B');
    await agenda(b);
    await item(b, titles.plain).getByText('Đã huỷ').waitFor();
  } },
  { id: 'T-cleanup', title: 'Dọn dữ liệu thử', async check(x) {
    for (const title of Object.values(x.titles)) {
      for (const m of await meetingNamed(x.a, title)) if (!m.cancelled) await api(x.a, 'POST', `/api/v1/meetings/${m.id}/cancel`);
    }
    await api(x.a, 'DELETE', `/api/v1/teams/${x.team.id}`);
  } },
];

await runGroup('calendar', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
