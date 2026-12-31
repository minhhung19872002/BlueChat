// Acceptance group "townhall" (docs/doi-chieu-teams.md: T-189, T-190, T-1020) through the web app against BlueID dev and the host media node,
// at both sizes. A schedules a town hall from the calendar with C presenting; B and D open its link and wait; A and C are in the
// green room; A starts it; B and D watch the stage and react, without microphone or camera, and do not see each other.
//   PASSWORD=… node accept/townhall.mjs
import { runGroup, signIn, api, base, fits, until } from './lib.mjs';
import { loginA, loginB, loginC, loginD, pressControl } from './chat-lib.mjs';

const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const two = (n) => String(n).padStart(2, '0');
const localDate = (d) => `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}`;
const localTime = (d) => `${two(d.getHours())}:${two(d.getMinutes())}`;
const panel = (page, name) => page.getByRole('complementary', { name, exact: true });
async function open(page, name) {
  if (!(await panel(page, name).isVisible().catch(() => false))) await pressControl(page, name);
  await panel(page, name).waitFor();
  return panel(page, name);
}
const cardOf = (page, title) => page.locator('.bc-calendar-meetings > li').filter({ hasText: title }).first();

async function setup(size) {
  const [a, b, c, d] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size), await signIn(loginD, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc, md] = [await me(a), await me(b), await me(c), await me(d)];
  const made = [];
  const x = { page: a, a, b, c, d, ma, mb, mc, md, size, made,
    close: async () => {
      for (const p of [a, b, c, d]) { const leave = control(p, 'Rời cuộc gọi'); if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined); }
      for (const id of made) await api(a, 'POST', `/api/v1/meetings/${id}/cancel`).catch(() => undefined);
      for (const p of [a, b, c, d, x.outside]) await p?.context().close();
    } };
  return x;
}

const rows = [
  { id: 'T-189', title: 'Town hall: phòng xanh rồi Bắt đầu, người dự vào bằng liên kết, chỉ xem và thả cảm xúc, không thấy nhau', shot: true, async check(x) {
    const { a, b, c, d, mb, md, size } = x;
    const title = `Town hall ${run} ${size.name}`;
    const start = new Date(Date.now() + 60000);
    if (localDate(start) !== localDate(new Date())) throw new Error('run this group after midnight has passed');
    // A schedules it from the calendar: organisation only, C presents.
    await a.goto(`${base}/calendar`);
    await a.getByRole('button', { name: 'Thêm công cụ lịch' }).click(); // T-948
    await a.getByRole('button', { name: 'Họp toàn thể mới', exact: true }).click();
    const dialog = a.getByRole('dialog', { name: 'Họp toàn thể mới' });
    await dialog.getByRole('textbox', { name: 'Tiêu đề' }).fill(title);
    await dialog.getByLabel('Ngày', { exact: true }).fill(localDate(start));
    await dialog.getByLabel('Bắt đầu', { exact: true }).fill(localTime(start));
    await dialog.getByRole('textbox', { name: 'Người trình bày' }).fill(x.mc.displayName);
    await dialog.getByRole('button', { name: x.mc.displayName, exact: true }).click();
    await dialog.getByRole('list', { name: 'Người trình bày' }).getByText(x.mc.displayName).waitFor();
    await dialog.getByRole('button', { name: 'Lên lịch', exact: true }).click();
    const done = a.getByRole('dialog', { name: 'Đã lên lịch họp toàn thể' });
    const link = await done.getByRole('textbox', { name: 'Liên kết tới buổi họp toàn thể' }).inputValue();
    await done.getByRole('button', { name: 'Xong' }).click();
    const code = new URL(link).pathname.split('/').pop();
    const card = cardOf(a, title);
    await card.waitFor({ timeout: 20000 });
    const listed = (await api(a, 'GET', `/api/v1/meetings?from=${encodeURIComponent(new Date(Date.now() - 3600000).toISOString())}&to=${encodeURIComponent(new Date(Date.now() + 7200000).toISOString())}`)).body.data;
    const meeting = listed.find((m) => m.title === title);
    x.made.push(meeting.id);

    // Discover (T-1042): B, not invited, finds it among the organisation's events; A takes it out of there in the options and puts it back.
    const found = async () => {
      await b.goto(`${base}/events`);
      await b.getByRole('tab', { name: 'Khám phá' }).click();
      const more = b.getByRole('region', { name: 'Sự kiện khác của tổ chức' });
      await more.waitFor();
      await b.waitForLoadState('networkidle').catch(() => undefined);
      return more.getByRole('listitem').filter({ hasText: title });
    };
    await (await found()).getByRole('link', { name: 'Mở', exact: true }).waitFor({ timeout: 15000 });
    const eventsFit = await fits(b);
    if (!eventsFit.ok) throw new Error(`Discover scrolls sideways: ${eventsFit.scroll} > ${eventsFit.width}`);
    const options = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/options`)).body.data;
    if (options.discoverable !== true) throw new Error('a new town hall is not shown in Discover');
    await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, discoverable: false });
    if (await (await found()).count() !== 0) throw new Error('Discover shows a town hall taken out of it');
    await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, options);

    // An external presenter (T-864): A adds them on the town hall; their own link, opened without an account, leads past the lobby before the start.
    await card.getByRole('button', { name: 'Người trình bày bên ngoài', exact: true }).click();
    const outside = a.getByRole('dialog', { name: `Người trình bày bên ngoài của ${title}` });
    await outside.getByRole('textbox', { name: 'Tên' }).fill('Sam Ngoài');
    await outside.getByRole('textbox', { name: 'Email' }).fill(`sam-${run}-${size.name}@ext.test`);
    await outside.getByRole('button', { name: 'Lưu và gửi lời mời' }).click();
    await outside.getByText('Sam Ngoài').waitFor({ timeout: 15000 });
    const dialogFit = await fits(a);
    if (!dialogFit.ok) throw new Error(`the external presenters scroll sideways: ${dialogFit.scroll} > ${dialogFit.width}`);
    await outside.getByRole('button', { name: 'Xong', exact: true }).click();
    const own = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/webinar/external-presenters`)).body.data[0].link;
    // As a person's browser: an automated one is taken for a bot and waits in the lobby, whatever the link.
    const userAgent = (await a.evaluate(() => navigator.userAgent)).replace('HeadlessChrome', 'Chrome');
    const context = await a.context().browser().newContext({ userAgent, viewport: { width: size.width, height: size.height }, locale: 'vi-VN', ignoreHTTPSErrors: true, permissions: ['microphone', 'camera'] });
    await context.addInitScript(() => Object.defineProperty(Navigator.prototype, 'webdriver', { get: () => false }));
    x.outside = await context.newPage();
    await x.outside.goto(`${base}${new URL(own).pathname}${new URL(own).search}`);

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
    // Without an account the page is in English (the owner's decision of 2026-12-14).
    await x.outside.getByRole('button', { name: 'Join now' }).click();
    await x.outside.getByRole('region', { name: 'Call', exact: true }).getByText("You're a presenter").waitFor({ timeout: 30000 });
    if (await callView(b).isVisible().catch(() => false) && await callView(b).getByText('Bạn là người dự').isVisible().catch(() => false)) {
      throw new Error('an attendee is in before the start');
    }
    // A starts it from the green room; the attendees come in.
    await callView(a).getByRole('button', { name: 'Bắt đầu họp toàn thể' }).click();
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
    x.live = true; // T-190 goes on in this town hall
    return b;
  } },
  // Needs the recorder too (scripts/dev-blueid.sh recorder): what was shown is kept in parts of 20 s.
  { id: 'T-1020', title: 'Town hall: người dự tua lại phần đã chiếu trong khi đang phát, có hình và tiếng, rồi về trực tiếp', shot: true, async check(x) {
    const { a, b, c } = x;
    if (!x.live) throw new Error('T-189 did not run first');
    const on = control(c, 'Bật camera');
    if (await on.isVisible().catch(() => false)) await on.click();
    const bar = callView(b).getByRole('group', { name: 'Tua lại buổi họp toàn thể' });
    const position = bar.getByRole('slider', { name: 'Vị trí trong buổi họp' });
    // Two whole parts, so that playing goes over from one to the next.
    await until(async () => (await position.count()) && Number(await position.getAttribute('max')) >= 38000, 'two parts to rewind to', 120000);
    if (await callView(a).getByRole('group', { name: 'Tua lại buổi họp toàn thể' }).count()) throw new Error('an organiser is offered rewinding');
    await bar.getByRole('button', { name: 'Xem từ đầu' }).click();
    const player = callView(b).getByRole('region', { name: 'Đoạn trước của buổi họp toàn thể' });
    await player.waitFor({ timeout: 15000 });
    // From a moment in the first part (the camera was on by then), over its end.
    await position.fill('14000');
    const playing = () => player.evaluate((el) => {
      const video = [...el.querySelectorAll('figure:not([hidden]) video')].find((v) => v.videoWidth > 0);
      if (!video) return null;
      const canvas = Object.assign(document.createElement('canvas'), { width: 64, height: 36 });
      const pen = canvas.getContext('2d');
      pen.drawImage(video, 0, 0, 64, 36);
      const pixels = pen.getImageData(0, 0, 64, 36).data;
      return { source: video.src, time: video.currentTime, bright: Math.max(...pixels.filter((_, i) => i % 4 !== 3)) };
    });
    const first = await until(async () => { const p = await playing(); return p && p.bright > 40 && p; }, 'a picture of the first part', 20000);
    const second = await until(async () => { const p = await playing(); return p && p.source !== first.source && p.bright > 40 && p.time > 0.5 && p; }, 'a picture of the second part', 30000);
    void second;
    const loudest = await player.evaluate(async (el) => {
      const context = new OfflineAudioContext(1, 48000, 48000);
      let peak = 0;
      for (const audio of el.querySelectorAll('audio')) {
        const sound = await context.decodeAudioData(await (await fetch(audio.src)).arrayBuffer());
        for (const v of sound.getChannelData(0)) peak = Math.max(peak, Math.abs(v));
      }
      return peak;
    });
    if (loudest < 0.01) throw new Error(`the kept sound is silent (${loudest})`);
    const fit = await fits(b);
    if (!fit.ok) throw new Error(`rewinding scrolls sideways: ${fit.scroll} > ${fit.width}`);
    await b.screenshot({ path: `accept/out/townhall-rewound-${x.size.name}.png` });
    await bar.getByRole('button', { name: 'Xem trực tiếp' }).click();
    await player.waitFor({ state: 'detached', timeout: 10000 });
    await bar.getByText('Trực tiếp', { exact: true }).waitFor();
    return b;
  } },
  { id: 'T-190', title: 'Town hall: Hỏi & Đáp kiểm duyệt sẵn — câu hỏi của người dự chờ người tổ chức đăng, người khác bình chọn, người tổ chức trả lời và ẩn', async check(x) {
    const { a, b, c, d, size } = x;
    if (!x.live) throw new Error('T-189 did not run first');
    const asked = `Lộ trình quý tới ${run} ${size.name}?`;
    const hidden = `Câu hỏi lạc đề ${run} ${size.name}`;
    // B asks: it waits for moderation and only B (as theirs) and the organiser see it.
    const bQa = await open(b, 'Hỏi đáp');
    // With the reactions open as well, the question box and its button are not covered (BUG-144: on a phone they were).
    if (!(await callView(b).getByRole('toolbar', { name: 'Cảm xúc' }).isVisible())) await control(b, 'Cảm xúc').click();
    for (const target of [bQa.getByRole('textbox', { name: 'Đặt câu hỏi' }), bQa.getByRole('button', { name: 'Hỏi', exact: true })]) {
      const covered = await target.evaluate((el) => {
        const box = el.getBoundingClientRect();
        const hit = document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
        return hit && !el.contains(hit) ? (hit.closest('[aria-label]')?.getAttribute('aria-label') ?? hit.tagName) : null;
      });
      if (covered) throw new Error(`the Q&A's ${await target.getAttribute('aria-label') ?? 'button'} is covered by ${covered}`);
    }
    await bQa.getByRole('textbox', { name: 'Đặt câu hỏi' }).fill(asked);
    await bQa.getByRole('button', { name: 'Hỏi', exact: true }).click();
    await bQa.getByText('Câu hỏi của bạn đang chờ duyệt').first().waitFor({ timeout: 15000 });
    const dQa = await open(d, 'Hỏi đáp');
    await dQa.getByRole('textbox', { name: 'Đặt câu hỏi' }).fill(hidden);
    await dQa.getByRole('button', { name: 'Hỏi', exact: true }).click();
    await dQa.getByText('Câu hỏi của bạn đang chờ duyệt').first().waitFor({ timeout: 15000 });
    if (await dQa.getByText(asked).count()) throw new Error("an attendee sees another's question waiting for moderation");
    const aQa = await open(a, 'Hỏi đáp');
    const waiting = aQa.getByRole('region', { name: 'Chờ duyệt' });
    await waiting.getByText(asked).waitFor({ timeout: 20000 });
    await waiting.getByText(hidden).waitFor({ timeout: 20000 });
    // The organiser publishes one and hides the other.
    await waiting.getByRole('listitem').filter({ hasText: asked }).getByRole('button', { name: 'Đăng' }).click();
    await waiting.getByRole('listitem').filter({ hasText: hidden }).getByRole('button', { name: 'Ẩn' }).click();
    const item = dQa.getByRole('listitem').filter({ hasText: asked }).first();
    await item.waitFor({ timeout: 20000 });
    // The presenter sees it too; D votes.
    const cQa = await open(c, 'Hỏi đáp');
    await cQa.getByText(asked).first().waitFor({ timeout: 20000 });
    await item.getByRole('button', { name: 'Bình chọn câu hỏi này (0)' }).click();
    await item.getByRole('button', { name: 'Bỏ bình chọn (1)' }).waitFor({ timeout: 15000 });
    // The organiser replies as the organiser and marks it answered; everyone sees it.
    const aItem = aQa.getByRole('listitem').filter({ hasText: asked }).first();
    await aItem.getByRole('button', { name: 'Trả lời', exact: true }).click();
    const answer = `Có trong thư tuần sau ${run}`;
    await aQa.getByRole('textbox', { name: `Trả lời: ${asked}` }).fill(answer);
    await aQa.getByRole('checkbox', { name: 'Trả lời với tư cách người tổ chức' }).check();
    await aQa.getByRole('button', { name: 'Gửi', exact: true }).click();
    await aItem.getByRole('button', { name: 'Đánh dấu đã trả lời' }).click();
    const bItem = bQa.getByRole('listitem').filter({ hasText: asked }).first();
    await bItem.getByText('Đã trả lời').waitFor({ timeout: 20000 });
    const replies = bItem.getByRole('list', { name: 'Các câu trả lời' });
    await replies.getByText(answer).waitFor({ timeout: 20000 });
    await replies.getByText('Người tổ chức', { exact: true }).waitFor();
    // The hidden one never reaches anyone else.
    if (await bQa.getByText(hidden).count()) throw new Error('a hidden question reached an attendee');
    const fit = await fits(b);
    if (!fit.ok) throw new Error(`the Q&A scrolls sideways: ${fit.scroll} > ${fit.width}`);
    await b.screenshot({ path: `accept/out/townhall-qa-${size.name}.png` });
    for (const p of [b, d, c]) await control(p, 'Rời cuộc gọi').click();
  } },
];

await runGroup('townhall', setup, rows, { only: process.env.ONLY?.split(',') });
