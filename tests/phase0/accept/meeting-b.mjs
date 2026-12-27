// Acceptance group "meeting-b" (docs/doi-chieu-teams.md 9.3: T-159…T-167) through the web app against BlueID dev and the host
// media node, at both sizes, with fake camera and microphone (a tone: it "talks"). A organises a meeting going on now; B, C, D
// and E are invited and come straight in as attendees; B is made a presenter to share a screen.
//   PASSWORD=… node accept/meeting-b.mjs
process.env.FAKE_VOICE = '1'; // a steady tone: the muted microphone "hears speech" (T-167)
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC, loginD, pressControl } from './chat-lib.mjs';

const loginE = 'admin@acme.test';
const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const people = (page) => page.getByRole('complementary', { name: 'Người tham gia' });
const tiles = (page) => callView(page).locator('.bc-call-grid figure');
const tile = (page, name) => tiles(page).filter({ has: page.locator('figcaption', { hasText: name }) }).first();
const firstTileIs = (page, name, what) => until(async () => (await tiles(page).first().locator('figcaption').innerText()).includes(name), what, 20000);

async function join(page, x) {
  await page.goto(`${base}/meet/${x.code}`);
  await page.getByRole('region', { name: x.title }).getByRole('button', { name: 'Tham gia', exact: true }).click();
  await page.getByRole('region', { name: `Tham gia ${x.title}` }).getByRole('button', { name: 'Vào ngay' }).click();
  await callView(page).getByText(/^Bạn là /).waitFor({ timeout: 30000 });
}
async function openPeople(page) {
  if (!(await people(page).isVisible().catch(() => false))) await control(page, 'Người tham gia').click();
  await people(page).waitFor();
}
async function closePeople(page) {
  if (await people(page).isVisible().catch(() => false)) await control(page, 'Người tham gia').click();
}
const personRow = (page, name) => people(page).getByRole('listitem').filter({ hasText: name }).first();
async function viewMenu(page) {
  const menu = callView(page).getByRole('group', { name: 'Bố cục', exact: true });
  if (!(await menu.isVisible().catch(() => false))) await control(page, 'Bố cục').click();
  return menu;
}
async function closeViewMenu(page) {
  if (await callView(page).getByRole('group', { name: 'Bố cục', exact: true }).isVisible().catch(() => false)) await control(page, 'Bố cục').click();
}

async function setup(size) {
  const pages = [];
  for (const login of [loginA, loginB, loginC, loginD, loginE]) pages.push(await signIn(login, size));
  const [a, b, c, d, e] = pages;
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc, md, me_] = [await me(a), await me(b), await me(c), await me(d), await me(e)];
  const title = `Họp bố cục ${run} ${size.name}`;
  const created = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: new Date(Date.now() - 5 * 60000).toISOString(),
    endAt: new Date(Date.now() + 55 * 60000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh',
    invitees: [mb, mc, md, me_].map((m) => ({ userId: m.userId, required: true })) })).body.data;
  const meeting = created.meeting;
  const options = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/options`)).body.data;
  await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, lobbyBypass: 'Invited', presenters: 'Organizers' });
  const x = { page: a, size, a, b, c, d, e, ma, mb, mc, md, me: me_, title, meeting, code: meeting.joinCode,
    close: async () => {
      for (const p of pages) { const leave = control(p, 'Rời cuộc gọi'); if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined); }
      await api(a, 'POST', `/api/v1/meetings/${meeting.id}/cancel`);
      for (const p of pages) await p.context().close();
    } };
  for (const p of pages) await join(p, x);
  await callView(a).getByText('5 người trong cuộc gọi').waitFor({ timeout: 30000 });
  // B presents (shares a screen in T-159 and T-160).
  await openPeople(a);
  await personRow(a, mb.displayName).getByRole('button', { name: 'Cho trình bày' }).click();
  await callView(b).getByText('Bạn là người trình bày').waitFor({ timeout: 30000 });
  await closePeople(a);
  return x;
}
async function share(x) {
  await until(() => control(x.b, 'Chia sẻ màn hình').isEnabled(), 'B may share', 15000);
  await control(x.b, 'Chia sẻ màn hình').click();
  await callView(x.a).getByText(`Màn hình của ${x.mb.displayName}`).first().waitFor({ timeout: 20000 });
}
async function stopSharing(x) {
  await x.b.locator('.bc-call-presenting-bar').getByRole('button', { name: 'Dừng chia sẻ', exact: true }).click();
  await control(x.b, 'Chia sẻ màn hình').waitFor();
}

const rows = [
  { id: 'T-166', title: 'Chỉ báo chất lượng mạng', async check(x) {
    await callView(x.a).getByRole('status', { name: 'Kết nối: tốt' }).waitFor({ timeout: 20000 });
  } },
  { id: 'T-159', title: 'Lưới nhiều trang: màn hình chia sẻ chiếm một khe, trang trước/sau', shot: true, async check(x) {
    const { a } = x;
    await until(async () => (await tiles(a).count()) === 4, 'four tiles on one page', 20000);
    await share(x);
    const pager = callView(a).getByRole('navigation', { name: 'Trang' });
    await pager.getByText('1 / 2').waitFor({ timeout: 15000 });
    await until(async () => (await tiles(a).count()) === 3, 'three tiles beside the screen', 15000);
    await pager.getByRole('button', { name: 'Trang sau' }).click();
    await pager.getByText('2 / 2').waitFor();
    await until(async () => (await tiles(a).count()) === 1, 'the fourth person on page two', 15000);
    await until(() => tiles(a).first().locator('video').evaluate((v) => v.videoWidth > 0), 'page two shows video', 20000);
    await pager.getByRole('button', { name: 'Trang trước' }).click();
    await pager.getByText('1 / 2').waitFor();
    await stopSharing(x);
    await pager.waitFor({ state: 'detached', timeout: 15000 });
  } },
  { id: 'T-161', title: 'Ghim cho riêng mình', async check(x) {
    const { a, b, me } = x;
    await tile(a, me.displayName).getByRole('button', { name: `Ghim ${me.displayName} cho riêng tôi` }).click();
    await firstTileIs(a, me.displayName, 'the pinned person first');
    await tile(a, me.displayName).getByRole('button', { name: `Bỏ ghim ${me.displayName}` }).waitFor();
    // Only on A's screen.
    if (await tile(b, me.displayName).getByRole('button', { name: `Bỏ ghim ${me.displayName}` }).count()) throw new Error('pinned on B too');
    await tile(a, me.displayName).getByRole('button', { name: `Bỏ ghim ${me.displayName}` }).click();
  } },
  { id: 'T-1025', title: 'Ghim video của chính mình', async check(x) {
    const { a, b, ma, size } = x;
    const corner = callView(a).locator('.bc-call-self');
    await corner.hover();
    await corner.getByRole('button', { name: 'Ghim video của tôi cho riêng tôi' }).click();
    await firstTileIs(a, 'Bạn', 'my own video first');
    await corner.waitFor({ state: 'detached' });
    await until(() => tiles(a).first().locator('video').evaluate((v) => v.videoWidth > 0), 'my tile shows my video', 15000);
    await a.screenshot({ path: `accept/out/pin-me-${size.name}.png` });
    // On nobody else's screen.
    if ((await tiles(b).first().locator('figcaption').innerText()).includes('Bạn')) throw new Error('pinned on B too');
    await tiles(a).first().hover();
    await tiles(a).first().getByRole('button', { name: 'Bỏ ghim video của tôi' }).click();
    await corner.waitFor();
    void ma;
  } },
  { id: 'T-162', title: 'Nổi bật cho mọi người', async check(x) {
    const { a, b, c, d, md } = x;
    await tile(a, md.displayName).getByRole('button', { name: `Làm nổi bật ${md.displayName} cho mọi người` }).click();
    await firstTileIs(b, md.displayName, 'the spotlight first for B');
    await tiles(b).first().getByLabel('Đang được làm nổi bật').waitFor();
    // An attendee has no spotlight button (B presents).
    if (await tile(c, md.displayName).getByRole('button', { name: /Làm nổi bật|Thôi làm nổi bật/ }).count()) throw new Error('an attendee may spotlight');
    await tile(a, md.displayName).getByRole('button', { name: `Thôi làm nổi bật ${md.displayName}` }).click();
    await until(async () => !(await tiles(b).first().getByLabel('Đang được làm nổi bật').count()), 'the spotlight ends', 15000);
    void d;
  } },
  { id: 'T-1024', title: 'Nổi bật nhiều người, dừng tất cả', async check(x) {
    const { a, b, ma, mb, mc, md, size } = x;
    const lit = (page, m) => tile(page, m.displayName).getByLabel('Đang được làm nổi bật');
    await tile(a, md.displayName).getByRole('button', { name: `Làm nổi bật ${md.displayName} cho mọi người` }).click();
    await lit(a, md).waitFor();
    await tile(a, mc.displayName).getByRole('button', { name: `Làm nổi bật ${mc.displayName} cho mọi người` }).click();
    await lit(b, md).waitFor();
    await lit(b, mc).waitFor();
    // B sees both large beside each other.
    await (await viewMenu(b)).getByRole('button', { name: 'Người nói' }).click();
    await closeViewMenu(b);
    const big = callView(b).locator('.bc-call-big');
    await until(async () => (await big.count()) === 2, 'two large tiles', 15000);
    await until(async () => (await big.locator('video').evaluateAll((all) => all.length === 2 && all.every((v) => v.videoWidth > 0))), 'both show video', 20000);
    const boxes = [await big.nth(0).boundingBox(), await big.nth(1).boundingBox()];
    if (Math.abs(boxes[0].width - boxes[1].width) > 2 || Math.abs(boxes[0].height - boxes[1].height) > 2) throw new Error('the large tiles differ in size');
    await b.screenshot({ path: `accept/out/spotlights-two-${size.name}.png` });
    // From the people list: B, then A's own video, whom B sees large as well.
    await openPeople(a);
    await personRow(a, mb.displayName).getByRole('button', { name: `Làm nổi bật ${mb.displayName} cho mọi người` }).click();
    await personRow(a, ma.displayName).getByRole('button', { name: `Làm nổi bật ${ma.displayName} cho mọi người` }).click();
    await until(async () => (await big.count()) === 3, 'three large tiles', 15000);
    await b.screenshot({ path: `accept/out/spotlights-three-${size.name}.png` });
    await a.screenshot({ path: `accept/out/spotlights-people-${size.name}.png` });
    // B leaves the spotlight alone; the others stay in it.
    await callView(b).getByRole('button', { name: 'Thôi làm nổi bật', exact: true }).click();
    await people(a).getByRole('button', { name: 'Dừng mọi nổi bật (3)' }).click();
    await until(async () => (await big.count()) === 1, 'one large tile again', 15000);
    await people(a).getByRole('button', { name: /Dừng mọi nổi bật/ }).waitFor({ state: 'detached' });
    await closePeople(a);
    await (await viewMenu(b)).getByRole('button', { name: 'Lưới' }).click();
    await closeViewMenu(b);
  } },
  { id: 'T-160', title: 'Bố cục Người nói và Nội dung', async check(x) {
    const { a, mc } = x;
    let menu = await viewMenu(a);
    await menu.getByRole('button', { name: 'Người nói' }).click();
    await callView(a).locator('.bc-call-grid[data-layout="speaker"] .bc-call-big').waitFor();
    if ((await callView(a).locator('.bc-call-big').count()) !== 1) throw new Error('not one large tile');
    // The pin is the large one.
    await closeViewMenu(a);
    await tile(a, mc.displayName).getByRole('button', { name: `Ghim ${mc.displayName} cho riêng tôi` }).click();
    await until(async () => (await callView(a).locator('.bc-call-big figcaption').innerText()).includes(mc.displayName), 'the pin is large', 15000);
    await tile(a, mc.displayName).getByRole('button', { name: `Bỏ ghim ${mc.displayName}` }).click();
    await share(x);
    menu = await viewMenu(a);
    await menu.getByRole('button', { name: 'Nội dung', exact: true }).click();
    await callView(a).locator('.bc-call-grid[data-layout="content"]').waitFor();
    await until(async () => (await tiles(a).count()) <= 3, 'at most three people beside the content', 15000);
    await menu.getByRole('button', { name: 'Lưới' }).click();
    await closeViewMenu(a);
    await stopSharing(x);
  } },
  { id: 'T-163', title: 'Ẩn video của mình, ẩn người tắt camera', async check(x) {
    const { a, d, md } = x;
    await callView(a).locator('.bc-call-self').waitFor();
    const menu = await viewMenu(a);
    await menu.getByLabel('Ẩn video của tôi').check();
    await callView(a).locator('.bc-call-self').waitFor({ state: 'detached' });
    await control(d, 'Tắt camera').click();
    await menu.getByLabel('Ẩn người tắt camera').check();
    await tile(a, md.displayName).waitFor({ state: 'detached', timeout: 15000 });
    await menu.getByLabel('Ẩn người tắt camera').uncheck();
    await tile(a, md.displayName).waitFor({ timeout: 15000 });
    await menu.getByLabel('Ẩn video của tôi').uncheck();
    await callView(a).locator('.bc-call-self').waitFor();
    await closeViewMenu(a);
    await control(d, 'Bật camera').click();
  } },
  { id: 'T-167', title: 'Nhắc "mic đang tắt" khi đang nói', async check(x) {
    const { c } = x;
    await control(c, 'Tắt micro').click();
    await callView(c).getByText('Micro của bạn đang tắt. Bật micro để mọi người nghe (Ctrl+Shift+M).').waitFor({ timeout: 15000 });
    await control(c, 'Bật micro').click();
    await callView(c).getByText('Micro của bạn đang tắt. Bật micro để mọi người nghe (Ctrl+Shift+M).').waitFor({ state: 'detached', timeout: 15000 });
  } },
  { id: 'T-164', title: 'Tắt mic tất cả, khoá mic/camera một người và theo tuỳ chọn', async check(x) {
    const { a, c, d, md, meeting } = x;
    await openPeople(a);
    await people(a).getByRole('button', { name: 'Tắt micro của tất cả' }).click();
    await callView(c).getByText('Một người trong cuộc họp đã tắt micro của bạn. Bật micro để nói.').waitFor({ timeout: 15000 });
    await control(c, 'Bật micro').click();
    await control(c, 'Tắt micro').waitFor();
    // One attendee's camera.
    await personRow(a, md.displayName).getByRole('button', { name: `Khoá camera của ${md.displayName}` }).click();
    await control(d, 'Camera của bạn bị tắt trong cuộc họp này').waitFor({ timeout: 15000 });
    await personRow(a, md.displayName).getByRole('button', { name: `Cho ${md.displayName} bật camera` }).click();
    await control(d, 'Camera của bạn bị tắt trong cuộc họp này').waitFor({ state: 'detached', timeout: 15000 });
    await closePeople(a);
    // The option: attendees' microphones off, also for those in the room now.
    const options = (await api(a, 'GET', `/api/v1/meetings/${meeting.id}/options`)).body.data;
    await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, attendeeMic: false });
    await control(d, 'Micro của bạn bị tắt trong cuộc họp này').waitFor({ timeout: 15000 });
    await api(a, 'PUT', `/api/v1/meetings/${meeting.id}/options`, { ...options, attendeeMic: true });
    await control(d, 'Micro của bạn bị tắt trong cuộc họp này').waitFor({ state: 'detached', timeout: 15000 });
  } },
  { id: 'T-165', title: 'Đưa người ra; kết thúc cuộc họp cho mọi người', async check(x) {
    const { a, b, e, me } = x;
    await openPeople(a);
    await personRow(a, me.displayName).getByRole('button', { name: `Đưa ${me.displayName} ra khỏi cuộc họp` }).click();
    await e.getByText('Bạn đã bị đưa ra khỏi cuộc họp.').waitFor({ timeout: 20000 });
    await callView(a).getByText('4 người trong cuộc gọi').waitFor({ timeout: 20000 });
    // Not back into that call.
    await e.goto(`${base}/meet/${x.code}`);
    await e.getByRole('region', { name: x.title }).getByRole('button', { name: 'Tham gia', exact: true }).click();
    await e.getByRole('region', { name: `Tham gia ${x.title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await e.getByText('Bạn không được cho vào cuộc họp.').waitFor({ timeout: 20000 });
    await closePeople(a);
    a.once('dialog', (dialog) => dialog.accept());
    await pressControl(a, 'Kết thúc cuộc họp cho mọi người');
    await callView(b).waitFor({ state: 'detached', timeout: 20000 });
    await callView(a).waitFor({ state: 'detached', timeout: 20000 });
  } },
];

await runGroup('meeting-b', setup, rows, { only: process.env.ONLY?.split(',') });
