// Acceptance group "admin" (docs/doi-chieu-teams.md 10.2: T-230 …) through the web app against BlueID dev, at both sizes.
// E is the organisation's admin (admin@acme.test); A owns a team with B; D is added by the admin.
//   PASSWORD=… node accept/admin.mjs
import { execFileSync } from 'node:child_process';
import { runGroup, signIn, api, base, until, fits } from './lib.mjs';
import { loginA, loginB, loginD } from './chat-lib.mjs';

const loginE = 'admin@acme.test';
const run = Date.now() % 100000;
const section = (page, name) => page.getByRole('region', { name, exact: true });
const teamOf = async (page, id) => ((await api(page, 'GET', '/api/v1/teams')).body.data ?? []).find((t) => t.id === id);

async function setup(size) {
  const [a, b, d, e] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginD, size), await signIn(loginE, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, md, me_] = [await me(a), await me(b), await me(d), await me(e)];
  const made = [];
  return { page: e, a, b, d, e, ma, mb, md, me: me_, size, made,
    close: async () => {
      for (const id of made) await api(e, 'DELETE', `/api/v1/admin/teams/${id}`).catch(() => undefined);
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
];

await runGroup('admin', setup, rows, { only: process.env.ONLY });
