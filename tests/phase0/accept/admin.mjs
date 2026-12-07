// Acceptance group "admin" (docs/doi-chieu-teams.md 10.2: T-230 …) through the web app against BlueID dev, at both sizes.
// E is the organisation's admin (admin@acme.test); A owns a team with B; D is added by the admin.
//   PASSWORD=… node accept/admin.mjs
import { execFileSync } from 'node:child_process';
import { runGroup, signIn, api, base, until, fits } from './lib.mjs';
import { loginA, loginB, loginD, openChat, send } from './chat-lib.mjs';

const loginE = 'admin@acme.test';
const run = Date.now() % 100000;
const section = (page, name) => page.getByRole('region', { name, exact: true });
const messagesOf = async (page, id) => (await api(page, 'GET', `/api/v1/chats/${id}/messages`)).body?.data?.messages ?? [];
const teamOf = async (page, id) => ((await api(page, 'GET', '/api/v1/teams')).body.data ?? []).find((t) => t.id === id);

async function setup(size) {
  const [a, b, d, e] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginD, size), await signIn(loginE, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, md, me_] = [await me(a), await me(b), await me(d), await me(e)];
  const made = [];
  return { page: e, a, b, d, e, ma, mb, md, me: me_, size, made,
    close: async () => {
      for (const id of made) await api(e, 'DELETE', `/api/v1/admin/teams/${id}`).catch(() => undefined);
      // Test policies left by this group (theirs start "QT "; a deleted policy's people go back to the default).
      for (let type = 0; type < 10; type++) {
        for (const p of (await api(e, 'GET', `/api/v1/admin/policies?type=${type}`)).body?.data ?? []) {
          if (/^QT |^Nhắn tin hạn chế \d+ /.test(p.name)) await api(e, 'DELETE', `/api/v1/admin/policies/${p.id}`).catch(() => undefined);
        }
      }
      for (const p of [a, b, d, e]) await p.context().close();
    } };
}

/** The admin page itself never scrolls sideways (BUG-132): only a wide table, inside its own section. */
async function adminFits(e) {
  const { sw, cw } = await e.locator('.bc-admin').evaluate((el) => ({ sw: el.scrollWidth, cw: el.clientWidth }));
  if (sw > cw + 1) throw new Error(`the admin page scrolls sideways (${sw} > ${cw})`);
}
/** The admin page's teams section, filtered to one team; its row. */
async function adminTeam(e, name, view = 'Mọi nhóm') {
  await e.goto(`${base}/admin`);
  const teams = section(e, 'Nhóm');
  await teams.getByRole('heading', { name: 'Nhóm', exact: true }).waitFor();
  await teams.getByRole('combobox', { name: 'Hiện' }).selectOption({ label: view });
  await teams.getByRole('textbox', { name: 'Tìm nhóm' }).fill(name);
  const row = teams.locator('.bc-admin-list > li').filter({ has: e.getByText(name, { exact: true }) });
  await row.waitFor({ timeout: 20000 });
  return { teams, row };
}


/** The policies section on one type's tab. */
async function policiesTab(e, tab) {
  await e.goto(`${base}/admin`);
  const policies = section(e, 'Chính sách');
  await policies.getByRole('tab', { name: tab, exact: true }).click();
  await until(async () => (await policies.getByRole('tab', { name: tab, exact: true }).getAttribute('aria-selected')) === 'true', `${tab} tab`);
  return policies;
}
/** Makes a policy of the tab's type through its form: `settings` maps a setting's label to the option to choose. */
async function newPolicy(e, tab, name, settings) {
  const policies = await policiesTab(e, tab);
  await policies.getByRole('button', { name: 'Chính sách mới', exact: true }).click();
  const form = policies.getByRole('form', { name: 'Cài đặt chính sách' });
  await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(name);
  for (const [label, option] of Object.entries(settings)) await form.getByRole('combobox', { name: label, exact: true }).selectOption({ label: option });
  await form.getByRole('button', { name: 'Lưu', exact: true }).click();
  await form.waitFor({ state: 'detached' });
  const row = policies.locator('.bc-admin-list > li').filter({ has: e.getByText(name, { exact: true }) });
  await row.getByText('0 người được gán').waitFor();
  return { policies, row };
}
/** Assigns the policy on its row to one person, found by a search. */
async function assignPolicy(e, policies, row, name, person, email) {
  await row.getByRole('button', { name: 'Gán', exact: true }).click();
  const box = policies.getByRole('group', { name: `Gán ${name}` });
  await box.getByRole('textbox', { name: 'Người' }).fill(email);
  await box.getByRole('button', { name: new RegExp(`^${person}`) }).first().click();
  await box.getByRole('listitem').filter({ hasText: person }).waitFor();
  await box.getByRole('button', { name: 'Gán', exact: true }).click();
  await box.waitFor({ state: 'detached' });
  await row.getByText('1 người được gán').waitFor();
}
/** One person's effective policies: the row of a type. */
async function effectiveOf(e, policies, person, email, type) {
  const look = policies.getByRole('group', { name: 'Chính sách của một người' });
  await look.getByRole('textbox', { name: 'Người' }).fill(email);
  await look.getByRole('button', { name: new RegExp(`^${person}`) }).first().click();
  return look.getByRole('row').filter({ has: e.getByRole('cell', { name: type, exact: true }) });
}
/** Back to the default for that person, then the policy is deleted. */
async function dropPolicy(e, tab, name, person, email, type) {
  const policies = await policiesTab(e, tab);
  const row = await effectiveOf(e, policies, person, email, type);
  await row.getByText(name).waitFor();
  await row.getByRole('button', { name: 'Về mặc định' }).click();
  await row.getByText(name).waitFor({ state: 'detached' });
  const listed = policies.locator('.bc-admin-list > li').filter({ has: e.getByText(name, { exact: true }) });
  await listed.getByText('0 người được gán').waitFor();
  e.once('dialog', (dlg) => dlg.accept());
  await listed.getByRole('button', { name: 'Xoá', exact: true }).click();
  await listed.waitFor({ state: 'detached' });
}

const rows = [
  { id: 'T-230', title: 'Quản trị nhóm: tìm, nhóm không còn chủ, thành viên và chủ, kênh riêng, lưu trữ, xoá và khôi phục', shot: true, async check(x) {
    const { a, b, d, e, mb, md } = x;
    const name = `Quản trị nhóm ${run} ${x.size.name}`;
    const team = (await api(a, 'POST', '/api/v1/teams', { name, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
    x.made.push(team.id);
    const secret = `Riêng ${run}`;
    const made = await api(a, 'POST', `/api/v1/teams/${team.id}/channels`, { name: secret, type: 1, memberIds: [mb.userId] });
    if (made.status !== 200) throw new Error(`private channel: ${made.status}`);

    // Found by name, with its counts.
    let { teams, row } = await adminTeam(e, name);
    await row.getByText('2 thành viên, 1 chủ, 2 kênh').waitFor();
    await adminFits(e);

    // The last owner cannot be made a member: the team needs one.
    await row.getByRole('button', { name: 'Thành viên', exact: true }).click();
    const people = row.getByRole('group', { name: `Thành viên của ${name}` });
    await people.getByRole('combobox', { name: `Vai trò của ${x.ma.displayName}` }).selectOption({ label: 'Thành viên' });
    await teams.getByRole('alert').filter({ hasText: 'nhóm cần ít nhất một chủ nhóm' }).waitFor();
    // A's account goes away (stood in for here: their row in the team is removed, as when BlueID removes the person): the team has
    // no owner and is listed as such.
    execFileSync('docker', ['exec', 'bluechat-postgres-1', 'psql', '-U', 'bluechat', '-d', 'bluechat', '-tAc',
      `update team.team_members set deleted_at = now() where team_id = '${team.id}' and user_id = '${x.ma.userId}'`]);
    ({ teams, row } = await adminTeam(e, name, 'Nhóm không còn chủ'));
    await row.getByText('không có chủ').waitFor();
    await row.getByText('1 thành viên, 0 chủ, 2 kênh').waitFor();
    // D is made its owner from a search; B is taken out.
    await row.getByRole('button', { name: 'Thành viên', exact: true }).click();
    const people2 = row.getByRole('group', { name: `Thành viên của ${name}` });
    await people2.getByRole('textbox', { name: 'Thêm người' }).fill(md.displayName.split(' ').pop());
    await people2.getByRole('listitem').filter({ hasText: md.displayName }).getByRole('button', { name: 'làm chủ' }).click();
    // With an owner again it leaves the "ownerless" list.
    await row.waitFor({ state: 'detached' });
    ({ teams, row } = await adminTeam(e, name));
    await row.getByText('2 thành viên, 1 chủ, 2 kênh').waitFor();
    await row.getByRole('button', { name: 'Thành viên', exact: true }).click();
    const people3 = row.getByRole('group', { name: `Thành viên của ${name}` });
    await people3.getByRole('row').filter({ hasText: md.displayName }).getByRole('combobox').getByRole('option', { name: 'Chủ', selected: true }).waitFor({ state: 'attached' });
    await people3.getByRole('row').filter({ hasText: mb.displayName }).getByRole('button', { name: 'Gỡ' }).click();
    await people3.getByRole('row').filter({ hasText: mb.displayName }).waitFor({ state: 'detached' });
    await row.getByText('1 thành viên, 1 chủ, 2 kênh').waitFor();
    await adminFits(e);
    await until(async () => (await teamOf(d, team.id))?.myRole === 0, 'D owns the team');
    await until(async () => !(await teamOf(b, team.id)), 'B is out of the team');

    // Channels: the private one shows as such with its own people; renamed, deleted, restored.
    await row.getByRole('button', { name: 'Kênh', exact: true }).click();
    const channels = row.getByRole('group', { name: `Kênh của ${name}` });
    const privateRow = channels.getByRole('row').filter({ hasText: secret });
    await privateRow.getByText('Riêng', { exact: true }).waitFor();
    if (await channels.getByRole('row').filter({ hasText: 'Chung' }).getByRole('button', { name: 'Xoá' }).count()) throw new Error('the General channel can be deleted');
    // The private channel's own people, from outside it (B left it with the team): D, of the team, is added, made an owner, taken out.
    if (await channels.getByRole('row').filter({ hasText: 'Chung' }).getByRole('button', { name: 'Người', exact: true }).count()) throw new Error('a standard channel has people of its own');
    await privateRow.getByText('1 người, 1 chủ').waitFor();
    await privateRow.getByRole('button', { name: 'Người', exact: true }).click();
    const inside = channels.getByRole('group', { name: `Người trong kênh ${secret}` });
    if (await inside.getByRole('row').filter({ hasText: mb.displayName }).count()) throw new Error('B is still in the private channel after leaving the team');
    await inside.getByRole('textbox', { name: 'Thêm người' }).fill(md.displayName.split(' ').pop());
    await inside.getByRole('listitem').filter({ hasText: md.displayName }).getByRole('button', { name: 'làm thành viên' }).click();
    await inside.getByRole('row').filter({ hasText: md.displayName }).waitFor();
    await inside.getByRole('combobox', { name: `Vai trò của ${md.displayName}` }).selectOption({ label: 'Chủ' });
    await privateRow.getByText('2 người, 2 chủ').waitFor();
    const privateOf = async (page) => (await teamOf(page, team.id))?.channels?.some((c) => c.name === secret);
    await until(privateOf.bind(null, d), 'D is in the private channel');
    await adminFits(e);
    await inside.getByRole('row').filter({ hasText: md.displayName }).getByRole('button', { name: 'Gỡ' }).click();
    await inside.getByRole('row').filter({ hasText: md.displayName }).waitFor({ state: 'detached' });
    await until(async () => !(await privateOf(d)), 'D is out of the private channel');
    await privateRow.getByRole('button', { name: 'Người', exact: true }).click();
    const renamed = `${secret} mới`;
    e.once('dialog', (dlg) => dlg.accept(renamed));
    await privateRow.getByRole('button', { name: 'Đổi tên' }).click();
    const renamedRow = channels.getByRole('row').filter({ hasText: renamed });
    await renamedRow.waitFor();
    e.once('dialog', (dlg) => dlg.accept());
    await renamedRow.getByRole('button', { name: 'Xoá' }).click();
    await renamedRow.getByText('đã xoá').waitFor();
    await renamedRow.getByRole('button', { name: 'Khôi phục' }).click();
    await renamedRow.getByRole('button', { name: 'Đổi tên' }).waitFor();
    await adminFits(e);

    // Archived: A sees it read-only; back again.
    await row.getByRole('button', { name: 'Lưu trữ', exact: true }).click();
    await row.getByText('đã lưu trữ').waitFor();
    await until(async () => (await teamOf(d, team.id))?.archived === true, 'D sees the team archived');
    await row.getByRole('button', { name: 'Bỏ lưu trữ' }).click();
    await row.getByText('đã lưu trữ').waitFor({ state: 'detached' });

    // Deleted: gone for its people, listed under "deleted" for 30 days, restored from there.
    e.once('dialog', (dlg) => dlg.accept());
    await row.locator('.bc-admin-actions').getByRole('button', { name: 'Xoá', exact: true }).click();
    await row.waitFor({ state: 'detached' });
    await until(async () => !(await teamOf(d, team.id)), 'the team is gone for D');
    ({ teams, row } = await adminTeam(e, name, 'Đã xoá trong 30 ngày qua'));
    await row.getByRole('button', { name: 'Khôi phục' }).click();
    await row.waitFor({ state: 'detached' });
    await until(async () => !!(await teamOf(d, team.id)), 'the team is back for D');
    await adminFits(e);
  } },
  { id: 'T-231', title: 'Chính sách nhắn tin: tạo, gán cho một người, chat theo đó (không sửa/xoá tin, không tin khẩn), về mặc định', shot: true, async check(x) {
    const { b, e, mb, ma, md, size } = x;
    const name = `QT nhắn tin ${run} ${size.name}`;
    const chatTitle = `Chính sách nhắn tin ${run} ${size.name}`;
    const chat = (await api(b, 'POST', '/api/v1/chats/group', { title: chatTitle, participantIds: [ma.userId, md.userId] })).body.data.id;
    const { policies, row } = await newPolicy(e, 'Nhắn tin', name, { 'Sửa tin đã gửi': 'Tắt', 'Xoá tin đã gửi': 'Tắt', 'Tin khẩn': 'Tắt' });
    await adminFits(e);
    await assignPolicy(e, policies, row, name, mb.displayName, loginB);
    (await effectiveOf(e, policies, mb.displayName, loginB, 'Nhắn tin')).getByText(name).waitFor();
    await adminFits(e);

    // B's chat follows it: their message has neither edit nor delete; the priority has no "urgent".
    const text = `theo chính sách ${run}`;
    await b.goto(`${base}/chat`);
    await openChat(b, size, chatTitle);
    await send(b, text);
    const mine = b.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
    await mine.hover();
    await mine.locator('.bc-chat-actions').waitFor();
    for (const label of ['Sửa tin nhắn', 'Xoá tin nhắn']) if (await mine.getByRole('button', { name: label, exact: true }).count()) throw new Error(`${label} offered against the policy`);
    const priority = b.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('combobox', { name: 'Mức ưu tiên' });
    if (await priority.count() && await priority.getByRole('option', { name: 'Khẩn' }).count()) throw new Error('urgent offered against the policy');
    const sent = (await messagesOf(b, chat)).find((m) => m.bodyText?.includes(text));
    const edit = await api(b, 'PUT', `/api/v1/chats/${chat}/messages/${sent.id}`, { text: `${text} sửa` });
    if (edit.status !== 403) throw new Error(`the API let B edit (${edit.status})`);

    // Back to the default: B edits again.
    await dropPolicy(e, 'Nhắn tin', name, mb.displayName, loginB, 'Nhắn tin');
    await b.reload();
    await openChat(b, size, chatTitle);
    const again = b.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
    await until(async () => { await again.hover(); return (await again.getByRole('button', { name: 'Sửa tin nhắn', exact: true }).count()) > 0; }, 'edit offered again', 20000);
  } },
];

await runGroup('admin', setup, rows, { only: process.env.ONLY });
