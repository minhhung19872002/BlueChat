// Acceptance group "townhall" (docs/doi-chieu-teams.md: T-189) through the web app against BlueID dev and the host media node,
// at both sizes. A schedules a town hall from the calendar with C presenting; B and D open its link and wait; A and C are in the
// green room; A starts it; B and D watch the stage and react, without microphone or camera, and do not see each other.
//   PASSWORD=… node accept/townhall.mjs
import { runGroup, signIn, api, base, fits } from './lib.mjs';
import { loginA, loginB, loginC, loginD } from './chat-lib.mjs';

const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const two = (n) => String(n).padStart(2, '0');
const localDate = (d) => `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}`;
const localTime = (d) => `${two(d.getHours())}:${two(d.getMinutes())}`;
const cardOf = (page, title) => page.locator('.bc-calendar-meetings > li').filter({ hasText: title }).first();

async function setup(size) {
  const [a, b, c, d] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size), await signIn(loginD, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc, md] = [await me(a), await me(b), await me(c), await me(d)];
  const made = [];
  return { page: a, a, b, c, d, ma, mb, mc, md, size, made,
    close: async () => {
      for (const p of [a, b, c, d]) { const leave = control(p, 'Rời cuộc gọi'); if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined); }
      for (const id of made) await api(a, 'POST', `/api/v1/meetings/${id}/cancel`).catch(() => undefined);
      for (const p of [a, b, c, d]) await p.context().close();
    } };
}

const rows = [
  { id: 'T-189', title: 'Town hall: phòng xanh rồi Bắt đầu, người dự vào bằng liên kết, chỉ xem và thả cảm xúc, không thấy nhau', shot: true, async check(x) {
    const { a, b, c, d, mb, md, size } = x;
    const title = `Town hall ${run} ${size.name}`;
    const start = new Date(Date.now() + 60000);
    if (localDate(start) !== localDate(new Date())) throw new Error('run this group after midnight has passed');
    // A schedules it from the calendar: organisation only, C presents.
    await a.goto(`${base}/calendar`);
    await a.getByRole('button', { name: 'Town hall mới', exact: true }).click();
    const dialog = a.getByRole('dialog', { name: 'Town hall mới' });
    await dialog.getByRole('textbox', { name: 'Tiêu đề' }).fill(title);
    await dialog.getByLabel('Ngày').fill(localDate(start));
    await dialog.getByLabel('Bắt đầu').fill(localTime(start));
    await dialog.getByRole('textbox', { name: 'Người trình bày' }).fill(x.mc.displayName);
    await dialog.getByRole('button', { name: x.mc.displayName, exact: true }).click();
    await dialog.getByRole('list', { name: 'Người trình bày' }).getByText(x.mc.displayName).waitFor();
    await dialog.getByRole('button', { name: 'Lên lịch', exact: true }).click();
    const done = a.getByRole('dialog', { name: 'Đã lên lịch town hall' });
    const link = await done.getByRole('textbox', { name: 'Liên kết tới town hall' }).inputValue();
    await done.getByRole('button', { name: 'Xong' }).click();
    const code = new URL(link).pathname.split('/').pop();
    const card = cardOf(a, title);
    await card.waitFor({ timeout: 20000 });
    const listed = (await api(a, 'GET', `/api/v1/meetings?from=${encodeURIComponent(new Date(Date.now() - 3600000).toISOString())}&to=${encodeURIComponent(new Date(Date.now() + 7200000).toISOString())}`)).body.data;
    const meeting = listed.find((m) => m.title === title);
    x.made.push(meeting.id);

    // B and D open the link: no passcode; they wait until it starts.
    for (const p of [b, d]) {
      await p.goto(`${base}/meet/${code}`);
      await p.getByRole('region', { name: title }).getByRole('button', { name: 'Tham gia', exact: true }).click();
      await p.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
      await p.getByText(/chờ/i).filter({ visible: true }).first().waitFor({ timeout: 30000 });

    }
    // A and C are in the green room before the start.
    await card.getByRole('button', { name: 'Tham gia', exact: true }).click();
    await a.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await callView(a).getByText('Bạn là người tổ chức').waitFor({ timeout: 30000 });
    await c.goto(`${base}/calendar`);
    await cardOf(c, title).getByRole('button', { name: 'Tham gia', exact: true }).click();
    await c.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await callView(c).getByText('Bạn là người trình bày').waitFor({ timeout: 30000 });
    if (await callView(b).isVisible().catch(() => false) && await callView(b).getByText('Bạn là người dự').isVisible().catch(() => false)) {
      throw new Error('an attendee is in before the start');
    }
    // A starts it from the green room; the attendees come in.
    await callView(a).getByRole('button', { name: 'Bắt đầu town hall' }).click();
    for (const p of [b, d]) await callView(p).getByText('Bạn là người dự').waitFor({ timeout: 45000 });
    // An attendee watches: microphone and camera locked, reactions open; sees the stage, not the other attendee.
    const mic = control(b, 'Micro của bạn bị tắt trong cuộc họp này');
    await mic.waitFor();
    if (await mic.isEnabled()) throw new Error("the attendee's microphone is not locked");
    if (await callView(b).getByRole('button', { name: /^Camera của bạn bị tắt/ }).last().isEnabled()) throw new Error("the attendee's camera is not locked");
    await callView(b).getByText(x.mc.displayName).first().waitFor({ timeout: 20000 });
    if (await callView(b).getByText(md.displayName).count()) throw new Error('an attendee sees another attendee');
    // Only how many watch: B and D.
    await callView(b).getByText('2 người đang xem').waitFor({ timeout: 20000 });
    await control(b, 'Cảm xúc').click();
    await callView(b).getByRole('button', { name: 'Vỗ tay' }).click();
    await callView(a).locator('.bc-call-reactions').getByText('Vỗ tay').first().waitFor({ state: 'attached', timeout: 15000 });
    const fit = await fits(b);
    if (!fit.ok) throw new Error(`the attendee's view scrolls sideways: ${fit.scroll} > ${fit.width}`);
    void mb;
    for (const p of [b, d, c]) await control(p, 'Rời cuộc gọi').click();
    return b;
  } },
];

await runGroup('townhall', setup, rows, { only: process.env.ONLY?.split(',') });
