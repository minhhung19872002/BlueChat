// Acceptance group "teams" (docs/doi-chieu-teams.md 8.2: T-050…T-067) through the web app against BlueID dev, at both sizes.
//   PASSWORD=… node accept/teams.mjs   (A owner, B member, C and D others: sample members of acme.test; nothing of a real company)
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC, loginD, teamTool } from './chat-lib.mjs';

const run = Date.now() % 100000;
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64');
const teamList = (page) => page.getByRole('complementary', { name: 'Nhóm và kênh' });
const content = (page) => page.getByRole('region', { name: 'Nội dung' });
const myTeams = async (page) => (await api(page, 'GET', '/api/v1/teams')).body.data ?? [];
const teamNamed = async (page, name) => (await myTeams(page)).find((t) => t.name === name);
async function teams(page) {
  await page.goto(`${base}/teams`);
  await teamList(page).getByRole('heading', { name: 'Nhóm', exact: true }).waitFor();
}
/** A setting box saves at once and shows its new state when the team comes back from the server. */
async function setBox(panel, name, on) {
  const box = panel.getByRole('checkbox', { name });
  if ((await box.isChecked()) !== on) await box.click();
  await until(async () => (await box.isChecked()) === on, `${name} ${on ? 'on' : 'off'}`);
}
/** Opens the team's management panel (its "Quản lý …" button sits next to it in the list). */
async function manage(page, name) {
  await teams(page);
  await teamTool(page, name, `Quản lý ${name}`);
  const panel = page.getByRole('region', { name: `Quản lý ${name}`, exact: true });
  await panel.waitFor();
  return panel;
}
async function pick(panel, name) {
  await panel.getByRole('textbox', { name: 'Tìm người' }).fill(name);
  // A search result's name starts with the person's name ("Xoá … khỏi nhóm" and the like do not).
  await panel.getByRole('button', { name: new RegExp(`^${name}`) }).or(panel.getByRole('option', { name: new RegExp(`^${name}`) })).first().click();
}
const memberRow = (panel, name) => panel.getByRole('listitem').filter({ hasText: name });

async function setup(size) {
  const [a, b, c, d] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size), await signIn(loginD, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc, md] = [await me(a), await me(b), await me(c), await me(d)];
  await teams(a);
  return { page: a, a, b, c, d, ma, mb, mc, md, team: `Nhóm thử ${run} ${size.name}`, made: [] };
}

const rows = [
  { id: 'T-050', title: 'Tạo nhóm từ đầu', shot: true, async check(x) {
    const { a, b, mb } = x;
    await teamList(a).getByRole('button', { name: 'Tạo nhóm', exact: true }).click();
    const form = a.getByRole('region', { name: 'Tạo nhóm', exact: true });
    await form.getByRole('textbox', { name: 'Tên nhóm' }).fill(x.team);
    await form.getByRole('textbox', { name: 'Mô tả (không bắt buộc)' }).fill('Nhóm để nghiệm thu');
    await form.getByRole('textbox', { name: 'Tên kênh đầu tiên' }).fill('Bắt đầu');
    await pick(form, mb.displayName);
    await form.getByRole('button', { name: 'Tạo nhóm', exact: true }).click();
    await form.waitFor({ state: 'detached' });
    // On a phone the new team's channel opens over the list.
    await teams(a);
    await teamList(a).getByRole('button', { name: x.team, exact: true }).waitFor();
    const made = await until(() => teamNamed(a, x.team), 'the team exists');
    x.teamId = made.id;
    x.made.push(made.id);
    if (made.description !== 'Nhóm để nghiệm thu') throw new Error(`description ${made.description}`);
    if (!made.channels?.some((ch) => ch.name === 'Bắt đầu')) throw new Error('no first channel');
    await until(() => teamNamed(b, x.team), 'B is in it');
  } },
  { id: 'T-051', title: 'Tạo nhóm từ mẫu', async check(x) {
    const { a } = x;
    const name = `Mẫu thử ${run} ${x.size.name}`;
    await teams(a);
    await teamList(a).getByRole('button', { name: 'Tạo nhóm', exact: true }).click();
    const form = a.getByRole('region', { name: 'Tạo nhóm', exact: true });
    await form.getByRole('radio', { name: 'Một mẫu' }).check();
    const template = form.getByRole('combobox', { name: 'Mẫu' });
    await template.selectOption({ index: 1 });
    await form.getByText('Các kênh mẫu thêm vào:').waitFor();
    const channels = await form.getByText('Các kênh mẫu thêm vào:').locator('xpath=..').innerText();
    await form.getByRole('textbox', { name: 'Tên nhóm' }).fill(name);
    await form.getByRole('button', { name: 'Tạo nhóm', exact: true }).click();
    await form.waitFor({ state: 'detached' });
    const made = await until(() => teamNamed(a, name), 'the team exists');
    x.made.push(made.id);
    if ((made.channels?.length ?? 0) < 2) throw new Error(`the template's channels are missing (${made.channels?.map((c) => c.name)}; offered ${channels})`);
  } },
  { id: 'T-052', title: 'Tạo nhóm từ nhóm khác', async check(x) {
    const { a, b } = x;
    const name = `Bản chép ${run} ${x.size.name}`;
    await teams(a);
    await teamList(a).getByRole('button', { name: 'Tạo nhóm', exact: true }).click();
    const form = a.getByRole('region', { name: 'Tạo nhóm', exact: true });
    await form.getByRole('radio', { name: 'Nhóm bạn làm chủ' }).check();
    await form.getByRole('combobox', { name: 'Nhóm để chép' }).selectOption({ label: x.team });
    await form.getByRole('textbox', { name: 'Tên nhóm' }).fill(name);
    for (const part of ['Kênh (tên và mô tả)', 'Cài đặt', 'Thành viên và chủ nhóm']) await form.getByRole('checkbox', { name: part }).check();
    await form.getByRole('button', { name: 'Tạo nhóm', exact: true }).click();
    await form.waitFor({ state: 'detached' });
    const made = await until(() => teamNamed(a, name), 'the copy exists');
    x.made.push(made.id);
    if (!made.channels?.some((ch) => ch.name === 'Bắt đầu')) throw new Error('channels not copied');
    await until(() => teamNamed(b, name), 'B copied as a member');
  } },
  { id: 'T-055', title: 'Thêm, xoá thành viên; rời nhóm', async check(x) {
    const { a, c, mc } = x;
    let panel = await manage(a, x.team);
    await pick(panel, mc.displayName);
    await panel.getByRole('button', { name: 'Thêm vào nhóm' }).click();
    await memberRow(panel, mc.displayName).waitFor();
    await until(() => teamNamed(c, x.team), 'C is in it');
    await memberRow(panel, mc.displayName).getByRole('button', { name: `Xoá ${mc.displayName} khỏi nhóm` }).click();
    await memberRow(panel, mc.displayName).waitFor({ state: 'detached' });
    await until(async () => !(await teamNamed(c, x.team)), 'C is out at once');
  } },
  { id: 'T-054', title: 'Vai trò chủ nhóm / thành viên', async check(x) {
    const { a, b, mb } = x;
    const panel = await manage(a, x.team);
    const row = memberRow(panel, mb.displayName);
    await row.getByRole('button', { name: 'Đặt làm chủ nhóm' }).click();
    await row.getByText('Chủ nhóm').waitFor();
    // As an owner B can manage the team; back to member, B cannot.
    await until(async () => (await teamNamed(b, x.team))?.myRole === 0, 'B is an owner');
    await row.getByRole('button', { name: 'Đặt làm thành viên' }).click();
    await row.getByText('Thành viên', { exact: true }).waitFor();
    // The last owner cannot step down.
    const self = memberRow(panel, x.ma.displayName);
    if (await self.getByRole('button', { name: 'Đặt làm thành viên' }).isEnabled().catch(() => false)) {
      await self.getByRole('button', { name: 'Đặt làm thành viên' }).click();
      await panel.getByRole('alert').waitFor();
    }
  } },
  { id: 'T-056', title: 'Thành viên đề nghị thêm người, chủ nhóm duyệt', async check(x) {
    const { a, b, d, md } = x;
    const asked = await manage(b, x.team);
    await asked.getByText('Đề nghị chủ nhóm thêm người').waitFor();
    await pick(asked, md.displayName);
    await asked.getByRole('button', { name: 'Gửi đề nghị' }).click();
    await asked.getByText('Bạn đã đề nghị thêm').waitFor();
    if (await teamNamed(d, x.team)) throw new Error('D got in before approval');
    const panel = await manage(a, x.team);
    await panel.getByText('Chờ chủ nhóm duyệt').waitFor();
    await panel.getByRole('button', { name: `Thêm ${md.displayName}` }).click();
    await memberRow(panel, md.displayName).getByText('Thành viên', { exact: true }).waitFor();
    await until(() => teamNamed(d, x.team), 'D is in after approval');
  } },
  { id: 'T-057', title: 'Mã tham gia nhóm', async check(x) {
    const { a, c } = x;
    const panel = await manage(a, x.team);
    await panel.getByRole('button', { name: 'Tạo mã' }).click();
    await panel.getByRole('button', { name: 'Đổi mã mới' }).waitFor();
    const code = (await api(a, 'GET', `/api/v1/teams/${x.teamId}`)).body.data.joinCode;
    if (!code || !(await panel.getByText(code).count())) throw new Error(`the code is not shown (${code})`);
    // C enters it, lower case with a dash: a private team makes it a request for the owner.
    await teams(c);
    await teamList(c).getByRole('button', { name: 'Tham gia nhóm' }).first().click();
    await c.getByRole('textbox', { name: 'Mã nhóm' }).fill(`${code.slice(0, 4)}-${code.slice(4)}`.toLowerCase());
    await c.getByRole('button', { name: 'Vào bằng mã' }).click();
    await c.getByText(`Đã xin vào ${x.team}`).waitFor();
    const again = await manage(a, x.team);
    await again.getByRole('button', { name: `Từ chối ${x.mc.displayName}` }).click();
    await again.getByRole('button', { name: 'Bỏ mã' }).click();
    await again.getByRole('button', { name: 'Tạo mã' }).waitFor();
  } },
  { id: 'T-058', title: 'Tìm và tham gia nhóm công khai', async check(x) {
    const { a, c } = x;
    const name = `Công khai ${run} ${x.size.name}`;
    const made = (await api(a, 'POST', '/api/v1/teams', { name, visibility: 0, firstChannelName: 'Chung' })).body.data;
    x.made.push(made.id);
    if (made.visibility !== 0) throw new Error('the organisation\'s default team label makes every new team private: nothing to find here');
    await teams(c);
    await teamList(c).getByRole('button', { name: 'Tham gia nhóm' }).first().click();
    // Without accents, as people often type.
    await c.getByRole('textbox', { name: 'Tìm nhóm công khai' }).fill(`cong khai ${run} ${x.size.name}`);
    await c.getByRole('button', { name: `Tham gia ${name}` }).click();
    await until(() => teamNamed(c, name), 'C joined');
    await teams(c);
    await teamList(c).getByRole('button', { name, exact: true }).waitFor();
  } },
  { id: 'T-059', title: 'Quyền thành viên với kênh', async check(x) {
    const { a, b } = x;
    const panel = await manage(a, x.team);
    await setBox(panel, 'Thêm và đổi tên kênh', false);
    await until(async () => (await teamNamed(b, x.team))?.settings?.membersCanCreateUpdateChannels === false, 'saved');
    await teams(b);
    // Private channels are a separate permission (on): B may still add one, but no standard channel.
    await teamTool(b, x.team, `Thêm kênh vào ${x.team}`);
    await b.getByRole('textbox', { name: 'Tên kênh' }).waitFor();
    if (await b.getByRole('radio', { name: /^Chuẩn/ }).count()) throw new Error('B is still offered a standard channel');
    const r = await api(b, 'POST', `/api/v1/teams/${x.teamId}/channels`, { name: `cấm ${run}` });
    if (r.status < 400) throw new Error(`B could add a channel (${r.status})`);
    const again = await manage(a, x.team);
    await setBox(again, 'Thêm và đổi tên kênh', true);
    await teams(b);
    await teamList(b).getByRole('button', { name: `Thêm kênh vào ${x.team}` }).waitFor();
  } },
  { id: 'T-061', title: 'Cài đặt nhắc tên @nhóm/@kênh', async check(x) {
    const { a } = x;
    const panel = await manage(a, x.team);
    await setBox(panel, 'Thành viên được nhắc @cả nhóm', true);
    await setBox(panel, 'Thành viên được nhắc @kênh', true);
    const again = await manage(a, x.team);
    for (const name of ['Thành viên được nhắc @cả nhóm', 'Thành viên được nhắc @kênh']) {
      await until(async () => again.getByRole('checkbox', { name }).isChecked(), `${name} kept`);
    }
  } },
  { id: 'T-062', title: 'Emoji riêng của tổ chức', async check(x) {
    const { a, b } = x;
    const name = `thu_${run}_${x.size.name}`;
    // In a chat: the full emoji picker's "Của tổ chức" group adds one; everyone uses it.
    const self = (await api(a, 'POST', '/api/v1/chats/self')).body.data.id;
    await a.goto(`${base}/chat?c=${self}`);
    const form = a.getByRole('form', { name: 'Soạn tin nhắn' });
    await form.getByRole('button', { name: 'Chọn emoji' }).click();
    await form.getByRole('group', { name: 'Chọn emoji' }).getByRole('button', { name: /Thêm|Xem thêm|Tất cả/ }).last().click();
    await a.getByRole('button', { name: 'Của tổ chức' }).click();
    const add = a.getByRole('group', { name: 'Thêm emoji' });
    await add.getByRole('textbox', { name: /Tên/ }).fill(name);
    await add.getByLabel('Ảnh').setInputFiles({ name: `${name}.png`, mimeType: 'image/png', buffer: PNG });
    await add.getByRole('button', { name: 'Thêm emoji' }).click();
    await a.getByRole('img', { name: new RegExp(name) }).or(a.getByRole('button', { name: new RegExp(name) })).first().waitFor();
    const list = await until(async () => { const r = (await api(b, 'GET', '/api/v1/emojis')).body.data?.emojis ?? []; return r.some((e) => e.name === name) && r; }, 'B sees it');
    x.emoji = list.find((e) => e.name === name);
    await a.keyboard.press('Escape');
  } },
  { id: 'T-064', title: 'Ảnh và mô tả nhóm', async check(x) {
    const { a, b } = x;
    const panel = await manage(a, x.team);
    await panel.getByRole('textbox', { name: 'Mô tả (không bắt buộc)' }).fill(`Mô tả mới ${run}`);
    await panel.getByRole('button', { name: 'Lưu', exact: true }).click();
    await until(async () => (await teamNamed(b, x.team))?.description === `Mô tả mới ${run}`, 'B sees the description');
    await panel.locator('input[type=file]').first().setInputFiles({ name: 'anh-nhom.png', mimeType: 'image/png', buffer: PNG });
    await panel.getByRole('button', { name: 'Bỏ ảnh' }).waitFor();
    await until(async () => (await teamNamed(b, x.team))?.imageKey, 'B sees a picture');
    await teams(b);
    await teamList(b).getByRole('button', { name: x.team, exact: true }).locator('img').first().waitFor();
    // Members cannot change it.
    const r = await b.evaluate(async (id) => (await fetch(`/api/v1/teams/${id}/image`, { method: 'DELETE', headers: { 'X-BlueChat-Csrf': '1' } })).status, x.teamId);
    if (r < 400) throw new Error(`a member removed the picture (${r})`);
  } },
  { id: 'T-065', title: 'Nhãn trong nhóm', async check(x) {
    const { a, b, mb } = x;
    const panel = await manage(a, x.team);
    await panel.getByRole('button', { name: 'Nhãn mới' }).click();
    await panel.getByRole('textbox', { name: 'Tên nhãn' }).fill(`Trực ${run}`);
    const form = panel.getByRole('group', { name: 'Nhãn mới' });
    await form.getByRole('checkbox', { name: mb.displayName }).check();
    await form.getByRole('button', { name: 'Lưu', exact: true }).click();
    await panel.getByRole('button', { name: `Sửa nhãn Trực ${run}` }).waitFor();
    const tags = (await api(b, 'GET', `/api/v1/teams/${x.teamId}/tags`)).body.data;
    const tag = tags.find((t) => t.name === `Trực ${run}`);
    if (!tag?.members?.some?.((m) => m.userId === mb.userId) && !tag?.memberIds?.includes?.(mb.userId)) throw new Error(`B not in the tag: ${JSON.stringify(tag)}`);
    await panel.getByRole('button', { name: `Xoá nhãn Trực ${run}` }).click();
    await panel.getByRole('button', { name: `Sửa nhãn Trực ${run}` }).waitFor({ state: 'detached' });
  } },
  { id: 'T-066', title: 'Lưu trữ nhóm (chỉ đọc), khôi phục', async check(x) {
    const { a, b } = x;
    const panel = await manage(a, x.team);
    await panel.getByRole('button', { name: 'Lưu trữ nhóm' }).click();
    await teams(b);
    await teamList(b).getByText('NHÓM ĐÃ LƯU TRỮ').waitFor();
    const channel = (await teamNamed(b, x.team)).channels[0];
    const r = await api(b, 'POST', `/api/v1/teams/${x.teamId}/channels/${channel.id}/posts`, { clientMessageId: crypto.randomUUID(), subject: null, text: 'không được' });
    if (r.status < 400) throw new Error(`posted into an archived team (${r.status})`);
    // The team is open in the list; its first channel follows it.
    await teamList(b).getByRole('button', { name: new RegExp(`^${x.team}`) }).last().locator(`xpath=following::button[contains(normalize-space(), "${channel.name}")][1]`).click();
    await b.getByText('Nhóm đã lưu trữ: vẫn đọc được nhưng không đăng thêm được.').waitFor();
    const again = await manage(a, x.team);
    await again.getByRole('button', { name: 'Khôi phục nhóm' }).click();
    await until(async () => (await teamNamed(b, x.team))?.archived === false, 'restored');
  } },
  { id: 'T-067', title: 'Xoá nhóm', async check(x) {
    const { a, b } = x;
    const panel = await manage(a, x.team);
    a.once('dialog', (dialog) => dialog.accept());
    await panel.getByRole('button', { name: 'Xoá nhóm' }).click();
    await teamList(a).getByRole('button', { name: x.team, exact: true }).waitFor({ state: 'detached' });
    await until(async () => !(await teamNamed(b, x.team)), 'gone for B at once');
    // The rest made here go too (sample data stays tidy).
    for (const id of x.made.filter((id) => id !== x.teamId)) await api(a, 'DELETE', `/api/v1/teams/${id}`);
  } },
];

await runGroup('teams', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
