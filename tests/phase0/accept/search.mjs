// Acceptance group "search" (docs/doi-chieu-teams.md 8.6: T-110…T-114) through the web app against BlueID dev, at both sizes.
//   PASSWORD=… node accept/search.mjs   (A and B share a chat and a team; C is in neither: sample members of acme.test)
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC } from './chat-lib.mjs';

const run = Date.now() % 100000;
const box = (page) => page.getByRole('banner').getByRole('searchbox', { name: 'Tìm tin nhắn, người, nhóm và tệp' })
  .or(page.locator('header input[type=search]')).first();
const results = (page) => page.getByRole('region', { name: 'Kết quả tìm kiếm' });
const commands = (page) => page.getByRole('region', { name: 'Lệnh' });
const search = async (page, query) => (await api(page, 'GET', `/api/v1/search?${query}`)).body.data;
async function type(page, text) {
  const input = box(page);
  // A page that is still loading may not listen yet: press again until the box has the focus.
  await until(async () => {
    await page.keyboard.press('Control+e');
    return input.evaluate((el) => el === document.activeElement);
  }, 'Ctrl+E focuses the search box');
  await input.fill(text);
  return input;
}

async function setup(size) {
  const [a, b, c] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc] = [await me(a), await me(b), await me(c)];
  const direct = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
  // Written with accents; looked for without them.
  const sent = (await api(b, 'POST', `/api/v1/chats/${direct}/messages`, { clientMessageId: crypto.randomUUID(), text: `Hóa đơn tháng ${run}` })).body.data;
  const team = (await api(a, 'POST', '/api/v1/teams', { name: `Tìm thử ${run} ${size.name}`, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
  const channel = team.channels[0];
  await api(b, 'POST', `/api/v1/teams/${team.id}/channels/${channel.id}/posts`, { clientMessageId: crypto.randomUUID(), subject: null, text: `Kế hoạch quý ${run}` });
  // A file in the channel, through the compose form.
  await b.goto(`${base}/teams?team=${team.id}&channel=${channel.id}`);
  const region = b.getByRole('region', { name: channel.name, exact: true });
  await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).click();
  const body = region.getByRole('textbox', { name: 'Viết nội dung bài' });
  await body.click();
  await body.pressSequentially(`Biên bản họp ${run}`);
  await region.locator('input[type=file]').first().setInputFiles({ name: `bien-ban-${run}.txt`, mimeType: 'text/plain', buffer: Buffer.from(`bien ban ${run}`) });
  await region.getByText(`bien-ban-${run}.txt`).first().waitFor();
  await region.getByRole('button', { name: 'Đăng', exact: true }).click();
  await until(async () => (await search(a, `q=${run}`))?.messages?.length >= 3, 'indexed', 30000);
  await a.goto(`${base}/files`);
  return { page: a, a, b, c, ma, mb, mc, direct, sent, team, channel };
}

const rows = [
  { id: 'T-110', title: 'Ô tìm chung Ctrl+E: tin, người, nhóm', shot: true, async check(x) {
    const { a, mb } = x;
    await type(a, `hoa don thang ${run}`);
    await results(a).getByRole('button', { name: new RegExp(`Hóa đơn tháng ${run}`) }).first().waitFor();
    await type(a, mb.displayName.toLowerCase());
    await results(a).getByRole('heading', { name: 'Người' }).waitFor();
    await type(a, `tim thu ${run}`);
    await results(a).getByRole('heading', { name: 'Nhóm và kênh' }).waitFor();
    await type(a, `${run}`);
    await results(a).getByRole('button', { name: 'Xem mọi kết quả' }).click();
    await a.waitForURL(/\/search\?q=/);
    const kinds = a.getByRole('tablist', { name: 'Loại kết quả' });
    await kinds.getByRole('tab', { name: /^Tin nhắn/ }).waitFor();
    await a.getByRole('tabpanel').getByText(new RegExp(`Kế hoạch quý ${run}`)).first().waitFor();
    await kinds.getByRole('tab', { name: /^Tệp/ }).click();
    await a.getByRole('tabpanel').getByText(`bien-ban-${run}.txt`).first().waitFor();
  } },
  { id: 'T-111', title: 'Bộ lọc: có tệp, người gửi, thời gian', async check(x) {
    const { a, mb } = x;
    await type(a, `${run}`);
    const filters = results(a).getByRole('group', { name: 'Bộ lọc' });
    await filters.getByRole('button', { name: 'Có tệp' }).click();
    await results(a).getByRole('button', { name: new RegExp(`Biên bản họp ${run}`) }).first().waitFor();
    if (await results(a).getByRole('button', { name: new RegExp(`Hóa đơn tháng ${run}`) }).count()) throw new Error('a message without a file under "has a file"');
    await filters.getByRole('button', { name: 'Tất cả' }).click();
    await filters.getByRole('combobox', { name: 'Thời gian' }).selectOption({ label: 'Tuần qua' });
    await results(a).getByRole('button', { name: new RegExp(`Hóa đơn tháng ${run}`) }).first().waitFor();
    // Messages from one person, with no words at all.
    await type(a, mb.displayName);
    await results(a).getByRole('button', { name: `Tin nhắn của ${mb.displayName}` }).first().click();
    await results(a).getByRole('button', { name: `Bỏ lọc theo ${mb.displayName}` }).waitFor();
    await results(a).getByRole('button', { name: new RegExp(`Hóa đơn tháng ${run}`) }).first().waitFor();
    const r = await search(a, `from=${mb.userId}&after=${encodeURIComponent(new Date(Date.now() - 86400000).toISOString())}`);
    if (!r.messages.every((m) => m.senderName === mb.displayName)) throw new Error('another sender under "from"');
    await a.keyboard.press('Escape');
  } },
  { id: 'T-112', title: 'Mở kết quả tới đúng tin', async check(x) {
    const { a } = x;
    await type(a, `hoa don thang ${run}`);
    await results(a).getByRole('button', { name: new RegExp(`Hóa đơn tháng ${run}`) }).first().click();
    await a.waitForURL(new RegExp(`/chat\\?c=${x.direct}`));
    await a.locator('.bc-chat-message').filter({ hasText: `Hóa đơn tháng ${run}` }).first().waitFor();
    if (!(await a.locator('.bc-chat-message').filter({ hasText: `Hóa đơn tháng ${run}` }).first().isVisible())) throw new Error('the message is not in view');
    await type(a, `ke hoach quy ${run}`);
    await results(a).getByRole('button', { name: new RegExp(`Kế hoạch quý ${run}`) }).first().click();
    await a.waitForURL(/\/teams\?team=.*&post=/);
    await a.getByText(`Kế hoạch quý ${run}`).first().waitFor();
  } },
  { id: 'T-113', title: 'Chỉ kết quả người tìm được xem', async check(x) {
    const { c } = x;
    await type(c, `hoa don thang ${run}`);
    await results(c).getByText('Không tìm thấy gì.').waitFor();
    const r = await search(c, `q=${run}`);
    if (r.messages.length || r.files.length || r.teams.length) throw new Error(`C finds ${JSON.stringify(r).slice(0, 200)}`);
    await c.keyboard.press('Escape');
  } },
  { id: 'T-114', title: 'Lệnh gõ tắt trong ô tìm', async check(x) {
    const { a, mb } = x;
    await type(a, '/');
    await commands(a).getByRole('button', { name: /\/goto/ }).waitFor();
    await type(a, '/busy');
    await commands(a).getByRole('button', { name: /\/busy/ }).click();
    await until(async () => (await api(a, 'GET', '/api/v1/presence/me')).body.data?.setStatus === 1, 'busy');
    await type(a, '/available');
    await commands(a).getByRole('button', { name: /\/available/ }).click();
    await api(a, 'PUT', '/api/v1/presence/status', { status: null });
    await type(a, `/goto tim thu ${run}`);
    await commands(a).getByRole('button', { name: new RegExp(`Tìm thử ${run}`) }).first().click();
    await a.waitForURL(new RegExp(`/teams\\?team=${x.team.id}`));
    await type(a, `/chat ${mb.displayName}`);
    await commands(a).getByRole('button', { name: new RegExp(mb.displayName) }).first().click();
    const quick = commands(a).getByRole('form', { name: `Tin nhanh cho ${mb.displayName}` });
    await quick.getByRole('textbox', { name: 'Nhập tin nhắn' }).fill(`tin nhanh ${run}`);
    await quick.getByRole('button', { name: 'Gửi', exact: true }).click();
    await quick.getByRole('status').getByText(`Đã gửi cho ${mb.displayName}`).waitFor();
    const messages = (await api(a, 'GET', `/api/v1/chats/${x.direct}/messages?beforeSequence=${Number.MAX_SAFE_INTEGER}`)).body.data.messages; // the newest
    if (!messages.some((m) => (m.text ?? m.bodyText ?? '').includes(`tin nhanh ${run}`))) throw new Error('the quick message is not in the chat');
    await a.keyboard.press('Escape');
  } },
  { id: 'T-cleanup', title: 'Dọn nhóm thử', async check(x) {
    await api(x.a, 'DELETE', `/api/v1/teams/${x.team.id}`);
  } },
];

await runGroup('search', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
