// Acceptance group "webhooks" (docs/doi-chieu-teams.md: T-210, T-211) through the web app against BlueID dev, at both sizes.
// T-210: A makes an incoming webhook in a group chat with B from the chat's menu, copies its URL once, an "app" (this script)
// posts text and an Adaptive Card to it, B sees them as A's "qua <name>"; turned off it refuses, deleted it is gone.
// T-211: A (team owner) adds an outgoing webhook in the team's management panel (its key shown once), B (member) sees it without
// the form; a post @mentioning it in a standard channel queues a call. The host dev API refuses internal callback addresses, so
// the signed call and the posted answer are covered by OutgoingWebhookTests; here the address is a public HTTPS one.
//   PASSWORD=… node accept/webhooks.mjs
import { execFileSync } from 'node:child_process';
import { runGroup, signIn, api, base, until, fits } from './lib.mjs';
import { loginA, loginB, loginC, openChat, chatOptions } from './chat-lib.mjs';

const run = Date.now() % 100000;
const teamList = (page) => page.getByRole('complementary', { name: 'Nhóm và kênh' });
const messagesOf = async (page, id) => (await api(page, 'GET', `/api/v1/chats/${id}/messages`)).body?.data?.messages ?? [];
const hookPost = (url, body) => fetch(url, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });

async function setup(size) {
  const [a, b] = [await signIn(loginA, size), await signIn(loginB, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb] = [await me(a), await me(b)];
  const chatTitle = `Webhook ${run} ${size.name}`;
  // A group chat needs two others: C is the third person, signed in only to be found.
  const c = await signIn(loginC, size);
  const mc = await me(c);
  await c.context().close();
  const chat = (await api(a, 'POST', '/api/v1/chats/group', { title: chatTitle, participantIds: [mb.userId, mc.userId] })).body.data.id;
  const team = `Webhook đi ${run} ${size.name}`;
  const made = (await api(a, 'POST', '/api/v1/teams', { name: team, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
  return { page: a, a, b, ma, mb, size, chat, chatTitle, team, teamId: made.id,
    close: async () => {
      await api(a, 'DELETE', `/api/v1/teams/${made.id}`).catch(() => undefined);
      for (const p of [a, b]) await p.context().close();
    } };
}

const rows = [
  { id: 'T-210', title: 'Webhook đến: tạo từ menu chat, URL hiện một lần, đăng văn bản và thẻ "qua <tên>", tắt thì từ chối, xoá', shot: true, async check(x) {
    const { a, b, size, chat, chatTitle } = x;
    const name = `Báo cáo ${run}`;
    await a.goto(`${base}/chat`);
    await chatOptions(a, size, chatTitle);
    await a.getByRole('menuitem', { name: 'Webhook…' }).click();
    const dialog = a.getByRole('dialog', { name: 'Webhook' });
    await dialog.getByText('Bạn chưa có webhook nào ở đây.').waitFor();
    // Drawn as a dialog over the chat, even when the calendar was never opened (BUG-130).
    if (await dialog.evaluate((el) => getComputedStyle(el).position) !== 'fixed') throw new Error('the webhook dialog is not drawn as a dialog');
    await dialog.getByRole('textbox', { name: 'Tên webhook' }).fill(name);
    await dialog.getByRole('button', { name: 'Tạo webhook', exact: true }).click();
    const urlBox = dialog.getByRole('textbox', { name: 'URL của webhook' });
    await urlBox.waitFor();
    const url = await urlBox.inputValue();
    if (!/\/api\/v1\/hooks\/[0-9a-f]{32}\/\S+$/.test(url)) throw new Error(`unexpected webhook URL ${url}`);
    await dialog.getByText(/URL chỉ hiện một lần/).waitFor();
    const row = dialog.getByRole('listitem').filter({ hasText: name });
    await row.getByText('đang bật').waitFor();
    await fits(a);
    // The list does not show the URL again: only the one just made, in its own box.
    if ((await dialog.innerText()).split(url).length > 1) throw new Error('the URL shows as text besides its box');

    // An app posts text, then one Adaptive Card; B sees both as A's, "qua <name>" (D48: an incoming webhook's message is its owner's).
    const text = `Bản dựng ${run} xong`;
    const sent = await hookPost(url, { text });
    if (sent.status !== 200 && sent.status !== 202 && sent.status !== 201) throw new Error(`text post gave ${sent.status}`);
    const cardText = `Doanh số ${run}: 42`;
    const card = await hookPost(url, { type: 'message', attachments: [{ contentType: 'application/vnd.microsoft.card.adaptive',
      content: { type: 'AdaptiveCard', version: '1.5', body: [{ type: 'TextBlock', text: cardText }] } }] });
    if (card.status >= 300) throw new Error(`card post gave ${card.status}`);
    await b.goto(`${base}/chat`);
    await openChat(b, size, chatTitle);
    for (const shown of [text, cardText]) {
      const message = b.locator('.bc-chat-message').filter({ hasText: shown }).last();
      await message.waitFor({ timeout: 20000 });
      await message.getByText(`qua ${name}`).waitFor();
    }
    await fits(b);
    const stored = await messagesOf(b, chat);
    const mine = stored.filter((m) => m.via === name);
    if (mine.length < 2 || mine.some((m) => m.senderId !== x.ma.userId)) throw new Error('webhook messages are not A\'s, via the webhook');
    // Too large a body is refused.
    const big = await hookPost(url, { text: 'x'.repeat(30 * 1024) });
    if (big.status !== 413) throw new Error(`a 30 KB body gave ${big.status}`);

    // Last used shows; turned off, the URL refuses; on again it posts.
    await dialog.getByRole('button', { name: 'Đóng' }).click().catch(() => undefined);
    await a.goto(`${base}/chat`);
    await chatOptions(a, size, chatTitle);
    await a.getByRole('menuitem', { name: 'Webhook…' }).click();
    const again = a.getByRole('dialog', { name: 'Webhook' });
    const row2 = again.getByRole('listitem').filter({ hasText: name });
    await row2.getByText(/dùng lần cuối/).waitFor();
    if (await again.getByRole('textbox', { name: 'URL của webhook' }).count()) throw new Error('the URL shows a second time');
    await row2.getByRole('button', { name: 'Tắt', exact: true }).click();
    await row2.getByText('đang tắt').waitFor();
    const off = await hookPost(url, { text: 'tắt rồi' });
    if (off.status < 400) throw new Error(`a turned-off webhook took a post (${off.status})`);
    await row2.getByRole('button', { name: 'Bật', exact: true }).click();
    await row2.getByText('đang bật').waitFor();
    // Deleted after a confirmation: the URL is gone for good.
    a.once('dialog', (d) => d.accept());
    await row2.getByRole('button', { name: 'Xoá', exact: true }).click();
    await again.getByText('Bạn chưa có webhook nào ở đây.').waitFor();
    const gone = await hookPost(url, { text: 'xoá rồi' });
    if (gone.status < 400) throw new Error(`a deleted webhook took a post (${gone.status})`);
    await fits(a);
  } },
  { id: 'T-211', title: 'Webhook đi: chủ nhóm thêm trong Quản lý nhóm, khoá hiện một lần, thành viên thấy, @tên trong kênh chuẩn gọi dịch vụ, gỡ', shot: true, async check(x) {
    const { a, b, team, teamId } = x;
    const name = `Bot${run}`;
    const manage = async (page) => {
      await page.goto(`${base}/teams`);
      await teamList(page).getByRole('button', { name: `Quản lý ${team}`, exact: true }).click();
      const panel = page.getByRole('region', { name: `Quản lý ${team}`, exact: true });
      await panel.waitFor();
      const section = panel.getByRole('region', { name: 'Webhook đi' });
      await section.scrollIntoViewIfNeeded();
      return section;
    };
    const section = await manage(a);
    await section.getByText('Nhóm chưa có webhook đi.').waitFor();
    // Only HTTPS addresses: the add button waits for one.
    await section.getByRole('textbox', { name: 'Tên (để @nhắc)' }).fill(name);
    await section.getByRole('textbox', { name: 'Mô tả' }).fill('Trả lời câu hỏi về bản dựng');
    await section.getByRole('textbox', { name: 'Địa chỉ dịch vụ (HTTPS)' }).fill('http://example.com/hook');
    if (await section.getByRole('button', { name: 'Thêm webhook đi' }).isEnabled()) throw new Error('a plain HTTP address can be added');
    await section.getByRole('textbox', { name: 'Địa chỉ dịch vụ (HTTPS)' }).fill('https://example.com/hook');
    await section.getByRole('button', { name: 'Thêm webhook đi' }).click();
    const keyBox = section.getByRole('textbox', { name: 'Khoá' });
    await keyBox.waitFor();
    const key = await keyBox.inputValue();
    if (Buffer.from(key, 'base64').length !== 32) throw new Error('the key is not 32 bytes in Base64');
    await section.getByText(new RegExp(`Khoá của ${name}: sao chép ngay`)).waitFor();
    await section.getByRole('listitem').filter({ hasText: `@${name}` }).waitFor();
    await fits(a);

    // B, a member, sees what can be @mentioned, but neither the form nor the key.
    const seen = await manage(b);
    await seen.getByRole('listitem').filter({ hasText: `@${name}` }).getByText('Trả lời câu hỏi về bản dựng').waitFor();
    if (await seen.getByRole('textbox', { name: 'Tên (để @nhắc)' }).count()) throw new Error('a member can add outgoing webhooks');
    if (await seen.getByRole('button', { name: 'Xoá', exact: true }).count()) throw new Error('a member can remove outgoing webhooks');
    // The key is not shown again to the owner either.
    const back = await manage(a);
    if (await back.getByRole('textbox', { name: 'Khoá' }).count()) throw new Error('the key shows a second time');

    // B @mentions it in the standard channel: the post goes out, and a call to the service is queued for it.
    const channelId = (await api(b, 'GET', '/api/v1/teams')).body.data.find((t) => t.id === teamId).channels.find((c) => c.name === 'Chung').id;
    await b.goto(`${base}/teams?team=${teamId}&channel=${channelId}`);
    const region = b.getByRole('region', { name: 'Chung', exact: true });
    await region.getByRole('heading', { name: 'Chung', exact: true }).waitFor();
    await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).click();
    const box = region.getByRole('textbox', { name: 'Viết nội dung bài' });
    await box.click();
    const text = `@${name} bản dựng ${run} thế nào?`;
    await box.pressSequentially(text);
    await b.keyboard.press('Escape').catch(() => undefined);
    await region.getByRole('button', { name: 'Đăng', exact: true }).click();
    await region.locator('article, .bc-post').filter({ hasText: `bản dựng ${run} thế nào?` }).first().waitFor();
    await fits(b);
    // The call is made once and kept with how it went (example.com does not answer with a message: it fails, and nothing is posted).
    const hookId = (await api(a, 'GET', `/api/v1/teams/${teamId}/outgoing-webhooks`)).body.data.find((h) => h.name === name).id;
    const calls = () => execFileSync('docker', ['exec', 'bluechat-postgres-1', 'psql', '-U', 'bluechat', '-d', 'bluechat', '-tAc',
      `select status from chat.outgoing_webhook_calls where webhook_id = '${hookId}'`], { encoding: 'utf8' }).trim().split('\n').filter(Boolean);
    await until(async () => { const c = calls(); return c.length === 1 && !['0', 'Pending'].includes(c[0]); }, 'one call made for the mention', 30000);

    // An answer is the webhook's (the API dev refuses internal services, so one is made as the service's would be: a reply of the
    // owner it is stored under, with the webhook's name). Everyone sees it under the webhook's name; the owner cannot change it.
    const posts = `/api/v1/teams/${teamId}/channels/${channelId}/posts`;
    const postId = ((await api(b, 'GET', posts)).body.data.items ?? (await api(b, 'GET', posts)).body.data)
      .find((p) => (p.post?.bodyText ?? '').includes(`bản dựng ${run} thế nào?`)).postId;
    const answer = (await api(a, 'POST', `${posts}/${postId}/replies`, { clientMessageId: crypto.randomUUID(), text: `Bản dựng ${run} xanh` })).body.data;
    execFileSync('docker', ['exec', 'bluechat-postgres-1', 'psql', '-U', 'bluechat', '-d', 'bluechat', '-tAc',
      `update chat.messages set via = '${name}', by_app = true where id = '${answer.id}'`]);
    const refused = await api(a, 'PUT', `${posts}/${postId}/messages/${answer.id}`, { text: 'sửa tay' });
    if (refused.status !== 403 || refused.body?.code !== 'app_message') throw new Error(`the owner edited the webhook's answer (${refused.status})`);
    for (const page of [a, b]) {
      await page.goto(`${base}/teams?team=${teamId}&channel=${channelId}`);
      const reply = page.getByRole('region', { name: 'Chung', exact: true }).locator('.bc-post-replies > li').filter({ hasText: `Bản dựng ${run} xanh` }).last();
      await reply.waitFor();
      await reply.locator('.bc-post-byline strong', { hasText: name }).waitFor();
      await reply.getByText('Ứng dụng', { exact: true }).waitFor();
      if (await reply.getByRole('button', { name: 'Sửa', exact: true }).count() || await reply.getByRole('button', { name: 'Xoá', exact: true }).count()) {
        throw new Error("the webhook's answer can be edited or deleted from the page");
      }
    }
    await fits(a);

    // Removed by the owner after a confirmation.
    const again = await manage(a);
    a.once('dialog', (d) => d.accept());
    await again.getByRole('listitem').filter({ hasText: `@${name}` }).getByRole('button', { name: 'Xoá', exact: true }).click();
    await again.getByText('Nhóm chưa có webhook đi.').waitFor();
  } },
];

await runGroup('webhooks', setup, rows, { only: process.env.ONLY });
