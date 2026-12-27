// Acceptance group "webinar" (docs/doi-chieu-teams.md: T-185, T-187, T-188) through the web app against BlueID dev and the host media
// node, at both sizes. A schedules webinars from the calendar; people without an account register on the public page and use the
// private link from their real mail (Mailpit, MAILPIT); B registers inside the organisation and is approved; C presents.
//   PASSWORD=… node accept/webinar.mjs
// Public registration takes 10 per address an hour (PublicFormLimit): one run of both sizes stays under it.
import { runGroup, signIn, api, base, until, launch, fits } from './lib.mjs';
import { loginA, loginB, loginC } from './chat-lib.mjs';

const mailpit = process.env.MAILPIT ?? 'http://127.0.0.1:54125';
const run = Date.now() % 100000;
// Someone signed out reads English, the default language (docs/00 D136); the people signed in have chosen Vietnamese.
const callView = (page) => page.getByRole('region', { name: /^(Cuộc gọi|Call)$/ });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const two = (n) => String(n).padStart(2, '0');
const localDate = (d) => `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}`;
const localTime = (d) => `${two(d.getHours())}:${two(d.getMinutes())}`;

/** A browser of someone without an account, at the size. */
async function stranger(size) {
  const context = await (await launch()).newContext({ viewport: { width: size.width, height: size.height }, deviceScaleFactor: 1,
    isMobile: size.width < 600, hasTouch: size.width < 600, locale: 'vi-VN', timezoneId: 'Asia/Ho_Chi_Minh' });
  return context.newPage();
}
/** The private link in the newest mail to `to` whose body has `marker`. */
async function linkFor(to, marker) {
  // The newest mail with a private link: "On the waitlist" has none, and the seat that frees up brings another mail.
  const link = await until(async () => {
    const found = await (await fetch(`${mailpit}/api/v1/search?query=${encodeURIComponent(`to:"${to}" ${marker}`)}`)).json();
    for (const message of found.messages ?? []) {
      const mail = await (await fetch(`${mailpit}/api/v1/message/${message.ID}`)).json();
      const own = String(mail.HTML ?? '').match(/href="([^"]*\/webinar\/[^"]*[?&]t=[^"]*)"/)?.[1];
      if (own) return own.replaceAll('&amp;', '&');
    }
    return null;
  }, `a mail with a private link to ${to}`, 60000);
  const url = new URL(link);
  return `${base}${url.pathname}${url.search}`;
}
const cardOf = (page, title) => page.locator('.bc-calendar-meetings > li').filter({ hasText: title }).first();
async function calendarCard(page, title) {
  await page.goto(`${base}/calendar`);
  const card = cardOf(page, title);
  await card.waitFor({ timeout: 20000 });
  return card;
}

async function setup(size) {
  const [a, b, c] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc] = [await me(a), await me(b), await me(c)];
  const made = [];
  return { page: a, a, b, c, ma, mb, mc, size, made,
    close: async () => {
      for (const p of [a, b, c]) { const leave = control(p, 'Rời cuộc gọi'); if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined); }
      for (const id of made) await api(a, 'POST', `/api/v1/meetings/${id}/cancel`).catch(() => undefined);
      for (const p of [a, b, c]) await p.context().close();
    } };
}

const rows = [
  { id: 'T-185', title: 'Webinar: trang đăng ký công khai, câu hỏi bắt buộc, sức chứa và danh sách chờ, một email một chỗ, duyệt, đóng đăng ký', async check(x) {
    const { a, b, size } = x;
    const title = `Webinar mở ${run} ${size.name}`;
    // Later today: the calendar opens on today.
    const start = new Date(Date.now() + 2 * 3600000);
    if (localDate(start) !== localDate(new Date())) throw new Error('run this group before 22:00 local time');
    // A schedules it from the calendar: public, 1 seat with a waitlist, one required question.
    await a.goto(`${base}/calendar`);
    await a.getByRole('button', { name: 'Thêm công cụ lịch' }).click(); // T-948
    await a.getByRole('button', { name: 'Webinar mới', exact: true }).click();
    const dialog = a.getByRole('dialog', { name: 'Webinar mới' });
    await dialog.getByRole('textbox', { name: 'Tiêu đề' }).fill(title);
    await dialog.getByLabel('Ngày', { exact: true }).fill(localDate(start));
    await dialog.getByLabel('Bắt đầu', { exact: true }).fill(localTime(start));
    await dialog.getByRole('spinbutton', { name: 'Sức chứa' }).fill('1');
    await dialog.getByRole('checkbox', { name: 'Danh sách chờ khi đủ chỗ' }).check();
    await dialog.getByRole('button', { name: 'Thêm câu hỏi' }).click();
    await dialog.getByRole('textbox', { name: 'Câu hỏi 1' }).fill('Công ty');
    await dialog.getByRole('checkbox', { name: 'Bắt buộc' }).check();
    await dialog.getByRole('button', { name: 'Xuất bản trang', exact: true }).click();
    const done = a.getByRole('dialog', { name: 'Đã lên lịch webinar' });
    const link = await done.getByRole('textbox', { name: 'Trang đăng ký' }).inputValue();
    const fit = await fits(a);
    if (!fit.ok) throw new Error(`the webinar dialog scrolls sideways: ${fit.scroll} > ${fit.width} (${fit.wide.join(', ')})`);
    await done.getByRole('button', { name: 'Xong' }).click();
    const code = new URL(link).pathname.split('/').pop();
    const listed = (await api(a, 'GET', `/api/v1/meetings?from=${encodeURIComponent(new Date(start.getTime() - 3600000).toISOString())}&to=${encodeURIComponent(new Date(start.getTime() + 7200000).toISOString())}`)).body.data;
    x.made.push(listed.find((m) => m.title === title).id);

    // Someone without an account: the page, one seat left, the required question.
    const g1 = await stranger(size);
    const g1mail = `khach1.${run}.${size.name}@example.test`;
    try {
      await g1.goto(`${base}/webinar/${code}`);
      await g1.getByRole('heading', { name: title }).waitFor();
      await g1.getByText('Seats left: 1').waitFor();
      await g1.getByRole('textbox', { name: 'Your name' }).fill('Khách Một');
      await g1.getByRole('textbox', { name: 'Email' }).fill(g1mail);
      const register = g1.getByRole('button', { name: 'Register', exact: true });
      if (await register.isEnabled()) throw new Error('registering without the required answer');
      await g1.getByRole('textbox', { name: 'Công ty (required)' }).fill('Công ty Một');
      await register.click();
      await g1.getByRole('status').filter({ hasText: "You're registered" }).waitFor();
      const pageFit = await fits(g1);
      if (!pageFit.ok) throw new Error(`the registration page scrolls sideways: ${pageFit.scroll} > ${pageFit.width}`);
      // One address, one seat.
      await g1.reload();
      await g1.getByRole('heading', { name: title }).waitFor();
      await g1.getByText('The webinar is full.').waitFor();
      await g1.getByRole('textbox', { name: 'Your name' }).fill('Khách Một');
      await g1.getByRole('textbox', { name: 'Email' }).fill(g1mail);
      await g1.getByRole('textbox', { name: 'Công ty (required)' }).fill('Công ty Một');
      await g1.getByRole('button', { name: 'Register', exact: true }).click();
      await g1.getByRole('alert').waitFor();
    } finally { /* g1 is used again below */ }

    // Full: the next one waits.
    const g2 = await stranger(size);
    const g2mail = `khach2.${run}.${size.name}@example.test`;
    await g2.goto(`${base}/webinar/${code}`);
    await g2.getByRole('textbox', { name: 'Your name' }).fill('Khách Hai');
    await g2.getByRole('textbox', { name: 'Email' }).fill(g2mail);
    await g2.getByRole('textbox', { name: 'Công ty (required)' }).fill('Công ty Hai');
    await g2.getByRole('button', { name: 'Register', exact: true }).click();
    await g2.getByRole('status').filter({ hasText: "you're on the waitlist" }).waitFor();

    // The first gives the seat back from their own link; the waitlist moves up.
    await g1.goto(await linkFor(g1mail, title));
    await g1.getByText('This is your own link to the webinar.').waitFor();
    g1.once('dialog', (d) => void d.accept());
    await g1.getByRole('button', { name: 'Cancel my registration' }).click();
    await g1.getByRole('status').filter({ hasText: 'Your registration is cancelled.' }).waitFor();
    await linkFor(g2mail, title); // the promoted one gets their link

    // A sees who registered, with the answers, and closes registration.
    const card = await calendarCard(a, title);
    await card.getByRole('button', { name: 'Đăng ký', exact: true }).click();
    const list = a.getByRole('dialog', { name: `Đăng ký: ${title}` });
    const row = (name) => list.getByRole('row').filter({ hasText: name });
    await row('Khách Hai').getByText('Đã đăng ký', { exact: true }).waitFor();
    await row('Khách Một').getByText('Đã huỷ', { exact: true }).waitFor();
    await list.getByText('Công ty Hai').first().waitFor();
    await list.getByRole('button', { name: 'Đóng đăng ký' }).click();
    await list.getByRole('button', { name: 'Mở lại đăng ký' }).waitFor();
    await g2.goto(`${base}/webinar/${code}`);
    await g2.getByText('Registration is closed.').waitFor();
    await list.getByRole('button', { name: 'Đóng', exact: true }).click();
    for (const p of [g1, g2]) await p.context().close();

    // Organisation only, approval: B registers as himself; a stranger does not see it; A approves.
    const closed = (await api(a, 'POST', '/api/v1/webinars', { title: `Webinar nội bộ ${run} ${size.name}`, descriptionHtml: null,
      startAt: start.toISOString(), endAt: new Date(start.getTime() + 3600000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh', presenterIds: [],
      settings: { public: false, capacity: null, waitlist: false, requireApproval: true, registrationOpen: true, questions: [] } })).body.data;
    x.made.push(closed.id);
    await b.goto(`${base}/webinar/${closed.joinCode}`);
    await b.getByRole('button', { name: 'Đăng ký', exact: true }).click();
    await b.getByRole('status').filter({ hasText: 'Người tổ chức sẽ xem đăng ký của bạn' }).waitFor();
    const g3 = await stranger(size);
    await g3.goto(`${base}/webinar/${closed.joinCode}`);
    await g3.getByRole('alert').filter({ hasText: 'only people of its organisation' }).waitFor();
    await g3.context().close();
    const card2 = await calendarCard(a, closed.title);
    await card2.getByRole('button', { name: 'Đăng ký', exact: true }).click();
    const list2 = a.getByRole('dialog', { name: `Đăng ký: ${closed.title}` });
    await list2.getByRole('row').filter({ hasText: x.mb.displayName }).getByText('Chờ duyệt', { exact: true }).waitFor();
    await list2.getByRole('button', { name: `Duyệt ${x.mb.displayName}` }).click();
    await list2.getByRole('row').filter({ hasText: x.mb.displayName }).getByText('Đã đăng ký', { exact: true }).waitFor();
    await list2.getByRole('button', { name: 'Đóng', exact: true }).click();
  } },
  { id: 'T-187', title: 'Webinar: người trình bày nói và bật hình, người dự không; người ngoài vào bằng liên kết riêng qua phòng chờ', async check(x) {
    const { a, c, mc, size } = x;
    const title = `Webinar trực tiếp ${run} ${size.name}`;
    const start = new Date(Date.now() - 60000);
    const w = (await api(a, 'POST', '/api/v1/webinars', { title, descriptionHtml: null, startAt: start.toISOString(),
      endAt: new Date(start.getTime() + 3600000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh', presenterIds: [mc.userId],
      settings: { public: true, capacity: null, waitlist: false, requireApproval: false, registrationOpen: true, questions: [] } })).body.data;
    x.made.push(w.id);
    x.live = { id: w.id, title };
    // A stranger registers and opens the private link from the mail.
    const g = await stranger(size);
    const mail = `khach.truc.tiep.${run}.${size.name}@example.test`;
    try {
      await g.goto(`${base}/webinar/${w.joinCode}`);
      await g.getByRole('textbox', { name: 'Your name' }).fill('Khách Xem');
      await g.getByRole('textbox', { name: 'Email' }).fill(mail);
      await g.getByRole('button', { name: 'Register', exact: true }).click();
      await g.getByRole('status').filter({ hasText: "You're registered" }).waitFor();
      // The organiser and the presenter join from their calendars.
      for (const p of [a, c]) {
        const card = await calendarCard(p, title);
        await card.getByRole('button', { name: 'Tham gia', exact: true }).click();
        await p.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
      }
      await callView(a).getByText('Bạn là người tổ chức').waitFor({ timeout: 30000 });
      await callView(c).getByText('Bạn là người trình bày').waitFor({ timeout: 30000 });
      await control(c, 'Tắt micro').waitFor();
      // The stranger joins with the private link: no passcode, through the lobby.
      await g.goto(await linkFor(mail, title));
      await g.getByRole('button', { name: 'Join the webinar' }).click();
      // Their devices first, as anyone joining (BUG-335).
      await g.getByRole('button', { name: 'Join now' }).click();
      await a.getByRole('complementary', { name: 'Đang chờ vào (1)' }).getByText('Khách Xem', { exact: true }).waitFor({ timeout: 60000 });
      await until(async () => (await g.locator('body').innerText()).includes('Someone in the meeting will let you in soon.'), 'the stranger is told they wait', 30000);
      const waiting = a.getByRole('complementary', { name: 'Đang chờ vào (1)' });
      // The name of whoever waits can be read in full (BUG-124).
      const cut = await waiting.getByText('Khách Xem', { exact: true }).evaluate((el) => el.scrollWidth > el.clientWidth);
      if (cut) throw new Error('the waiting name is cut short');
      await waiting.getByRole('button', { name: 'Cho Khách Xem vào', exact: true }).click();
      await callView(g).getByText("You're an attendee").waitFor({ timeout: 30000 });
      // An attendee: microphone and camera locked, reactions open.
      const mic = control(g, 'Your microphone is turned off for this meeting');
      await mic.waitFor();
      if (await mic.isEnabled()) throw new Error("the attendee's microphone is not locked");
      const camera = callView(g).getByRole('button', { name: /^Your camera is turned off/ }).last();
      if (await camera.isEnabled()) throw new Error("the attendee's camera is not locked");
      await g.keyboard.press('Control+Shift+M');
      if (!(await control(g, 'Your microphone is turned off for this meeting').isVisible())) throw new Error('the shortcut opened the microphone');
      const gfit = await fits(g);
      if (!gfit.ok) throw new Error(`the attendee's call scrolls sideways: ${gfit.scroll} > ${gfit.width}`);
      // Attendance is sampled every few seconds (T-176): stay until it has the stranger, as anyone watching would.
      await until(async () => {
        const [room] = (await api(a, 'GET', `/api/v1/meetings/${w.id}/rooms`)).body.data ?? [];
        const report = room && (await api(a, 'GET', `/api/v1/calls/${room.callId}/attendance`)).body.data;
        return report?.people.some((p) => p.displayName === 'Khách Xem');
      }, 'the stranger is in the attendance', 30000);
      await control(g, 'Leave the call').click();
    } finally {
      await g.context().close();
    }
    for (const p of [c, a]) await control(p, 'Rời cuộc gọi').click();
  } },
  { id: 'T-188', title: 'Webinar: danh sách đăng ký có câu trả lời và thời gian đã dự, tải CSV; điểm danh của lần họp (ai, vai trò, vào/rời, bao lâu), tải CSV', shot: true, async check(x) {
    const { a, ma, mc } = x;
    if (!x.live) throw new Error('T-187 did not run first');
    const { title } = x.live;
    const card = await calendarCard(a, title);
    await card.getByRole('button', { name: 'Đăng ký', exact: true }).click();
    const list = a.getByRole('dialog', { name: `Đăng ký: ${title}` });
    const guest = list.getByRole('row').filter({ hasText: 'Khách Xem' });
    await guest.getByText('Đã đăng ký', { exact: true }).waitFor();
    // The stranger was in the webinar: how long, not "did not attend" (the call is written up when it ends).
    await until(async () => {
      await list.getByRole('button', { name: 'Đóng', exact: true }).click();
      await (await calendarCard(a, title)).getByRole('button', { name: 'Đăng ký', exact: true }).click();
      const cells = await guest.getByRole('cell').allInnerTexts();
      return cells.some((c) => /\d+:\d\d/.test(c) || /\d+ (giây|phút)/.test(c));
    }, "the stranger's time in the webinar is shown", 60000);
    const [download] = await Promise.all([a.waitForEvent('download'), list.getByRole('button', { name: 'Tải CSV' }).click()]);
    const csv = await (await download.createReadStream()).toArray().then((parts) => Buffer.concat(parts).toString('utf8'));
    if (!csv.includes('Khách Xem') || !/attend|dự/i.test(csv.split(/\r?\n/)[0])) throw new Error(`the registrations CSV is ${csv.slice(0, 300)}`);
    await fits(a);
    await list.getByRole('button', { name: 'Đóng', exact: true }).click();

    // Attendance of the meeting: everyone who came, with their role and times.
    const past = await calendarCard(a, title);
    const attended = past.getByRole('button', { name: 'Điểm danh', exact: true });
    if (!(await attended.isVisible())) await past.getByRole('button', { name: 'Tuỳ chọn khác', expanded: false }).click(); // T-947
    await attended.click();
    const attendance = a.getByRole('dialog', { name: `Điểm danh · ${title}` });
    for (const name of ['Khách Xem', ma.displayName, mc.displayName]) await attendance.getByRole('row').filter({ hasText: name }).first().waitFor();
    const [report] = await Promise.all([a.waitForEvent('download'), attendance.getByRole('button', { name: 'Tải CSV' }).click()]);
    const text = await (await report.createReadStream()).toArray().then((parts) => Buffer.concat(parts).toString('utf8'));
    for (const name of ['Khách Xem', mc.displayName]) if (!text.includes(name)) throw new Error(`the attendance CSV lacks ${name}`);
    await fits(a);
  } },
];

await runGroup('webinar', setup, rows, { only: process.env.ONLY?.split(',') });
