// Acceptance group "meeting-link" (T-1000, docs/00 D154) through the web app against BlueID dev and the host media node, at both
// sizes: the link of a meeting going on opens it without a passcode, for a colleague who was not invited and for a guest without an
// account, both through the lobby; after the organiser renews it on screen the old link says so and the new one works.
//   PASSWORD=… node accept/meeting-link.mjs
import { readFileSync } from 'node:fs';
import { runGroup, signIn, api, base, until, launch, fits, outDir } from './lib.mjs';
import { loginA, loginC } from './chat-lib.mjs';

const vi = JSON.parse(readFileSync(new URL('../../../web/src/i18n/locales/vi.json', import.meta.url), 'utf8')).meeting;
const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: /^(Cuộc gọi|Call)$/ });

async function guestPage(size) {
  const context = await (await launch()).newContext({ viewport: { width: size.width, height: size.height }, deviceScaleFactor: 1,
    hasTouch: size.width < 600, isMobile: size.width < 600, permissions: ['microphone', 'camera'] });
  return context.newPage();
}
/** Only a new page: going to the same address with another fragment does not load it again. */
async function open(page, link) {
  await page.goto('about:blank');
  await page.goto(link);
}
async function guestAsks(page, link, name) {
  await open(page, link);
  const form = page.getByRole('main', { name: 'Join the meeting' });
  await form.getByLabel('Your name').fill(name);
  if (await form.getByLabel('Passcode').count() > 0) throw new Error('the link still asks a guest for the passcode');
  if (page.url().includes('#k=')) throw new Error('the secret stays in the address bar');
  await fits(page);
  await form.getByRole('button', { name: 'Continue' }).click();
  await page.getByRole('button', { name: 'Join now' }).click();
}
async function letIn(a, name) {
  await a.getByRole('button', { name: `Cho ${name} vào`, exact: true }).click({ timeout: 30000 });
}

async function setup(size) {
  const [a, c] = [await signIn(loginA, size), await signIn(loginC, size)];
  const mc = (await api(c, 'GET', '/api/v1/me')).body.data;
  const title = `Họp qua liên kết ${run} ${size.name}`;
  const created = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: new Date(Date.now() - 5 * 60000).toISOString(),
    endAt: new Date(Date.now() + 55 * 60000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh', invitees: [] })).body.data;
  const id = created.meeting.id;
  const options = (await api(a, 'GET', `/api/v1/meetings/${id}/options`)).body.data;
  await api(a, 'PUT', `/api/v1/meetings/${id}/options`, { ...options, lobbyBypass: 'Invited' });
  const [guest, late] = [await guestPage(size), await guestPage(size)];
  return { page: a, a, c, guest, late, mc, title, id, code: created.meeting.joinCode, link: created.link, size, close: async () => {
    await api(a, 'POST', `/api/v1/meetings/${id}/cancel`);
    for (const p of [a, c, guest, late]) await p.context().close();
  } };
}

const rows = [
  { id: 'T-1000', title: 'Liên kết họp: đồng nghiệp không được mời và khách vào không cần mật mã, qua phòng chờ; đổi mới thì liên kết cũ hết dùng', shot: true, async check(x) {
    const { a, c, guest, late, mc, title, size } = x;
    await a.goto(`${base}/meet/${x.code}`);
    await a.getByRole('region', { name: title }).getByRole('button', { name: vi.join, exact: true }).click();
    await a.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await callView(a).getByText(/^Bạn là /).waitFor({ timeout: 30000 });

    // A colleague who was not invited.
    await open(c, x.link);
    const region = c.getByRole('region', { name: title });
    await region.getByRole('button', { name: vi.join, exact: true }).waitFor();
    if (await region.getByLabel(vi.passcode).count() > 0) throw new Error('the link still asks a colleague for the passcode');
    await fits(c);
    await region.getByRole('button', { name: vi.join, exact: true }).click();
    await c.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await letIn(a, mc.displayName);
    await callView(c).getByText(/^Bạn là /).waitFor({ timeout: 30000 });

    // Someone without an account.
    const name = `Khách ${run}`;
    await guestAsks(guest, x.link, name);
    await letIn(a, name);
    await callView(guest).waitFor({ timeout: 30000 });
    await callView(a).getByText('3 người trong cuộc gọi').waitFor({ timeout: 20000 });

    // Renewed from the calendar, by the organiser (a second page: the first is in the call).
    const calendar = await a.context().newPage();
    await calendar.goto(`${base}/calendar`);
    const item = calendar.locator('.bc-calendar-meetings li').filter({ hasText: title }).first();
    await item.waitFor();
    const button = item.getByRole('button', { name: vi.joinInfo, exact: true });
    if (!(await button.isVisible())) await item.getByRole('button', { name: 'Tuỳ chọn khác', expanded: false }).click();
    await button.click();
    const dialog = calendar.getByRole('dialog', { name: vi.joinInfo });
    await dialog.getByRole('button', { name: vi.renew, exact: true }).click();
    await dialog.getByRole('button', { name: vi.renewNow, exact: true }).click();
    await dialog.getByText(vi.renewed).waitFor();
    await fits(calendar);
    await calendar.screenshot({ path: `${outDir}meeting-link-renewed-${size.name}.png` });
    await calendar.close();
    const renewed = (await api(a, 'GET', `/api/v1/meetings/${x.id}/join-info`)).body.data;
    if (renewed.link === x.link || !renewed.link.includes('#k=')) throw new Error('the link did not change');

    // Those in stay in; the old link tells the colleague and lets no guest in; the new one does.
    await callView(guest).waitFor();
    const again = await c.context().newPage();
    await again.goto(x.link);
    await again.getByText(vi.linkEndedAsk).waitFor();
    await again.close();
    await guestAsks(late, x.link, 'Khách cũ');
    await late.getByRole('alert').first().waitFor({ timeout: 15000 });
    await guestAsks(late, renewed.link, 'Khách mới');
    await letIn(a, 'Khách mới');
    await callView(late).waitFor({ timeout: 30000 });
    await until(async () => await callView(a).getByText('4 người trong cuộc gọi').count() > 0, 'four people in the call', 20000);
  } },
];

await runGroup('meeting-link', setup, rows);
