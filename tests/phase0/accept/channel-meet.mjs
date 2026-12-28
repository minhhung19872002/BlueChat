// Acceptance group "channel-meet" (docs/doi-chieu-teams.md: T-088, T-144, T-146) through the web app against BlueID dev and the
// host media node, at both sizes. A owns a team with B; A meets now in its channel and B joins from the post; a meeting is
// scheduled into the channel; a partner without an account answers an invitation from the link in the real mail.
// Mail goes to a Mailpit of BlueChat's own (MAILPIT, default http://127.0.0.1:54125; the API runs with BC_SMTP_HOST pointing at it).
//   PASSWORD=… node accept/channel-meet.mjs
import { runGroup, signIn, api, base, until, launch } from './lib.mjs';
import { loginA, loginB } from './chat-lib.mjs';

const mailpit = process.env.MAILPIT ?? 'http://127.0.0.1:54125';
const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const postsOf = async (page, x) => (await api(page, 'GET', `/api/v1/teams/${x.teamId}/channels/${x.channelId}/posts`)).body.data;
async function channel(page, x) {
  await page.goto(`${base}/teams?team=${x.teamId}&channel=${x.channelId}`);
  const region = page.getByRole('region', { name: 'Chung', exact: true });
  await region.getByRole('heading', { name: 'Chung', exact: true }).waitFor();
  return region;
}
const postWith = (region, text) => region.locator('article, .bc-post').filter({ hasText: text }).first();

async function setup(size) {
  const [a, b] = [await signIn(loginA, size), await signIn(loginB, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb] = [await me(a), await me(b)];
  const made = (await api(a, 'POST', '/api/v1/teams', { name: `Nhóm họp ${run} ${size.name}`, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
  const team = (await api(a, 'GET', `/api/v1/teams/${made.id}`)).body.data;
  const x = { page: a, a, b, ma, mb, size, teamId: made.id, channelId: (team.channels ?? []).find((c) => c.name === 'Chung')?.id,
    close: async () => {
      for (const p of [a, b]) { const leave = control(p, 'Rời cuộc gọi'); if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined); }
      await api(a, 'DELETE', `/api/v1/teams/${made.id}`).catch(() => undefined);
      for (const p of [a, b]) await p.context().close();
    } };
  if (!x.channelId) throw new Error(`no channel in ${JSON.stringify(team).slice(0, 200)}`);
  return x;
}

const rows = [
  { id: 'T-146', title: 'Họp ngay trong kênh: bài đăng, người khác tham gia từ bài, luồng là chat của cuộc họp', shot: true, async check(x) {
    const { a, b } = x;
    const title = `Họp nhanh ${run} ${x.size.name}`;
    const region = await channel(a, x);
    await region.getByRole('button', { name: 'Họp ngay' }).click();
    const form = region.getByRole('form', { name: 'Họp ngay' });
    await form.getByRole('textbox', { name: 'Tên cuộc họp' }).fill(title);
    await form.getByRole('button', { name: 'Bắt đầu họp' }).click();
    await a.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await callView(a).getByText('Bạn là người tổ chức').waitFor({ timeout: 30000 });
    // B reads the channel: the post says the meeting is on, with Join.
    const bRegion = await channel(b, x);
    const post = postWith(bRegion, title);
    await post.getByText('Cuộc họp đang diễn ra').waitFor({ timeout: 20000 });
    await post.getByRole('button', { name: 'Tham gia', exact: true }).click();
    await b.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await callView(a).getByText('2 người trong cuộc gọi').waitFor({ timeout: 30000 });
    // The meeting's chat is the post's thread.
    const words = `trong họp kênh ${run} ${x.size.name}`;
    await control(b, 'Trò chuyện').click();
    const box = callView(b).getByRole('textbox', { name: 'Viết tin nhắn' });
    await box.fill(words);
    // Sending opens once the chat knows it is the post's thread (BUG-120).
    await callView(b).locator('.bc-call-chat').getByRole('button', { name: 'Gửi', exact: true }).and(b.locator(':enabled')).waitFor();
    await box.press('Enter');
    await until(async () => JSON.stringify(await postsOf(a, x)).includes(title), 'the post is listed', 15000);
    const listed = (await postsOf(a, x)).find((p) => JSON.stringify(p).includes(title));
    // The meeting's chat is the post's thread: the reply is there, and in B's chat beside the call (BUG-120).
    await until(async () => JSON.stringify((await api(a, 'GET', `/api/v1/teams/${x.teamId}/channels/${x.channelId}/posts/${listed.postId}`)).body.data.replies).includes(words),
      "the chat is in the post's thread", 20000);
    await callView(b).locator('.bc-call-chat').getByText(words).waitFor();
    if (await callView(b).getByRole('alert').filter({ hasText: 'Chưa gửi được' }).count()) throw new Error('the chat says it could not send');
    for (const p of [b, a]) await control(p, 'Rời cuộc gọi').click();
    // The room closes once the media node has seen it empty for 30 s (docs/00 D34); the open channel hears of it (BUG-122).
    await post.getByText('Cuộc họp đã kết thúc').waitFor({ timeout: 120000 });
  } },
  { id: 'T-1030', title: 'Họp ngay từ phần trả lời của một bài: người đang mở kênh thấy nút Tham gia', async check(x) {
    const { a, b } = x;
    const words = `bàn tiếp bài này ${run} ${x.size.name}`;
    await api(a, 'POST', `/api/v1/teams/${x.teamId}/channels/${x.channelId}/posts`, { clientMessageId: crypto.randomUUID(), text: words });
    const region = await channel(a, x);
    const bRegion = await channel(b, x);
    await postWith(region, words).getByRole('button', { name: 'Trả lời', exact: true }).click();
    await postWith(region, words).getByRole('button', { name: 'Họp ngay' }).click();
    await a.getByRole('button', { name: 'Vào ngay' }).click();
    await callView(a).waitFor({ timeout: 30000 });
    // B has had the channel open all along (BUG-376).
    await postWith(bRegion, words).getByRole('button', { name: 'Tham gia', exact: true }).click({ timeout: 20000 });
    await b.getByRole('button', { name: 'Vào ngay' }).click();
    await callView(a).getByText('2 người trong cuộc gọi').waitFor({ timeout: 30000 });
    for (const p of [b, a]) await control(p, 'Rời cuộc gọi').click();
  } },
  { id: 'T-088', title: 'Họp kênh lên lịch: bài đăng trong kênh, chat của cuộc họp là luồng của bài', async check(x) {
    const { a, b, mb } = x;
    const title = `Họp kênh định kỳ ${run} ${x.size.name}`;
    const start = new Date(Date.now() + 2 * 3600000);
    const created = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: start.toISOString(), endAt: new Date(start.getTime() + 1800000).toISOString(),
      timeZone: 'Asia/Ho_Chi_Minh', invitees: [], teamId: x.teamId, channelId: x.channelId })).body.data;
    const bRegion = await channel(b, x);
    await postWith(bRegion, title).waitFor({ timeout: 20000 });
    // Its chat is the post's thread: B (a team member) reads it.
    const listed = (await postsOf(b, x)).find((p) => JSON.stringify(p).includes(title));
    if (!listed || listed.postId !== created.meeting.conversationId && !JSON.stringify(listed).includes(created.meeting.conversationId)) {
      throw new Error(`the meeting chat is not the post: ${JSON.stringify(listed).slice(0, 300)} vs ${created.meeting.conversationId}`);
    }
    await api(a, 'POST', `/api/v1/meetings/${created.meeting.id}/cancel`);
    void mb;
  } },
  { id: 'T-144', title: 'Trả lời lời mời từ liên kết trong thư, không cần tài khoản', async check(x) {
    const { a } = x;
    const email = `doi.tac.${run}.${x.size.name}@example.test`;
    const title = `Họp với đối tác ${run} ${x.size.name}`;
    const start = new Date(Date.now() + 26 * 3600000);
    const created = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: start.toISOString(), endAt: new Date(start.getTime() + 1800000).toISOString(),
      timeZone: 'Asia/Ho_Chi_Minh', invitees: [{ email, required: true }] })).body.data;
    // The real mail, through SMTP.
    const message = await until(async () => {
      const found = await (await fetch(`${mailpit}/api/v1/search?query=${encodeURIComponent(`to:"${email}"`)}`)).json();
      return found.messages?.[0];
    }, 'the invitation mail arrives', 60000);
    const mail = await (await fetch(`${mailpit}/api/v1/message/${message.ID}`)).json();
    const links = [...String(mail.HTML).matchAll(/href="([^"]*\/invite\/respond\?[^"]*)"/g)].map((m) => m[1].replaceAll('&amp;', '&'));
    const accept = links.find((l) => l.includes('r=accepted'));
    if (!accept || !links.some((l) => l.includes('r=declined')) || !links.some((l) => l.includes('r=tentative'))) throw new Error(`links: ${links.join(' ')}`);
    // A partner: no account, a browser that never signed in.
    const context = await (await launch()).newContext({ viewport: { width: x.size.width, height: x.size.height }, deviceScaleFactor: 1,
      isMobile: x.size.width < 600, hasTouch: x.size.width < 600, locale: 'vi-VN' });
    try {
      const partner = await context.newPage();
      const url = new URL(accept);
      await partner.goto(`${base}${url.pathname}${url.search}`);
      await partner.getByRole('heading', { name: title }).waitFor();
      // Opening the link (as a mail scanner does) changes nothing.
      const before = (await api(a, 'GET', `/api/v1/meetings/${created.meeting.id}`)).body.data.invitees.find((i) => i.email === email);
      if (before.response !== 'None' && before.response !== 0) throw new Error(`answered by opening: ${before.response}`);
      // The page speaks the organisation's default language (tenant default_locale; acme's is en).
      await partner.getByRole('button', { name: /^(Chấp nhận lời mời|Accept the invitation)$/ }).click();
      await partner.getByText(/^(Bạn đã chấp nhận|You accepted)/).waitFor();
      const after = (await api(a, 'GET', `/api/v1/meetings/${created.meeting.id}`)).body.data.invitees.find((i) => i.email === email);
      if (after.response !== 'Accepted' && after.response !== 1) throw new Error(`not accepted: ${after.response}`);
      const width = await partner.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      if (width > 0) throw new Error(`the answer page scrolls sideways by ${width}px`);
      // A changed link does not work.
      await partner.goto(`${base}${url.pathname}${url.search.replace(/t=([^&]{8})/, 't=AAAAAAAA')}`);
      await partner.getByRole('heading', { name: /^(Liên kết này không dùng được|This link does not work)$/ }).waitFor();
      await partner.screenshot({ path: `accept/out/channel-meet-T-144-${x.size.name}.png` });
    } finally {
      await context.close();
      await api(a, 'POST', `/api/v1/meetings/${created.meeting.id}/cancel`);
    }
  } },
];

await runGroup('channel-meet', setup, rows, { only: process.env.ONLY?.split(',') });
