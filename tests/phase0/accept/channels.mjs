// Acceptance group "channels" (docs/doi-chieu-teams.md 8.3 and @mentions in channels: T-035, T-036, T-070…T-085) through the
// web app against BlueID dev, at both sizes.
//   PASSWORD=… node accept/channels.mjs   (A owner, B and D members, C outside the team: sample members of acme.test)
import { runGroup, signIn, api, base, until, outDir } from './lib.mjs';
import { loginA, loginB, loginC, loginD, teamTool } from './chat-lib.mjs';

const run = Date.now() % 100000;
const teamList = (page) => page.getByRole('complementary', { name: 'Nhóm và kênh' });
const myTeams = async (page) => (await api(page, 'GET', '/api/v1/teams')).body.data ?? [];
const teamOf = async (page, id) => (await myTeams(page)).find((t) => t.id === id);
const channelNamed = async (page, teamId, name) => (await teamOf(page, teamId))?.channels?.find((c) => c.name === name);
const postsOf = async (page, teamId, channelId) => (await api(page, 'GET', `/api/v1/teams/${teamId}/channels/${channelId}/posts`)).body.data;
const postList = (data) => Array.isArray(data) ? data : data?.posts ?? data?.items ?? [];
/** Opens a channel; its content is a region named after it. */
async function channel(page, x, name) {
  const id = (await channelNamed(page, x.teamId, name))?.id;
  if (!id) throw new Error(`no channel ${name}`);
  await page.goto(`${base}/teams?team=${x.teamId}&channel=${id}`);
  const region = page.getByRole('region', { name, exact: true });
  await region.getByRole('heading', { name, exact: true }).waitFor();
  return region;
}
async function addChannel(page, x, name, kind = 'Chuẩn', people = []) {
  await page.goto(`${base}/teams`);
  await teamTool(page, x.team, `Thêm kênh vào ${x.team}`);
  const panel = page.getByRole('region', { name: 'Kênh mới' });
  await panel.getByRole('textbox', { name: 'Tên kênh' }).fill(name);
  if (kind !== 'Chuẩn') await panel.getByRole('radio', { name: new RegExp(`^${kind}`) }).check();
  for (const person of people) {
    const box = panel.getByRole('checkbox', { name: person });
    // The team's people are offered as boxes once they are read; anyone else is searched for.
    if (kind === 'Riêng tư') await box.waitFor();
    if (await box.count()) await box.check();
    else {
      await panel.getByRole('textbox', { name: /Tìm người/ }).fill(person);
      await panel.getByRole('button', { name: new RegExp(`^${person}`) }).first().click();
    }
  }
  await panel.getByRole('button', { name: 'Lưu', exact: true }).click();
  await panel.waitFor({ state: 'detached' });
  return until(() => channelNamed(page, x.teamId, name), `channel ${name} made`);
}
/** Starts a post; `fill` may set more in the compose form before it is published. */
async function post(region, text, { subject, fill } = {}) {
  await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).click();
  if (subject) await region.getByRole('textbox', { name: 'Tiêu đề (không bắt buộc)' }).fill(subject);
  const box = region.getByRole('textbox', { name: 'Viết nội dung bài' });
  await box.click();
  await box.pressSequentially(text);
  if (fill) await fill(region, box);
  await region.getByRole('button', { name: 'Đăng', exact: true }).click();
  await region.locator('article, .bc-post').filter({ hasText: text }).first().waitFor();
}

async function setup(size) {
  const [a, b, c, d] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size), await signIn(loginD, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc, md] = [await me(a), await me(b), await me(c), await me(d)];
  const team = `Kênh thử ${run} ${size.name}`;
  const made = (await api(a, 'POST', '/api/v1/teams', { name: team, firstChannelName: 'Chung', memberIds: [mb.userId, md.userId] })).body.data;
  await a.goto(`${base}/teams`);
  return { page: a, a, b, c, d, ma, mb, mc, md, team, teamId: made.id };
}

const rows = [
  { id: 'T-070', title: 'Kênh chuẩn', async check(x) {
    const { a, b } = x;
    // A name against the rules is refused with the rules shown.
    await a.goto(`${base}/teams`);
    await teamTool(a, x.team, `Thêm kênh vào ${x.team}`);
    const panel = a.getByRole('region', { name: 'Kênh mới' });
    await panel.getByText(/Tối đa 50 ký tự/).waitFor();
    await panel.getByRole('textbox', { name: 'Tên kênh' }).fill('a/b');
    await panel.getByRole('button', { name: 'Lưu', exact: true }).click();
    await panel.getByRole('alert').waitFor();
    await a.goto(`${base}/teams`);
    await addChannel(a, x, 'Kế hoạch');
    await until(() => channelNamed(b, x.teamId, 'Kế hoạch'), 'B sees it');
  } },
  { id: 'T-071', title: 'Kênh riêng tư', async check(x) {
    const { a, b, d, mb } = x;
    const made = await addChannel(a, x, 'Bí mật', 'Riêng tư', [mb.displayName]);
    await until(() => channelNamed(b, x.teamId, 'Bí mật'), 'B, chosen, sees it');
    if (await channelNamed(d, x.teamId, 'Bí mật')) throw new Error('D, not chosen, sees it');
    const r = await api(d, 'GET', `/api/v1/teams/${x.teamId}/channels/${made.id}/posts`);
    if (r.status < 400) throw new Error(`D read its posts (${r.status})`);
    await channel(b, x, 'Bí mật');
  } },
  { id: 'T-072', title: 'Kênh chia sẻ với người trong tổ chức', async check(x) {
    const { a, c, mc } = x;
    await addChannel(a, x, 'Chung sức', 'Chia sẻ', [mc.displayName]);
    // C, outside the team, sees the team with only that channel.
    const seen = await until(() => teamOf(c, x.teamId), 'C sees the team');
    if (seen.channels.map((ch) => ch.name).join() !== 'Chung sức') throw new Error(`C sees ${seen.channels.map((ch) => ch.name)}`);
    await c.goto(`${base}/teams`);
    await teamList(c).getByText('Kênh chia sẻ').first().waitFor();
  } },
  { id: 'T-074', title: 'Kênh đầu tiên không xoá được', async check(x) {
    const { a } = x;
    const region = await channel(a, x, 'Chung');
    if (await region.getByRole('button', { name: 'Xoá kênh Chung' }).count()) throw new Error('the first channel offers delete');
    const id = (await channelNamed(a, x.teamId, 'Chung')).id;
    const r = await api(a, 'DELETE', `/api/v1/teams/${x.teamId}/channels/${id}`);
    if (r.status < 400) throw new Error(`deleted the first channel (${r.status})`);
  } },
  { id: 'T-075', title: 'Ghim, ẩn kênh', async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Kế hoạch');
    await region.getByRole('button', { name: 'Ghim kênh Kế hoạch' }).click();
    await region.getByRole('button', { name: 'Bỏ ghim kênh Kế hoạch' }).waitFor();
    await a.goto(`${base}/teams`);
    await teamList(a).getByText('ĐÃ GHIM').waitFor();
    region = await channel(a, x, 'Kế hoạch');
    await region.getByRole('button', { name: 'Bỏ ghim kênh Kế hoạch' }).click();
    await region.getByRole('button', { name: 'Ẩn kênh Kế hoạch khỏi danh sách của tôi' }).click();
    await region.getByRole('button', { name: 'Hiện kênh Kế hoạch trong danh sách của tôi' }).waitFor();
    await a.goto(`${base}/teams`);
    if (await teamList(a).getByText('ĐÃ GHIM').count()) throw new Error('still pinned');
    await teamList(a).getByRole('button', { name: 'Hiện 1 kênh đã ẩn' }).click();
    await teamList(a).getByText('(đã ẩn)').waitFor();
    // Only for me: B still sees it in the list.
    await b.goto(`${base}/teams`);
    await teamList(b).getByRole('button', { name: 'Kế hoạch' }).first().waitFor();
    region = await channel(a, x, 'Kế hoạch');
    await region.getByRole('button', { name: 'Hiện kênh Kế hoạch trong danh sách của tôi' }).click();
    await region.getByRole('button', { name: 'Ẩn kênh Kế hoạch khỏi danh sách của tôi' }).waitFor();
  } },
  { id: 'T-076', title: 'Đổi tên, xoá, khôi phục kênh', async check(x) {
    const { a, b } = x;
    await addChannel(a, x, 'Tạm');
    let region = await channel(a, x, 'Tạm');
    await region.getByRole('button', { name: 'Sửa kênh Tạm' }).click();
    const panel = a.getByRole('region', { name: /Sửa kênh/ });
    await panel.getByRole('textbox', { name: 'Tên kênh' }).fill('Tạm đổi');
    await panel.getByRole('button', { name: 'Lưu', exact: true }).click();
    await until(() => channelNamed(b, x.teamId, 'Tạm đổi'), 'B sees the new name');
    region = await channel(a, x, 'Tạm đổi');
    a.once('dialog', (dialog) => dialog.accept());
    await region.getByRole('button', { name: 'Xoá kênh Tạm đổi' }).click();
    await until(async () => !(await channelNamed(b, x.teamId, 'Tạm đổi')), 'gone for B');
    await a.goto(`${base}/teams`);
    await teamTool(a, x.team, `Quản lý ${x.team}`);
    const manage = a.getByRole('region', { name: `Quản lý ${x.team}` });
    await manage.getByText('Kênh đã xoá').waitFor();
    await manage.getByRole('button', { name: 'Khôi phục Tạm đổi' }).click();
    await until(() => channelNamed(b, x.teamId, 'Tạm đổi'), 'back for B');
  } },
  { id: 'T-077', title: 'Bài đăng có tiêu đề, trả lời', shot: true, async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Chung');
    await post(region, `Nội dung bài ${run}`, { subject: `Tiêu đề ${run}` });
    region = await channel(b, x, 'Chung');
    const card = region.locator('article, .bc-post').filter({ hasText: `Tiêu đề ${run}` }).first();
    await card.getByRole('button', { name: 'Trả lời', exact: true }).click();
    const reply = card.getByRole('textbox', { name: 'Viết trả lời' });
    await reply.click();
    await reply.pressSequentially(`trả lời ${run}`);
    await card.getByRole('button', { name: 'Gửi trả lời' }).click();
    region = await channel(a, x, 'Chung');
    await region.locator('article, .bc-post').filter({ hasText: `Tiêu đề ${run}` }).first().getByText(`trả lời ${run}`).waitFor();
  } },
  { id: 'T-079', title: 'Bài thông báo có băng tiêu đề', shot: true, async check(x) {
    const { a, b } = x;
    const region = await channel(a, x, 'Chung');
    await post(region, `Nội dung thông báo ${run}`, { fill: async (r) => {
      await r.getByRole('checkbox', { name: 'Thông báo' }).or(r.getByRole('button', { name: 'Thông báo', exact: true })).first().click();
      await r.getByRole('textbox', { name: 'Dòng tiêu đề' }).fill(`Tin lớn ${run}`);
      await r.getByRole('radio', { name: 'Đỏ' }).or(r.getByRole('button', { name: 'Đỏ' })).first().click();
    } });
    const id = (await channelNamed(b, x.teamId, 'Chung')).id;
    const found = await until(async () => postList(await postsOf(b, x.teamId, id)).find((p) => JSON.stringify(p).includes(`Tin lớn ${run}`)), 'B gets the announcement');
    if (!JSON.stringify(found).includes('red')) throw new Error(`no red banner: ${JSON.stringify(found).slice(0, 300)}`);
  } },
  { id: 'T-966', title: 'Bản nháp trong kênh giữ tệp và màu thông báo', async check(x, size) {
    const { a, b } = x;
    let region = await channel(a, x, 'Chung');
    await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).click();
    await region.getByRole('checkbox', { name: 'Thông báo' }).check();
    await region.getByRole('radio', { name: 'Đỏ' }).check();
    await region.getByRole('textbox', { name: 'Dòng tiêu đề' }).fill(`Nháp ${run}`);
    const file = `nháp-${run}.txt`;
    await region.getByRole('form', { name: 'Bài mới' }).or(region.locator('form.bc-post-new')).first().locator('.bc-post-attach input[type=file]')
      .setInputFiles({ name: file, mimeType: 'text/plain', buffer: Buffer.from('nội dung nháp') });
    await region.getByRole('button', { name: `Bỏ ${file}` }).waitFor();
    // Away inside the app at once, then a whole new page: both times the box opens as it was left.
    await a.goto(`${base}/chat`);
    await until(async () => (await api(a, 'GET', '/api/v1/teams/drafts')).body.data?.some((d) => d.files?.some((f) => f.name === file)), 'the draft has the file');
    region = await channel(a, x, 'Chung');
    await region.getByRole('button', { name: `Bỏ ${file}` }).waitFor();
    if (!(await region.getByRole('radio', { name: 'Đỏ' }).isChecked())) throw new Error('the colour is lost');
    await region.getByRole('button', { name: `Bỏ ${file}` }).scrollIntoViewIfNeeded();
    await a.screenshot({ path: `${outDir}channels-T-966-${size.name}.png` });
    await region.getByRole('button', { name: 'Đăng', exact: true }).click();
    await region.locator('article').filter({ hasText: `Nháp ${run}` }).getByText(file).first().waitFor();
    const id = (await channelNamed(b, x.teamId, 'Chung')).id;
    await until(async () => JSON.stringify(await postsOf(b, x.teamId, id)).includes(file), 'B gets the file');
    await until(async () => !(await api(a, 'GET', '/api/v1/teams/drafts')).body.data?.some((d) => d.channelId === id), 'the draft is gone');
  } },
  { id: 'T-080', title: 'Đăng một bài ở nhiều kênh', async check(x) {
    const { a, b } = x;
    const region = await channel(a, x, 'Chung');
    await post(region, `Bài chéo ${run}`, { fill: async (r) => {
      await r.getByRole('checkbox', { name: 'Đăng ở nhiều kênh' }).check();
      await r.getByRole('group', { name: 'Đăng thêm ở' }).getByRole('checkbox', { name: `Kế hoạch · ${x.team}` }).check();
    } });
    for (const name of ['Chung', 'Kế hoạch']) {
      const id = (await channelNamed(b, x.teamId, name)).id;
      await until(async () => postList(await postsOf(b, x.teamId, id)).some((p) => JSON.stringify(p).includes(`Bài chéo ${run}`)), `in ${name}`);
    }
  } },
  { id: 'T-035', title: '@kênh, @nhóm trong bài', async check(x) {
    const { a, b } = x;
    const region = await channel(a, x, 'Chung');
    await post(region, `xem ${run}`, { fill: async (r, box) => {
      await box.pressSequentially(' @Chung');
      await a.getByRole('listbox').getByRole('option', { name: /Chung/ }).first().click();
      await box.pressSequentially(' @Kênh');
      await a.getByRole('listbox').getByRole('option', { name: new RegExp(x.team) }).first().click();
    } });
    const id = (await channelNamed(b, x.teamId, 'Chung')).id;
    const found = await until(async () => postList(await postsOf(b, x.teamId, id)).find((p) => JSON.stringify(p).includes(`xem ${run}`)), 'B gets it');
    const kinds = JSON.stringify(found.mentions ?? found.root?.mentions ?? found);
    if (!/channel/i.test(kinds) || !/team/i.test(kinds)) throw new Error(`mentions ${kinds.slice(0, 300)}`);
  } },
  { id: 'T-1048', title: 'Soạn bài bằng Markdown: đổi kiểu giữ chữ, @nhắc tên, bản nháp giữ ngắt dòng', async check(x) {
    const { a, b, mb } = x;
    const words = `Kế hoạch md ${run} ${x.size?.name ?? ''}`.trim();
    const region = await channel(a, x, 'Chung');
    try {
      await post(region, words, { fill: async (r, box) => {
        await box.press('Control+A');
        await box.press('Control+B');
        await r.getByRole('button', { name: 'Soạn bằng Markdown' }).first().click();
        const source = r.locator('.bc-markdown-box textarea').first();
        if ((await source.inputValue()) !== `**${words}**`) throw new Error(`Markdown is ${await source.inputValue()}`);
        await source.press('End');
        await source.pressSequentially(`\n- giao @${mb.displayName.slice(0, 4)}`);
        await r.getByRole('option', { name: mb.displayName }).first().click();
        await r.getByRole('checkbox', { name: 'Xem trước tin nhắn' }).check();
        await r.getByRole('region', { name: 'Xem trước tin nhắn' }).getByText(`@${mb.displayName}`).waitFor();
      } });
      const id = (await channelNamed(b, x.teamId, 'Chung')).id;
      const found = JSON.stringify(await until(async () => postList(await postsOf(b, x.teamId, id)).find((p) => JSON.stringify(p).includes(words)), 'B gets it'));
      if (!found.includes(`<strong>${words}</strong>`) || !found.includes('<li>') || !found.includes(mb.userId)) throw new Error(found.slice(0, 400));
      await b.goto(`${base}/activity`);
      await b.getByText(new RegExp(words)).first().waitFor();
    } finally {
      await a.evaluate(() => localStorage.removeItem('bc.composeMode'));
    }
  } },
  { id: 'T-036', title: '@nhãn trong bài', async check(x) {
    const { a, b, mb } = x;
    await api(a, 'POST', `/api/v1/teams/${x.teamId}/tags`, { name: `Trực ${run}`, userIds: [mb.userId] });
    const region = await channel(a, x, 'Chung');
    await post(region, `gọi nhãn ${run}`, { fill: async (r, box) => {
      await box.pressSequentially(' @Trực');
      await a.getByRole('listbox').getByRole('option', { name: new RegExp(`Trực ${run}`) }).first().click();
    } });
    const id = (await channelNamed(b, x.teamId, 'Chung')).id;
    const found = await until(async () => postList(await postsOf(b, x.teamId, id)).find((p) => JSON.stringify(p).includes(`gọi nhãn ${run}`)), 'B gets it');
    if (!/tag/i.test(JSON.stringify(found))) throw new Error('no tag mention');
    await b.goto(`${base}/activity`);
    await b.getByText(new RegExp(`gọi nhãn ${run}`)).first().waitFor();
  } },
  { id: 'T-081', title: 'Kiểm duyệt kênh', async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Kế hoạch');
    await region.getByRole('button', { name: 'Kiểm duyệt kênh Kế hoạch' }).click();
    const panel = a.getByRole('region', { name: 'Kiểm duyệt kênh Kế hoạch' });
    await panel.getByRole('checkbox', { name: 'Kiểm duyệt kênh này' }).check();
    await panel.getByRole('radio', { name: 'Chỉ người kiểm duyệt' }).check();
    await panel.getByRole('button', { name: 'Lưu', exact: true }).click();
    await panel.waitFor({ state: 'detached' });
    region = await channel(b, x, 'Kế hoạch');
    await region.getByRole('tab', { name: 'Bài đăng' }).waitFor();
    await until(async () => await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).count() === 0, 'B may not start a post');
    const id = (await channelNamed(b, x.teamId, 'Kế hoạch')).id;
    const r = await api(b, 'POST', `/api/v1/teams/${x.teamId}/channels/${id}/posts`, { clientMessageId: crypto.randomUUID(), text: 'không được' });
    if (r.status < 400) throw new Error(`B posted (${r.status})`);
  } },
  { id: 'T-082', title: 'Theo dõi bài, thông báo theo kênh', async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Chung');
    await region.getByRole('button', { name: 'Thông báo của Chung' }).click();
    const panel = a.getByRole('region', { name: 'Thông báo của Chung' }).or(a.getByRole('dialog', { name: 'Thông báo của Chung' })).first();
    const box = panel.getByRole('radio', { name: 'Mọi tin mới' });
    if (!(await box.isChecked())) await box.click();
    await until(() => box.isChecked(), 'new posts on');
    region = await channel(b, x, 'Chung');
    await post(region, `bài mới của B ${run}`);
    await a.goto(`${base}/activity`);
    await a.getByText(new RegExp(`bài mới của B ${run}`)).first().waitFor({ timeout: 30000 });
    // A follows B's post and hears of its replies.
    region = await channel(a, x, 'Chung');
    const card = region.locator('article, .bc-post').filter({ hasText: `bài mới của B ${run}` }).first();
    await card.getByRole('button', { name: 'Theo dõi' }).click();
    await card.getByRole('button', { name: 'Đang theo dõi' }).waitFor();
  } },
  { id: 'T-083', title: 'Tab Tệp của kênh', async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Chung');
    await post(region, `có tệp ${run}`, { fill: async (r) => {
      await r.locator('input[type=file]').first().setInputFiles({ name: `bien-ban-${run}.txt`, mimeType: 'text/plain', buffer: Buffer.from('biên bản') });
      await r.getByText(`bien-ban-${run}.txt`).first().waitFor();
    } });
    region = await channel(b, x, 'Chung');
    await region.getByRole('tab', { name: 'Tệp' }).click();
    await region.getByRole('tabpanel', { name: 'Tệp' }).getByText(`bien-ban-${run}.txt`).first().waitFor();
  } },
  { id: 'T-084', title: 'Tab Ghi chú soạn chung', async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Chung');
    await region.getByRole('tab', { name: 'Ghi chú' }).click();
    await region.getByRole('button', { name: 'Sửa ghi chú' }).click();
    const editor = region.getByRole('textbox', { name: 'Ghi chú của kênh' });
    await editor.click();
    await editor.pressSequentially(`Việc cần làm ${run}`);
    await region.getByRole('button', { name: 'Xong', exact: true }).click();
    await region.getByText(/Lưu lần cuối bởi/).waitFor();
    region = await channel(b, x, 'Chung');
    await region.getByRole('tab', { name: 'Ghi chú' }).click();
    await region.getByText(`Việc cần làm ${run}`).waitFor();
  } },
  { id: 'T-085', title: 'Tab trang web của kênh', async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Chung');
    await region.getByRole('button', { name: 'Thêm tab trang web' }).click();
    const form = a;
    await form.getByRole('textbox', { name: 'Tên tab' }).fill('Lịch trực');
    await form.getByRole('textbox', { name: 'Địa chỉ trang web' }).fill('https://example.com/lich');
    await form.getByRole('button', { name: 'Thêm tab', exact: true }).click();
    region = await channel(b, x, 'Chung');
    const tab = region.getByRole('tab', { name: 'Lịch trực' }).or(region.getByRole('link', { name: 'Lịch trực' })).or(region.getByRole('button', { name: 'Lịch trực' })).first();
    const [popup] = await Promise.all([b.waitForEvent('popup'), tab.click()]);
    if (!popup.url().startsWith('https://example.com/lich')) throw new Error(`opened ${popup.url()}`);
    await popup.close();
    // http is refused.
    region = await channel(a, x, 'Chung');
    await region.getByRole('button', { name: 'Thêm tab trang web' }).click();
    await form.getByRole('textbox', { name: 'Tên tab' }).fill('Không an toàn');
    await form.getByRole('textbox', { name: 'Địa chỉ trang web' }).fill('http://example.com');
    if (!(await form.getByRole('button', { name: 'Thêm tab', exact: true }).isDisabled())) throw new Error('http is offered');
    const id = (await channelNamed(a, x.teamId, 'Chung')).id;
    const r = await api(a, 'POST', `/api/v1/teams/${x.teamId}/channels/${id}/tabs`, { name: 'Không an toàn', url: 'http://example.com' });
    if (r.status < 400) throw new Error(`the server took http (${r.status})`);
  } },
  { id: 'T-078', title: 'Bố cục luồng', async check(x) {
    const { a, b } = x;
    let region = await channel(a, x, 'Kế hoạch');
    await region.getByRole('button', { name: 'Sửa kênh Kế hoạch' }).click();
    const panel = a.getByRole('region', { name: /Sửa kênh/ });
    await panel.getByRole('radio', { name: /^Luồng/ }).check();
    await panel.getByRole('button', { name: 'Lưu', exact: true }).click();
    await panel.waitFor({ state: 'detached' });
    region = await channel(a, x, 'Kế hoạch');
    // Threads: messages like a chat, the composer at the bottom, "Trả lời trong luồng" under each message.
    await region.getByRole('button', { name: 'Trả lời trong luồng' }).first().waitFor();
    await region.getByRole('textbox', { name: 'Viết nội dung bài' }).waitFor();
    if (await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).count()) throw new Error('still the posts layout');
    region = await channel(b, x, 'Kế hoạch');
    if (await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).count()) throw new Error('B sees the posts layout');
  } },
  { id: 'T-1033', title: 'Kênh riêng tư tự thêm người mang nhãn và người mới vào nhóm', shot: true, async check(x) {
    const { a, c, mb, mc, size } = x;
    const name = `Ca trực ${size.name}`;
    const label = `Trực ${size.name}`;
    const made = await api(a, 'POST', `/api/v1/teams/${x.teamId}/tags`, { name: label, userIds: [mb.userId] });
    if (made.status >= 400) throw new Error(`tag: ${made.status}`);
    await addChannel(a, x, name, 'Riêng tư');
    const region = await channel(a, x, name);
    await region.getByRole('button', { name: `Người trong kênh ${name}` }).click();
    const panel = a.getByRole('region', { name: `Người trong kênh ${name}` });
    // Whoever has the tag comes in at once, new members of the team from now on.
    await panel.getByRole('checkbox', { name: `Người mang nhãn ${label}` }).click();
    await panel.getByText(mb.displayName).first().waitFor();
    await panel.getByRole('checkbox', { name: 'Mọi người mới vào nhóm (trừ khách)' }).click();
    await until(() => panel.getByRole('checkbox', { name: 'Mọi người mới vào nhóm (trừ khách)' }).isChecked(), 'the choice is kept');
    const joined = await api(a, 'POST', `/api/v1/teams/${x.teamId}/members`, { userIds: [mc.userId] });
    if (joined.status >= 400) throw new Error(`member: ${joined.status}`);
    await (await channel(c, x, name)).getByText('Chưa có bài đăng').waitFor();
    await api(a, 'DELETE', `/api/v1/teams/${x.teamId}/members/${mc.userId}`);
  } },
  { id: 'T-1035', title: 'Bài có tệp còn đang tải: ô soạn rảnh ngay, bài tự đăng khi tải xong', async check(x) {
    const { a, b, size } = x;
    const region = await channel(a, x, 'Chung');
    // The channel opens with the tab last used there (T-910); an earlier row leaves it on the notes.
    await region.getByRole('tab', { name: 'Bài đăng' }).click();
    const title = `Biên bản ${run} ${size.name}`;
    let hold = true;
    const slow = async (route) => { while (hold) await new Promise((next) => setTimeout(next, 100)); await route.continue(); };
    await a.route('**/api/v1/files/**', slow);
    try {
      await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).click();
      await region.getByRole('textbox', { name: 'Tiêu đề (không bắt buộc)' }).fill(title);
      await region.locator('.bc-post-new .bc-post-attach input').setInputFiles({ name: 'bien-ban.txt', mimeType: 'text/plain', buffer: Buffer.from('Biên bản họp') });
      await region.getByRole('button', { name: 'Đăng', exact: true }).click();
      await region.getByRole('list', { name: 'Đang gửi' }).getByText(title).waitFor();
      await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).waitFor();
    } finally {
      hold = false;
    }
    await region.getByRole('list', { name: 'Đang gửi' }).waitFor({ state: 'detached' });
    await a.unroute('**/api/v1/files/**');
    const theirs = await channel(b, x, 'Chung');
    await theirs.getByRole('tab', { name: 'Bài đăng' }).click();
    await theirs.locator('article, .bc-post').filter({ hasText: title }).getByText('bien-ban.txt').first().waitFor();
  } },
  { id: 'T-cleanup', title: 'Dọn nhóm thử', async check(x) {
    await api(x.a, 'DELETE', `/api/v1/teams/${x.teamId}`);
  } },
];

await runGroup('channels', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
