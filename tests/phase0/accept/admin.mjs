// Acceptance group "admin" (docs/doi-chieu-teams.md 10.2: T-230 …) through the web app against BlueID dev, at both sizes.
// E is the organisation's admin (admin@acme.test); A owns a team with B; D is added by the admin.
//   PASSWORD=… node accept/admin.mjs
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { runGroup, signIn, api, base, until, fits, launch, inVietnamese } from './lib.mjs';
import { loginA, loginB, loginD, allTools, openChat, send, showActions, teamTool, toList } from './chat-lib.mjs';

const loginE = 'admin@acme.test';
const run = Date.now() % 100000;
const section = (page, name) => page.getByRole('region', { name, exact: true });
const messagesOf = async (page, id) => (await api(page, 'GET', `/api/v1/chats/${id}/messages`)).body?.data?.messages ?? [];
/** One person's chat messages in the usage report over the last 7 days. */
const usageOf = async (e, userId) => {
  const to = new Date(); const from = new Date(to.getTime() - 7 * 86400000);
  const r = (await api(e, 'GET', `/api/v1/admin/reports/usage?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`)).body.data;
  return r.people.find((p) => p.userId === userId)?.chatMessages ?? 0;
};
const teamOf = async (page, id) => ((await api(page, 'GET', '/api/v1/teams')).body.data ?? []).find((t) => t.id === id);

async function setup(size) {
  const [a, b, d, e] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginD, size), await signIn(loginE, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, md, me_] = [await me(a), await me(b), await me(d), await me(e)];
  const made = [];
  const x = { page: e, a, b, d, e, ma, mb, md, me: me_, size, made,
    close: async () => {
      for (const id of made) await api(e, 'DELETE', `/api/v1/admin/teams/${id}`).catch(() => undefined);
      // Test policies left by this group (theirs start "QT "; a deleted policy's people go back to the default).
      for (let type = 0; type < 10; type++) {
        for (const p of (await api(e, 'GET', `/api/v1/admin/policies?type=${type}`)).body?.data ?? []) {
          if (/^QT |^Nhắn tin hạn chế \d+ /.test(p.name)) await api(e, 'DELETE', `/api/v1/admin/policies/${p.id}`).catch(() => undefined);
        }
      }
      if (x.guest) await x.guest.context().close();
      for (const p of [a, b, d, e]) await p.context().close();
    } };
  return x;
}

/** BlueID dev's mail (Mailpit): invitations and guests' one-time codes. */
const mailpit = 'http://127.0.0.1:54025/api/v1';
const mailsTo = async (to) => (await (await fetch(`${mailpit}/search?query=${encodeURIComponent(`to:${to}`)}`)).json()).messages ?? [];
const mailText = async (id) => (await (await fetch(`${mailpit}/message/${id}`)).json()).Text;
/** A code mailed to the address after `seen` (BlueID: 6 digits, 10 minutes, 5 an hour per address). */
async function codeFor(to, seen, timeout = 20000) {
  let code = null;
  await until(async () => {
    const m = (await mailsTo(to)).find((x) => !seen.has(x.ID) && /\d{6}/.test(x.Subject));
    if (m) code = /(\d{6})/.exec(m.Subject)[1];
    return code !== null;
  }, `a code mailed to ${to}`, timeout).catch(() => undefined);
  return code;
}
/** A guest signs in to BlueChat with a code mailed to them; the first time they accept the invitation the same way. */
async function guestSignIn(email, size) {
  const context = await (await launch()).newContext({ viewport: { width: size.width, height: size.height }, deviceScaleFactor: 1,
    hasTouch: size.width < 600, isMobile: size.width < 600, ignoreHTTPSErrors: true, locale: 'vi-VN' });
  const page = await context.newPage();
  const seen = new Set((await mailsTo(email)).map((m) => m.ID));
  await page.goto(base);
  await page.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).click();
  await page.waitForURL((url) => url.origin !== new URL(base).origin, { timeout: 30000 });
  // BlueID's own pages may be in English for a guest, whatever was chosen on the page before.
  await page.locator('#login-guest').click();
  await page.getByRole('textbox', { name: /^(Địa chỉ email|E-mail address)$/i }).fill(email);
  await page.getByRole('button', { name: /^(Gửi mã|Send code)$/i }).click();
  let code = await codeFor(email, seen);
  if (code) {
    await page.getByRole('textbox', { name: /^(Mã|Code)$/i }).fill(code);
    await page.getByRole('button', { name: /^(Đăng nhập|Sign in)$/i }).click();
  } else {
    // Not accepted yet: the invitation's link, a code, then BlueChat with the session that made.
    let link = null;
    for (const m of await mailsTo(email)) link ??= /https:\/\/\S+\/invite\?token=\S+/.exec(await mailText(m.ID))?.[0] ?? null;
    if (!link) throw new Error(`no invitation for ${email}`);
    for (const m of await mailsTo(email)) seen.add(m.ID);
    await page.goto(link);
    await page.getByRole('button', { name: /^(Gửi mã|Send code)$/i }).click();
    code = await codeFor(email, seen);
    if (!code) throw new Error(`no code for ${email}`);
    await page.getByRole('textbox', { name: /^(Mã|Code)$/i }).fill(code);
    await page.getByRole('button', { name: /^(Chấp nhận lời mời|Accept[a-z ]*)$/i }).click();
    await page.waitForLoadState();
    await page.goto(base);
    await page.getByRole('button', { name: /^(Sign in with BlueID|Đăng nhập bằng BlueID)$/ }).click();
  }
  await page.waitForURL((url) => url.origin === new URL(base).origin && !url.pathname.startsWith('/signin'), { timeout: 30000 });
  await page.getByRole('navigation').first().waitFor({ timeout: 30000 });
  return inVietnamese(page);
}

/** The admin page itself never scrolls sideways (BUG-132): only a wide table, inside its own section. */
async function adminFits(e) {
  const { sw, cw } = await e.locator('.bc-admin').evaluate((el) => ({ sw: el.scrollWidth, cw: el.clientWidth }));
  if (sw > cw + 1) throw new Error(`the admin page scrolls sideways (${sw} > ${cw})`);
}
/** The admin page's teams section, filtered to one team; its row. */
async function adminTeam(e, name, view = 'Mọi nhóm') {
  await e.goto(`${base}/admin?s=all`);
  const teams = section(e, 'Nhóm');
  await teams.getByRole('heading', { name: 'Nhóm', exact: true }).waitFor();
  await teams.getByRole('combobox', { name: 'Hiện' }).selectOption({ label: view });
  await teams.getByRole('textbox', { name: 'Tìm nhóm' }).fill(name);
  // The team's row and, when open, the panel under it.
  const row = teams.locator('.bc-admin-table-scroll > table > tbody').filter({ hasText: name });
  await row.waitFor({ timeout: 20000 });
  return { teams, row };
}
/** The row's counts: people, owners, and channels of the three kinds. */
async function counts(row, members, owners, channels) {
  await until(async () => {
    const [, standard, secret, shared, people, heads] = (await row.locator(':scope > tr').first().locator(':scope > td').allInnerTexts()).map((v) => /không có chủ/.test(v) ? 0 : Number(v.trim()));
    return people === members && heads === owners && standard + secret + shared === channels;
  }, `${members} people, ${owners} owners, ${channels} channels`);
}


/** Whether the account menu offers "Góp ý" (closes the menu again). */
async function feedbackOffered(page) {
  await page.getByRole('button', { name: /^Menu tài khoản/ }).click();
  await page.getByRole('menuitem').first().waitFor();
  const offered = await page.getByRole('menuitem', { name: 'Góp ý', exact: true }).count() > 0;
  await page.keyboard.press('Escape');
  await page.getByRole('menuitem').first().waitFor({ state: 'hidden' }).catch(() => undefined);
  return offered;
}

/** The policies section on one type's tab. */
async function policiesTab(e, tab) {
  await e.goto(`${base}/admin?s=all`);
  const policies = section(e, 'Chính sách');
  await policies.getByRole('tab', { name: tab, exact: true }).click();
  await until(async () => (await policies.getByRole('tab', { name: tab, exact: true }).getAttribute('aria-selected')) === 'true', `${tab} tab`);
  return policies;
}
const policyTypes = { 'Nhắn tin': 0, 'Cuộc họp': 1, 'Cuộc gọi': 2, 'Webinar và họp toàn thể': 3, 'Ứng dụng': 4, 'Thiết lập ứng dụng': 5, 'Truy cập của khách': 6, 'Nhóm': 8 };
/** The first policy of a type becomes the organisation's default (and cannot be deleted): a test policy must never be it, so an empty
 * "Global" (the platform's values, as before) becomes the default first; it is the organisation's, not the test's. */
async function ensureDefault(e, tab) {
  const existing = (await api(e, 'GET', `/api/v1/admin/policies?type=${policyTypes[tab]}`)).body?.data ?? [];
  if (existing.some((p) => p.isDefault)) return;
  const made = await api(e, 'POST', '/api/v1/admin/policies', { type: policyTypes[tab], name: 'Global', settings: {} });
  if (made.status !== 200 || !made.body.data.isDefault) throw new Error(`could not make a default ${tab} policy (${made.status})`);
}
/** Makes a policy of the tab's type through its form: `settings` maps a setting's label to the option to choose. */
async function newPolicy(e, tab, name, settings) {
  await ensureDefault(e, tab);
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
    await counts(row, 2, 1, 2);
    await adminFits(e);

    // The last owner cannot be made a member: the team needs one.
    await row.getByRole('button', { name: 'Thành viên', exact: true }).click();
    const people = row.getByRole('group', { name: `Thành viên của ${name}` });
    await people.getByRole('combobox', { name: `Vai trò của ${x.ma.displayName}` }).selectOption({ label: 'Thành viên' });
    await teams.getByRole('alert').filter({ hasText: 'nhóm cần ít nhất một chủ nhóm' }).waitFor();
    // A's account goes away (stood in for here: their row in the team is removed, as when BlueID removes the person): the team has
    // no owner and is listed as such.
    execFileSync('docker', ['exec', 'bluechat-postgres-1', 'psql', '-U', 'bluechat', '-d', process.env.DB ?? 'bluechat', '-tAc',
      `update team.team_members set deleted_at = now() where team_id = '${team.id}' and user_id = '${x.ma.userId}'`]);
    ({ teams, row } = await adminTeam(e, name, 'Nhóm không còn chủ'));
    await counts(row, 1, 0, 2);
    // D is made its owner from a search; B is taken out.
    await row.getByRole('button', { name: 'Thành viên', exact: true }).click();
    const people2 = row.getByRole('group', { name: `Thành viên của ${name}` });
    await people2.getByRole('textbox', { name: 'Thêm người' }).fill(md.displayName.split(' ').pop());
    await people2.getByRole('listitem').filter({ hasText: md.displayName }).getByRole('button', { name: 'làm chủ' }).click();
    // With an owner again it leaves the "ownerless" list.
    await row.waitFor({ state: 'detached' });
    ({ teams, row } = await adminTeam(e, name));
    await counts(row, 2, 1, 2);
    await row.getByRole('button', { name: 'Thành viên', exact: true }).click();
    const people3 = row.getByRole('group', { name: `Thành viên của ${name}` });
    await people3.getByRole('row').filter({ hasText: md.displayName }).getByRole('combobox').getByRole('option', { name: 'Chủ', selected: true }).waitFor({ state: 'attached' });
    await people3.getByRole('row').filter({ hasText: mb.displayName }).getByRole('button', { name: 'Gỡ' }).click();
    await people3.getByRole('row').filter({ hasText: mb.displayName }).waitFor({ state: 'detached' });
    await counts(row, 1, 1, 2);
    await adminFits(e);
    await until(async () => (await teamOf(d, team.id))?.myRole === 0, 'D owns the team');
    await until(async () => !(await teamOf(b, team.id)), 'B is out of the team');

    // Channels: the private one shows as such with its own people; renamed, deleted, restored.
    await row.getByRole('button', { name: 'Kênh', exact: true }).click();
    const channels = row.getByRole('group', { name: `Kênh của ${name}` });
    const privateRow = channels.getByRole('row').filter({ hasText: secret });
    await privateRow.getByText('Riêng tư', { exact: true }).waitFor();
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
    await row.locator('.bc-admin-actions').first().getByRole('button', { name: 'Xoá', exact: true }).click();
    await row.waitFor({ state: 'detached' });
    await until(async () => !(await teamOf(d, team.id)), 'the team is gone for D');
    ({ teams, row } = await adminTeam(e, name, 'Đã xoá trong 30 ngày qua'));
    await row.getByRole('button', { name: 'Khôi phục' }).click();
    await row.waitFor({ state: 'detached' });
    await until(async () => !!(await teamOf(d, team.id)), 'the team is back for D');
    await adminFits(e);
  } },
  { id: 'T-231', title: 'Chính sách nhắn tin: tạo, gán cho một người, chat theo đó (không sửa/xoá tin, không tin khẩn, không góp ý), về mặc định', shot: true, async check(x) {
    const { b, e, mb, ma, md, size } = x;
    const name = `QT nhắn tin ${run} ${size.name}`;
    const chatTitle = `Chính sách nhắn tin ${run} ${size.name}`;
    const chat = (await api(b, 'POST', '/api/v1/chats/group', { title: chatTitle, participantIds: [ma.userId, md.userId] })).body.data.id;
    const { policies, row } = await newPolicy(e, 'Nhắn tin', name, { 'Sửa tin đã gửi': 'Tắt', 'Xoá tin đã gửi': 'Tắt', 'Tin khẩn': 'Tắt', 'Gửi góp ý cho quản trị viên': 'Tắt' });
    await adminFits(e);
    await assignPolicy(e, policies, row, name, mb.displayName, mb.email);
    (await effectiveOf(e, policies, mb.displayName, mb.email, 'Nhắn tin')).getByText(name).waitFor();
    await adminFits(e);

    // B's chat follows it: their message has neither edit nor delete; the priority has no "urgent".
    const text = `theo chính sách ${run}`;
    await b.goto(`${base}/chat`);
    await openChat(b, size, chatTitle);
    await send(b, text);
    const mine = b.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
    await showActions(mine);
    for (const label of ['Sửa tin nhắn', 'Xoá tin nhắn']) if (await mine.getByRole('button', { name: label, exact: true }).count()) throw new Error(`${label} offered against the policy`);
    const priority = b.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('combobox', { name: 'Mức ưu tiên' });
    if (await priority.count() && await priority.getByRole('option', { name: 'Khẩn' }).count()) throw new Error('urgent offered against the policy');
    const sent = (await messagesOf(b, chat)).find((m) => m.bodyText?.includes(text));
    const edit = await api(b, 'PUT', `/api/v1/chats/${chat}/messages/${sent.id}`, { text: `${text} sửa` });
    if (edit.status !== 403) throw new Error(`the API let B edit (${edit.status})`);
    // No feedback to the administrators either (P-CHAT-14): the account menu has no "Góp ý" and the API refuses.
    if (await feedbackOffered(b)) throw new Error('feedback offered against the policy');
    const feedback = await api(b, 'POST', '/api/v1/me/feedback', { kind: 1, rating: null, text: `chính sách ${run}`, area: 'chat', platform: 'web', appVersion: null, contactAllowed: false });
    if (feedback.status !== 403) throw new Error(`the API took feedback against the policy (${feedback.status})`);

    // Back to the default: B edits again.
    await dropPolicy(e, 'Nhắn tin', name, mb.displayName, mb.email, 'Nhắn tin');
    await b.reload();
    await openChat(b, size, chatTitle);
    const again = b.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
    await until(async () => { await showActions(again); return (await again.getByRole('button', { name: 'Sửa tin nhắn', exact: true }).count()) > 0; }, 'edit offered again', 20000);
    if (!await feedbackOffered(b)) throw new Error('feedback not offered again');
  } },
  { id: 'T-232', title: 'Chính sách cuộc họp: không họp ngay, không lên lịch họp riêng (chỉ họp trong kênh), không ghi hình; về mặc định', shot: true, async check(x) {
    const { a, b, e, mb, size, made } = x;
    const name = `QT họp ${run} ${size.name}`;
    const team = (await api(a, 'POST', '/api/v1/teams', { name: `Nhóm chính sách họp ${run} ${size.name}`, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
    made.push(team.id);
    const channelId = ((await api(a, 'GET', `/api/v1/teams/${team.id}`)).body.data.channels ?? []).find((c) => c.name === 'Chung').id;
    const { policies, row } = await newPolicy(e, 'Cuộc họp', name, { 'Họp ngay trong kênh': 'Tắt', 'Lên lịch cuộc họp riêng': 'Tắt', 'Ghi hình cuộc họp': 'Tắt' });
    await adminFits(e);
    await assignPolicy(e, policies, row, name, mb.displayName, mb.email);
    (await effectiveOf(e, policies, mb.displayName, mb.email, 'Cuộc họp')).getByText(name).waitFor();

    // B's channel has no "Meet now"; the server refuses it anyway.
    const openChannel = async () => {
      await b.goto(`${base}/teams?team=${team.id}&channel=${channelId}`);
      const region = b.getByRole('region', { name: 'Chung', exact: true });
      await region.getByRole('heading', { name: 'Chung', exact: true }).waitFor();
      return region;
    };
    let region = await openChannel();
    await region.getByRole('tab').first().waitFor();
    if (await region.getByRole('button', { name: 'Họp ngay', exact: true }).count()) throw new Error('meet now offered against the policy');
    const meetNow = await api(b, 'POST', `/api/v1/teams/${team.id}/channels/${channelId}/meet-now`, { title: null, video: true });
    if (meetNow.status !== 403) throw new Error(`the API let B meet now (${meetNow.status})`);
    // A new meeting goes in a channel: "no channel" is not a choice, and the channel is chosen.
    await b.goto(`${base}/calendar`);
    await b.getByRole('button', { name: 'Cuộc họp mới' }).click();
    const dialog = b.getByRole('dialog');
    const where = dialog.getByRole('combobox', { name: 'Thêm kênh' });
    await until(async () => (await where.inputValue()) !== '', 'a channel chosen');
    if (await where.getByRole('option', { name: 'Không có kênh', exact: true }).count()) throw new Error('a private meeting offered against the policy');
    await fits(b);
    await dialog.getByRole('button', { name: 'Huỷ' }).click();

    // Back to the default: meet now and private meetings again.
    await dropPolicy(e, 'Cuộc họp', name, mb.displayName, mb.email, 'Cuộc họp');
    region = await openChannel();
    await region.getByRole('button', { name: 'Họp ngay', exact: true }).waitFor();
  } },
  { id: 'T-233', title: 'Chính sách cuộc gọi: tắt gọi điện (không có nút gọi, danh bạ gọi nhanh), người dùng tự chọn báo bận trong Cài đặt; về mặc định', shot: true, async check(x) {
    const { a, b, e, ma, mb, size } = x;
    const name = `QT gọi ${run} ${size.name}`;
    const chat = (await api(b, 'POST', '/api/v1/chats/direct', { userId: ma.userId })).body.data.id;
    const { policies, row } = await newPolicy(e, 'Cuộc gọi', name, { 'Gọi điện': 'Tắt' });
    await adminFits(e);
    await assignPolicy(e, policies, row, name, mb.displayName, mb.email);
    (await effectiveOf(e, policies, mb.displayName, mb.email, 'Cuộc gọi')).getByText(name).waitFor();

    // B's chat with A offers no call, nor does the Calls page; the server refuses one anyway.
    await b.goto(`${base}/chat?c=${chat}`);
    await b.getByRole('form', { name: 'Soạn tin nhắn' }).waitFor();
    for (const label of ['Gọi thoại', 'Gọi video']) if (await b.getByRole('button', { name: label, exact: true }).count()) throw new Error(`${label} offered against the policy`);
    await b.goto(`${base}/calls`);
    await b.getByRole('heading', { level: 1 }).waitFor();
    if (await b.getByRole('region', { name: 'Quay số nhanh' }).count()) throw new Error('speed dial offered against the policy');
    await fits(b);
    const start = await api(b, 'POST', `/api/v1/chats/${chat}/calls`, { video: false });
    if (start.status !== 403) throw new Error(`the API let B call (${start.status})`);

    // A policy that lets people choose: B finds "when I am in a call" in Settings.
    await dropPolicy(e, 'Cuộc gọi', name, mb.displayName, mb.email, 'Cuộc gọi');
    const own = `QT gọi tự chọn ${run} ${size.name}`;
    const made = await newPolicy(e, 'Cuộc gọi', own, { 'Báo bận khi đang trong cuộc gọi': 'Mỗi người tự chọn' });
    await assignPolicy(e, made.policies, made.row, own, mb.displayName, mb.email);
    await b.goto(`${base}/settings#calls`);
    await b.getByLabel('Khi tôi đang trong cuộc gọi').waitFor();
    await fits(b);
    await dropPolicy(e, 'Cuộc gọi', own, mb.displayName, mb.email, 'Cuộc gọi');
    await b.goto(`${base}/chat?c=${chat}`);
    await b.getByRole('button', { name: 'Gọi thoại', exact: true }).waitFor();
  } },
  { id: 'T-234', title: 'Chính sách webinar và town hall: không tổ chức webinar, town hall chỉ trong tổ chức (không có lựa chọn công khai); về mặc định', shot: true, async check(x) {
    const { b, e, mb, size } = x;
    const name = `QT sự kiện ${run} ${size.name}`;
    const { policies, row } = await newPolicy(e, 'Webinar và họp toàn thể', name, { 'Tổ chức webinar': 'Tắt', 'Ai được xem buổi họp toàn thể': 'Chỉ tổ chức của tôi' });
    await adminFits(e);
    await assignPolicy(e, policies, row, name, mb.displayName, mb.email);
    const calendar = async () => {
      await b.goto(`${base}/calendar`);
      await b.getByRole('button', { name: 'Thêm công cụ lịch' }).click(); // T-948
      await b.getByRole('button', { name: 'Họp toàn thể mới', exact: true }).waitFor();
    };
    await calendar();
    if (await b.getByRole('button', { name: 'Webinar mới', exact: true }).count()) throw new Error('a new webinar offered against the policy');
    // A town hall, kept to the organisation: anyone-with-the-link is not a choice.
    await b.getByRole('button', { name: 'Họp toàn thể mới', exact: true }).click();
    const dialog = b.getByRole('dialog', { name: 'Họp toàn thể mới' });
    await dialog.getByRole('radio', { name: 'Chỉ người trong tổ chức' }).waitFor();
    const open = dialog.getByRole('radio', { name: 'Cả người không có tài khoản' });
    if (await open.count() && await open.isEnabled()) throw new Error('a public town hall offered against the policy');
    await fits(b);
    await dialog.getByRole('button', { name: 'Huỷ' }).click();
    // The server refuses both anyway.
    const when = { startAt: new Date(Date.now() + 86400000).toISOString(), endAt: new Date(Date.now() + 90000000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh' };
    const webinar = await api(b, 'POST', '/api/v1/webinars', { title: `Không được ${run}`, descriptionHtml: null, ...when, presenterIds: [],
      settings: { public: false, capacity: null, waitlist: false, requireApproval: false, registrationOpen: true, questions: [] } });
    if (webinar.status !== 403) throw new Error(`the API let B hold a webinar (${webinar.status})`);
    const hall = await api(b, 'POST', '/api/v1/townhalls', { title: `Không được ${run}`, descriptionHtml: null, ...when, presenterIds: [], public: true });
    if (hall.status !== 403) throw new Error(`the API let B hold a public town hall (${hall.status})`);

    // Back to the default: both again.
    await dropPolicy(e, 'Webinar và họp toàn thể', name, mb.displayName, mb.email, 'Webinar và họp toàn thể');
    await calendar();
    await b.getByRole('button', { name: 'Webinar mới', exact: true }).waitFor();
    await b.getByRole('button', { name: 'Họp toàn thể mới', exact: true }).click();
    await b.getByRole('dialog', { name: 'Họp toàn thể mới' }).getByRole('radio', { name: 'Cả người không có tài khoản' }).waitFor();
    await b.getByRole('dialog', { name: 'Họp toàn thể mới' }).getByRole('button', { name: 'Huỷ' }).click();
  } },
  { id: 'T-235', title: 'Chính sách nhóm: không tạo nhóm, không tạo kênh riêng hay kênh chia sẻ (không có các lựa chọn đó); về mặc định', shot: true, async check(x) {
    const { b, e, mb, size, made } = x;
    const name = `QT nhóm ${run} ${size.name}`;
    // B owns a team made before the policy.
    const teamName = `Nhóm của B ${run} ${size.name}`;
    const team = (await api(b, 'POST', '/api/v1/teams', { name: teamName, firstChannelName: 'Chung', memberIds: [] })).body.data;
    made.push(team.id);
    const { policies, row } = await newPolicy(e, 'Nhóm', name, { 'Tạo nhóm': 'Tắt', 'Tạo kênh riêng tư': 'Tắt', 'Tạo kênh chia sẻ': 'Tắt' });
    await adminFits(e);
    await assignPolicy(e, policies, row, name, mb.displayName, mb.email);
    const teamList = b.getByRole('complementary', { name: 'Nhóm và kênh' });
    // Whether "Create a team" is offered, on the list (a phone shows the new channel's panel in its place), then a new channel.
    const newChannel = async (createOffered) => {
      await b.goto(`${base}/teams`);
      const addChannel = teamList.getByRole('button', { name: `Thêm kênh vào ${teamName}` });
      await addChannel.waitFor({ state: 'attached' });
      const create = teamList.getByRole('button', { name: 'Tạo nhóm', exact: true });
      if (createOffered) await create.waitFor();
      else if (await create.count()) throw new Error('creating a team offered against the policy');
      await teamTool(b, teamName, `Thêm kênh vào ${teamName}`);
      const panel = b.getByRole('region', { name: 'Kênh mới' });
      await panel.getByRole('textbox', { name: 'Tên kênh' }).waitFor();
      return panel;
    };
    // No "Create a team"; a new channel is a standard one only.
    let panel = await newChannel(false);
    for (const kind of ['Riêng tư', 'Chia sẻ']) {
      if (await panel.getByRole('radio', { name: new RegExp(`^${kind}`) }).count()) throw new Error(`a ${kind} channel offered against the policy`);
    }
    await fits(b);
    // The server refuses them anyway.
    const made2 = await api(b, 'POST', '/api/v1/teams', { name: `Không được ${run}`, firstChannelName: 'Chung', memberIds: [] });
    if (made2.status !== 403) throw new Error(`the API let B create a team (${made2.status})`);
    const privateChannel = await api(b, 'POST', `/api/v1/teams/${team.id}/channels`, { name: `Riêng ${run}`, type: 1, memberIds: [] });
    if (privateChannel.status !== 403) throw new Error(`the API let B create a private channel (${privateChannel.status})`);

    // Back to the default: all of them again.
    await dropPolicy(e, 'Nhóm', name, mb.displayName, mb.email, 'Nhóm');
    panel = await newChannel(true);
    await panel.getByRole('radio', { name: /^Riêng tư/ }).waitFor();
    await panel.getByRole('radio', { name: /^Chia sẻ/ }).waitFor();
  } },
  { id: 'T-237', title: 'Chính sách ứng dụng: tổ chức ghim và sắp thanh ứng dụng, người dùng ghim thêm trong Cài đặt, chặn một ứng dụng; về mặc định', shot: true, async check(x) {
    const { a, b, e, ma, mb, size } = x;
    const setupName = `QT thanh ứng dụng ${run} ${size.name}`;
    const blockName = `QT chặn ứng dụng ${run} ${size.name}`;
    // The app bar: chat, calendar, activity in that order; people may pin their own.
    await ensureDefault(e, 'Thiết lập ứng dụng');
    const policies = await policiesTab(e, 'Thiết lập ứng dụng');
    await policies.getByRole('button', { name: 'Chính sách mới', exact: true }).click();
    const form = policies.getByRole('form', { name: 'Cài đặt chính sách' });
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(setupName);
    const order = form.getByRole('group', { name: 'Ứng dụng ghim trên thanh ứng dụng (theo thứ tự này)' });
    for (const app of ['Trò chuyện', 'Lịch', 'Hoạt động']) await order.getByRole('checkbox', { name: app, exact: true }).check();
    // Moved: activity first.
    await order.getByRole('button', { name: 'Đưa Hoạt động lên' }).click();
    await order.getByRole('button', { name: 'Đưa Hoạt động lên' }).click();
    await form.getByRole('combobox', { name: 'Người dùng tự ghim ứng dụng', exact: true }).selectOption({ label: 'Bật' });
    await adminFits(e);
    await form.getByRole('button', { name: 'Lưu', exact: true }).click();
    await form.waitFor({ state: 'detached' });
    const row = policies.locator('.bc-admin-list > li').filter({ has: e.getByText(setupName, { exact: true }) });
    await assignPolicy(e, policies, row, setupName, mb.displayName, mb.email);

    const rail = (p) => p.getByRole('navigation', { name: 'Ứng dụng' });
    const pinned = async (p) => (await rail(p).locator('.bc-rail-apps .bc-rail-label').allInnerTexts()).map((t) => t.trim());
    await b.goto(`${base}/activity`);
    await until(async () => (await pinned(b)).slice(0, 3).join('|') === 'Hoạt động|Trò chuyện|Lịch', 'the organisation\'s app bar', 20000);
    if ((await pinned(b)).includes('Tệp')) throw new Error('an app the organisation did not pin is on the bar');
    // The rest are under "more apps", and open from there.
    await rail(b).getByRole('button', { name: 'Ứng dụng khác' }).click();
    await b.getByRole('menuitem', { name: 'Tệp' }).click();
    await b.waitForURL(/\/files/);
    // B pins Files in Settings: it joins the bar after the organisation's.
    await b.goto(`${base}/settings#appearance`);
    const card = b.locator('#app-bar');
    await card.getByRole('list', { name: 'Ứng dụng khác' }).getByRole('button', { name: 'Ghim Tệp' }).click();
    await card.getByRole('list', { name: 'Ứng dụng đã ghim' }).getByText('Tệp', { exact: true }).waitFor();
    await card.getByRole('list', { name: 'Ứng dụng đã ghim' }).getByText('Do tổ chức ghim').first().waitFor();
    await fits(b);
    await until(async () => (await pinned(b)).includes('Tệp'), 'Files on the bar');
    await card.getByRole('button', { name: 'Bỏ ghim Tệp' }).click();
    await until(async () => !(await pinned(b)).includes('Tệp'), 'Files off the bar again');

    // The app permission policy blocks polls: B's composer has no poll.
    const { policies: perms, row: blockRow } = await newPolicy(e, 'Ứng dụng', blockName, {});
    await blockRow.getByRole('button', { name: 'Sửa', exact: true }).click();
    const edit = perms.getByRole('form', { name: 'Cài đặt chính sách' });
    await edit.getByRole('group', { name: 'Ứng dụng bị chặn' }).getByRole('checkbox', { name: 'Thăm dò', exact: true }).check();
    await edit.getByRole('button', { name: 'Lưu', exact: true }).click();
    await edit.waitFor({ state: 'detached' });
    await assignPolicy(e, perms, blockRow, blockName, mb.displayName, mb.email);
    const chat = (await api(b, 'POST', '/api/v1/chats/direct', { userId: ma.userId })).body.data.id;
    await b.goto(`${base}/chat?c=${chat}`);
    const composer = b.getByRole('form', { name: 'Soạn tin nhắn' });
    await composer.waitFor();
    await allTools(b);
    if (await composer.getByRole('button', { name: 'Thăm dò mới' }).count()) throw new Error('polls offered against the policy');
    await a.goto(`${base}/chat?c=${chat}`);
    await a.getByRole('form', { name: 'Soạn tin nhắn' }).waitFor();
    await allTools(a);
    await a.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('button', { name: 'Thăm dò mới' }).waitFor();

    // Back to the default: the whole bar, polls again.
    await dropPolicy(e, 'Ứng dụng', blockName, mb.displayName, mb.email, 'Ứng dụng');
    await dropPolicy(e, 'Thiết lập ứng dụng', setupName, mb.displayName, mb.email, 'Thiết lập ứng dụng');
    await b.goto(`${base}/chat?c=${chat}`);
    await b.getByRole('form', { name: 'Soạn tin nhắn' }).waitFor();
    await allTools(b);
    await b.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('button', { name: 'Thăm dò mới' }).waitFor();
    await until(async () => (await pinned(b)).includes('Tệp') || size.name === 'phone', 'the whole bar again');
  } },
  { id: 'T-239', title: 'Truy cập bên ngoài, khi hai tổ chức chưa cho nhau: mở chat theo e-mail người tổ chức khác bị từ chối rõ ràng, không tạo chat', shot: true, async check(x) {
    const { a } = x;
    // BlueID dev leaves cross-tenant access unset (= off) between acme.test and bluemail.test; the allowed case is ExternalChatsTests.
    const before = ((await api(a, 'GET', '/api/v1/chats')).body.data ?? []).length;
    await a.goto(`${base}/chat`);
    await toList(a, x.size);
    await a.getByRole('button', { name: 'Chat mới' }).filter({ visible: true }).first().click();
    const panel = a.getByRole('region', { name: 'Chat mới' });
    const box = panel.getByRole('textbox', { name: 'Đến', exact: true });
    await box.fill('aarav.kim@bluemail');
    await a.waitForTimeout(1000);
    if (await panel.getByRole('listbox').count()) throw new Error('an incomplete address is offered');
    await box.fill('aarav.kim@bluemail.test');
    await panel.getByRole('option', { name: /aarav\.kim@bluemail\.test/ }).click();
    const message = panel.getByRole('textbox', { name: 'Soạn tin nhắn' });
    await message.click();
    await message.pressSequentially('Chào');
    await a.keyboard.press('Enter');
    await a.getByRole('alert').filter({ hasText: 'Tổ chức của bạn hoặc của họ không cho chat giữa hai tổ chức.' }).waitFor();
    await fits(a);
    const after = ((await api(a, 'GET', '/api/v1/chats')).body.data ?? []).length;
    if (after !== before) throw new Error('a chat was made although access is off');
  } },
  { id: 'T-240', title: 'Khách mời: chủ nhóm thêm khách bằng e-mail, khách có trong nhóm ngay; khách đăng nhập bằng mã, thấy nhóm và đăng bài, không tạo được nhóm', shot: true, async check(x) {
    const { e, size, made } = x;
    // One address per size: BlueID sends an address at most 5 codes an hour.
    const email = `khach.nghiemthu.${size.name}@doitac.test`;
    const guestName = `Khách nghiệm thu ${size.name}`;
    const teamName = `Nhóm có khách ${run} ${size.name}`;
    const team = (await api(e, 'POST', '/api/v1/teams', { name: teamName, firstChannelName: 'Chung', memberIds: [] })).body.data;
    made.push(team.id);
    await e.goto(`${base}/teams`);
    await teamTool(e, teamName, `Quản lý ${teamName}`);
    const panel = e.getByRole('region', { name: `Quản lý ${teamName}`, exact: true });
    await panel.getByRole('textbox', { name: 'Địa chỉ email' }).fill(email);
    await panel.getByRole('textbox', { name: 'Tên (không bắt buộc)' }).fill(guestName);
    await fits(e);
    await panel.getByRole('button', { name: 'Thêm khách', exact: true }).click();
    // In the team at once, before they accept, as a guest.
    const member = panel.locator('.bc-team-member').filter({ hasText: guestName });
    await member.getByText('Khách', { exact: true }).waitFor({ timeout: 30000 });
    const again = await api(e, 'POST', `/api/v1/teams/${team.id}/guests`, { email });
    if (again.status !== 409 && again.status !== 400) throw new Error(`a second invitation to the same team was accepted (${again.status})`);

    const g = await guestSignIn(email, size);
    try {
      await g.goto(`${base}/teams`);
      const guestList = g.getByRole('complementary', { name: 'Nhóm và kênh' });
      await guestList.getByText(teamName, { exact: true }).waitFor();
      if (await g.getByRole('button', { name: 'Tạo nhóm' }).count()) throw new Error('a guest is offered to create a team');
      const channelId = ((await api(g, 'GET', `/api/v1/teams/${team.id}`)).body.data.channels ?? []).find((c) => c.name === 'Chung').id;
      await g.goto(`${base}/teams?team=${team.id}&channel=${channelId}`);
      const region = g.getByRole('region', { name: 'Chung', exact: true });
      const text = `khách chào nhóm ${run}`;
      await region.getByRole('button', { name: 'Bắt đầu bài đăng' }).click();
      const box = region.getByRole('textbox', { name: 'Viết nội dung bài' });
      await box.click();
      await box.pressSequentially(text);
      await region.getByRole('button', { name: 'Đăng', exact: true }).click();
      await region.locator('article, .bc-post').filter({ hasText: text }).first().waitFor();
      await fits(g);
      const made = await api(g, 'POST', '/api/v1/teams', { name: `Khách tạo nhóm ${run}`, firstChannelName: 'Chung', memberIds: [] });
      if (made.status < 400) throw new Error('the API let a guest create a team');
      // The owner sees the guest's post.
      await e.goto(`${base}/teams?team=${team.id}&channel=${channelId}`);
      await e.getByRole('region', { name: 'Chung', exact: true }).locator('article, .bc-post').filter({ hasText: text }).first().waitFor();
    } finally {
      await g.context().close();
    }
  } },
  { id: 'T-060', title: 'Quyền khách trong nhóm: mặc định khách không thêm kênh; chủ nhóm bật "Khách được tạo và sửa kênh" thì khách tạo được kênh', shot: true, async check(x) {
    const { e, size, made } = x;
    const email = `khach.nghiemthu.${size.name}@doitac.test`;
    const teamName = `Nhóm quyền khách ${run} ${size.name}`;
    const team = (await api(e, 'POST', '/api/v1/teams', { name: teamName, firstChannelName: 'Chung', memberIds: [] })).body.data;
    made.push(team.id);
    const invited = await api(e, 'POST', `/api/v1/teams/${team.id}/guests`, { email, displayName: `Khách nghiệm thu ${size.name}` });
    if (invited.status !== 200) throw new Error(`could not add the guest (${invited.status})`);
    const g = x.guest ??= await guestSignIn(email, size);
    x.mg = (await api(g, 'GET', '/api/v1/me')).body.data;
    x.guestTeam = { id: team.id, name: teamName };
    const list = g.getByRole('complementary', { name: 'Nhóm và kênh' });
    const addChannel = list.getByRole('button', { name: `Thêm kênh vào ${teamName}` });
    await g.goto(`${base}/teams`);
    await list.getByText(teamName, { exact: true }).waitFor();
    if (await addChannel.count()) throw new Error('a guest is offered a new channel by default');
    // The owner lets guests create channels.
    await e.goto(`${base}/teams`);
    await teamTool(e, teamName, `Quản lý ${teamName}`);
    const manage = e.getByRole('region', { name: `Quản lý ${teamName}`, exact: true });
    const allow = manage.getByRole('checkbox', { name: 'Khách được tạo và sửa kênh' });
    await allow.click(); // saved first, then shown checked
    await until(async () => (await api(e, 'GET', `/api/v1/teams/${team.id}`)).body.data.settings?.guestsCanCreateUpdateChannels === true, 'the setting saved');
    // The guest makes one.
    await g.goto(`${base}/teams`);
    await teamTool(g, teamName, `Thêm kênh vào ${teamName}`);
    const panel = g.getByRole('region', { name: 'Kênh mới' });
    const channel = `Khách lập ${run}`;
    await panel.getByRole('textbox', { name: 'Tên kênh' }).fill(channel);
    await fits(g);
    await panel.getByRole('button', { name: 'Lưu', exact: true }).click();
    await until(async () => ((await api(e, 'GET', `/api/v1/teams/${team.id}`)).body.data.channels ?? []).some((c) => c.name === channel), 'the guest\'s channel', 20000);
  } },
  { id: 'T-236', title: 'Chính sách khách: không sửa, không xoá tin, không gọi, không họp ngay — khách không thấy các lựa chọn đó, API từ chối; về mặc định', shot: true, async check(x) {
    const { e, ma, size } = x;
    if (!x.guest) throw new Error('T-060 did not run first');
    const g = x.guest;
    const name = `QT khách ${run} ${size.name}`;
    const { policies, row } = await newPolicy(e, 'Truy cập của khách', name,
      { 'Sửa tin đã gửi': 'Tắt', 'Xoá tin đã gửi': 'Tắt', 'Gọi điện': 'Tắt', 'Họp ngay trong kênh': 'Tắt' });
    await adminFits(e);
    const email = `khach.nghiemthu.${size.name}@doitac.test`;
    await assignPolicy(e, policies, row, name, x.mg.displayName, email);
    const chatTitle = `Chat có khách ${run} ${size.name}`;
    const chat = (await api(e, 'POST', '/api/v1/chats/group', { title: chatTitle, participantIds: [x.mg.userId, ma.userId] })).body.data.id;
    // The guest's own message has neither edit nor delete; the chat offers no call.
    const text = `khách theo chính sách ${run}`;
    await g.goto(`${base}/chat`);
    await openChat(g, size, chatTitle);
    await send(g, text);
    const mine = g.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
    await showActions(mine);
    for (const label of ['Sửa tin nhắn', 'Xoá tin nhắn']) if (await mine.getByRole('button', { name: label, exact: true }).count()) throw new Error(`${label} offered to the guest against the policy`);
    for (const label of ['Gọi thoại', 'Gọi video']) if (await g.getByRole('button', { name: label, exact: true }).count()) throw new Error(`${label} offered to the guest against the policy`);
    await fits(g);
    // The team's channel offers no "Meet now".
    const channelId = ((await api(g, 'GET', `/api/v1/teams/${x.guestTeam.id}`)).body.data.channels ?? []).find((c) => c.name === 'Chung').id;
    await g.goto(`${base}/teams?team=${x.guestTeam.id}&channel=${channelId}`);
    const region = g.getByRole('region', { name: 'Chung', exact: true });
    await region.getByRole('heading', { name: 'Chung', exact: true }).waitFor();
    await region.getByRole('tab').first().waitFor();
    if (await region.getByRole('button', { name: 'Họp ngay', exact: true }).count()) throw new Error('meet now offered to the guest against the policy');
    // The server refuses all of them.
    const sent = (await messagesOf(g, chat)).find((m) => m.bodyText?.includes(text));
    const edit = await api(g, 'PUT', `/api/v1/chats/${chat}/messages/${sent.id}`, { text: `${text} sửa` });
    if (edit.status !== 403) throw new Error(`the API let the guest edit (${edit.status})`);
    const call = await api(g, 'POST', `/api/v1/chats/${chat}/calls`, { video: false });
    if (call.status !== 403) throw new Error(`the API let the guest call (${call.status})`);
    const meetNow = await api(g, 'POST', `/api/v1/teams/${x.guestTeam.id}/channels/${channelId}/meet-now`, { title: null, video: true });
    if (meetNow.status !== 403) throw new Error(`the API let the guest meet now (${meetNow.status})`);

    // Back to the default: the guest edits again.
    await dropPolicy(e, 'Truy cập của khách', name, x.mg.displayName, email, 'Truy cập của khách');
    await g.goto(`${base}/chat`);
    await openChat(g, size, chatTitle);
    const again = g.locator('.bc-chat-message.is-own').filter({ hasText: text }).last();
    await until(async () => { await showActions(again); return (await again.getByRole('button', { name: 'Sửa tin nhắn', exact: true }).count()) > 0; }, 'edit offered again', 20000);
  } },
  { id: 'T-241', title: 'Báo cáo sử dụng: số liệu theo người trong khoảng thời gian, tải CSV', shot: true, async check(x) {
    const { b, e, ma, mb } = x;
    const chat = (await api(b, 'POST', '/api/v1/chats/direct', { userId: ma.userId })).body.data.id;
    const before = await usageOf(e, mb.userId);
    await b.goto(`${base}/chat?c=${chat}`);
    await send(b, `báo cáo sử dụng ${run}`);
    await until(async () => (await usageOf(e, mb.userId)) > before, 'the message counted', 30000);
    await e.goto(`${base}/admin?s=all`);
    const usage = section(e, 'Báo cáo sử dụng');
    await usage.getByRole('combobox', { name: 'Khoảng thời gian' }).selectOption({ label: '7 ngày qua' });
    await usage.getByRole('status').waitFor();
    const person = usage.getByRole('row').filter({ has: e.getByRole('cell', { name: mb.displayName, exact: true }) });
    await until(async () => Number(await person.getByRole('cell').nth(2).innerText()) > before, 'B\'s chat messages on the page');
    await adminFits(e);
    const [download] = await Promise.all([e.waitForEvent('download'), usage.getByRole('link', { name: 'Tải CSV' }).click()]);
    const csv = readFileSync(await download.path(), 'utf8');
    if (!csv.includes(mb.displayName)) throw new Error(`B is not in the CSV: ${csv.slice(0, 200)}`);
  } },
  { id: 'T-242', title: 'Bảng chất lượng cuộc gọi: cuộc gọi vừa xong có trong số liệu, bảng theo tuần/mạng/kết nối, tệp toà nhà sai bị từ chối', shot: true, async check(x) {
    const { a, b, e, mb } = x;
    const chat = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
    const reports = async () => {
      const to = new Date(); const from = new Date(to.getTime() - 86400000);
      return (await api(e, 'GET', `/api/v1/admin/reports/call-quality?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`)).body.data.totals.reports;
    };
    const before = await reports();
    // A short call: each side reports its quality when it leaves.
    await until(async () => !((await api(a, 'GET', '/api/v1/calls?limit=20')).body.data ?? []).some((c) => c.conversationId === chat && c.state !== 2), 'no open call', 60000);
    await a.goto(`${base}/chat?c=${chat}`);
    await b.goto(`${base}/activity`);
    await a.getByRole('button', { name: 'Gọi thoại', exact: true }).first().click();
    await b.getByRole('alertdialog').getByRole('button', { name: 'Nghe', exact: true }).click();
    const leave = (p) => p.getByRole('region', { name: 'Cuộc gọi' }).getByRole('button', { name: 'Rời cuộc gọi', exact: true }).last();
    await leave(b).waitFor();
    await e.waitForTimeout(8000);
    // The call of two ends for A as soon as B leaves.
    await leave(b).click();
    await leave(a).click({ timeout: 5000 }).catch(() => undefined);
    await until(async () => (await reports()) > before, 'the call\'s quality reported', 60000);

    await e.goto(`${base}/admin?s=all`);
    const quality = section(e, 'Chất lượng cuộc gọi');
    await quality.getByRole('combobox', { name: 'Khoảng thời gian' }).selectOption({ label: '1 ngày qua' });
    const now = await reports();
    await quality.getByRole('status').filter({ hasText: `${now} phút được báo cáo` }).waitFor();
    await quality.getByRole('table', { name: 'Theo tuần (từ thứ Hai, giờ UTC)' }).waitFor();
    await adminFits(e);
    // A building file that does not follow the layout is refused, line by line, and nothing is stored.
    await quality.getByLabel('Tải tệp lên').setInputFiles({ name: 'toa-nha.csv', mimeType: 'text/csv', buffer: Buffer.from('10.1.2.0,Mang thu,24,Toa A\n') });
    const alert = quality.getByRole('alert');
    await alert.getByText('Chưa lưu gì.', { exact: false }).waitFor();
    await alert.getByText('Dòng 1: cần từ 14 đến 16 cột.').waitFor();
    await adminFits(e);
  } },
  { id: 'T-1039', title: 'Cuộc họp và cuộc gọi: thấy cuộc đang diễn ra, tìm theo người khi đã xong, xem ai tham gia lúc nào, tải CSV', shot: true, async check(x) {
    const { a, b, e, ma, mb } = x;
    const chat = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
    await until(async () => !((await api(a, 'GET', '/api/v1/calls?limit=20')).body.data ?? []).some((c) => c.conversationId === chat && c.state !== 2), 'no open call', 60000);
    await a.goto(`${base}/chat?c=${chat}`);
    await b.goto(`${base}/activity`);
    await a.getByRole('button', { name: 'Gọi thoại', exact: true }).first().click();
    await b.getByRole('alertdialog').getByRole('button', { name: 'Nghe', exact: true }).click();
    const leave = (p) => p.getByRole('region', { name: 'Cuộc gọi' }).getByRole('button', { name: 'Rời cuộc gọi', exact: true }).last();
    await leave(b).waitFor();
    const callId = ((await api(a, 'GET', '/api/v1/calls?limit=1')).body.data ?? [])[0].callId;
    // Going on: both are in it once the media node has told so.
    const listed = async (query) => ((await api(e, 'GET', `/api/v1/admin/reports/calls?${query}`)).body.data.calls ?? []).find((c) => c.callId === callId);
    await until(async () => (await listed('inProgress=true'))?.people === 2, 'both in the call going on', 60000);
    await e.goto(`${base}/admin?s=monitor`);
    const monitor = section(e, 'Cuộc họp và cuộc gọi');
    await monitor.getByRole('table', { name: 'Đang diễn ra' }).getByRole('button', { name: /^Chi tiết cuộc gọi lúc / }).first().click();
    await monitor.getByRole('table', { name: 'Người tham gia' }).getByText('vẫn đang tham gia').first().waitFor();
    await leave(b).click();
    await leave(a).click({ timeout: 5000 }).catch(() => undefined);
    await until(async () => (await listed(`userId=${mb.userId}`)) !== undefined, 'the call completed', 90000);

    await monitor.getByRole('combobox', { name: 'Hiện' }).selectOption({ label: 'Đã xong' });
    await monitor.getByLabel('Người đã tham gia').fill(mb.displayName);
    await monitor.getByRole('button', { name: mb.displayName }).first().click();
    await monitor.getByText(/^30 ngày qua: /).waitFor();
    await monitor.getByRole('table', { name: 'Đã xong' }).getByRole('button', { name: /^Chi tiết cuộc gọi lúc / }).first().click();
    const people = monitor.getByRole('table', { name: 'Người tham gia' });
    for (const person of [ma, mb]) await people.getByText(person.displayName).waitFor();
    await adminFits(e);
    const file = e.waitForEvent('download');
    await monitor.getByRole('link', { name: 'Tải CSV' }).click();
    if ((await file).suggestedFilename() !== 'calls.csv') throw new Error('the CSV has another name');
  } },
  { id: 'T-1047', title: 'Chỗ ngồi: quản trị thêm, A đặt từ Lịch, B thấy đã có người, A đổi giờ rồi huỷ; xoá chỗ', shot: true, async check(x) {
    const { a, b, e, size } = x;
    const name = `Bàn ${run} ${size.name}`;
    await e.goto(`${base}/admin?s=desks`);
    const desks = section(e, 'Chỗ ngồi');
    await desks.getByLabel('Tên', { exact: true }).fill(name);
    await desks.getByLabel('Toà nhà', { exact: true }).fill('Toà thử');
    await desks.getByLabel('Tầng', { exact: true }).fill('Tầng 3');
    await desks.getByRole('button', { name: 'Thêm chỗ ngồi' }).click();
    await desks.getByRole('listitem').filter({ hasText: name }).waitFor();
    await adminFits(e);
    const day = new Date(Date.now() + 2 * 86400000);
    const date = `${day.getFullYear()}-${String(day.getMonth() + 1).padStart(2, '0')}-${String(day.getDate()).padStart(2, '0')}`;
    const open = async (page) => {
      await page.goto(`${base}/calendar`);
      const button = page.getByRole('button', { name: 'Đặt chỗ ngồi', exact: true });
      await page.getByRole('button', { name: 'Hôm nay', exact: true }).waitFor();
      if (!await button.isVisible()) await page.locator('.bc-narrow-more').first().click();
      await button.click();
      const form = page.getByRole('dialog', { name: 'Đặt chỗ ngồi' });
      await form.getByLabel('Ngày', { exact: true }).fill(date);
      await form.getByLabel('Từ', { exact: true }).fill('09:00');
      await form.getByLabel('Đến', { exact: true }).fill('11:00');
      await form.getByLabel('Tên chỗ hoặc tiện nghi').fill(name);
      return form;
    };
    try {
      let mine = await open(a);
      await mine.getByRole('button', { name: `Đặt chỗ ${name}` }).click();
      await mine.getByText(`Đã đặt ${name} cho bạn.`).waitFor();
      const other = await open(b);
      await other.getByRole('list', { name: 'Chỗ ngồi' }).getByText('Đã có người đặt').waitFor();
      await mine.getByRole('button', { name: `Đổi lượt đặt ${name}` }).click();
      await mine.getByLabel('Từ', { exact: true }).fill('13:00');
      await mine.getByLabel('Đến', { exact: true }).fill('14:00');
      await mine.getByRole('button', { name: `Chuyển sang ${name}` }).click();
      await mine.getByText(`Đã đặt ${name} cho bạn.`).waitFor();
      const free = await open(b);
      await free.getByRole('button', { name: `Đặt chỗ ${name}` }).waitFor();
      // It is on A's calendar with its day.
      await mine.getByRole('button', { name: 'Đóng', exact: true }).click();
      await a.getByRole('button', { name: 'Tháng', exact: true }).click();
      if (day.getMonth() !== new Date().getMonth()) await a.getByRole('button', { name: 'Tháng sau' }).click();
      if (size.name !== 'phone') await a.getByText(`Chỗ ngồi ${name}, 13:00–14:00`).first().waitFor();
      mine = await open(a);
      a.once('dialog', (d) => d.accept());
      await mine.getByRole('button', { name: `Huỷ lượt đặt ${name}` }).click();
      await mine.getByText(`Đã huỷ lượt đặt ${name}.`).waitFor();
    } finally {
      await e.goto(`${base}/admin?s=desks`);
      e.once('dialog', (d) => d.accept());
      await desks.getByRole('button', { name: `Xoá ${name}` }).click();
      await desks.getByRole('listitem').filter({ hasText: name }).waitFor({ state: 'detached' });
    }
  } },
  { id: 'T-1049', title: 'Check-in phòng họp: quản trị bật, chat cuộc họp nhắc, B check-in trong chat, lịch của A thấy đã check-in', shot: true, async check(x) {
    const { a, b, e, size } = x;
    const name = `Phòng ${run} ${size.name}`;
    await e.goto(`${base}/admin?s=rooms`);
    const rooms = section(e, 'Phòng họp');
    await rooms.getByLabel('Tên', { exact: true }).fill(name);
    await rooms.getByRole('button', { name: 'Thêm phòng' }).click();
    const row = rooms.getByRole('listitem').filter({ hasText: name });
    await row.getByRole('combobox').selectOption('10');
    await e.waitForTimeout(800);
    await e.reload();
    if (await row.getByRole('combobox').inputValue() !== '10') throw new Error('the release was not kept');
    await adminFits(e);
    await e.screenshot({ path: `accept/out/admin-T-1049-${size.name}-rooms.png` });
    const room = ((await api(e, 'GET', '/api/v1/meeting-rooms')).body.data ?? []).find((r) => r.name === name).id;
    const bId = (await api(b, 'GET', '/api/v1/me')).body.data.userId;
    const start = new Date(Math.ceil((Date.now() + 3 * 60000) / 60000) * 60000);
    const title = `Họp phòng ${run} ${size.name}`;
    const made = (await api(a, 'POST', '/api/v1/meetings', { title, startAt: start.toISOString(), endAt: new Date(start.getTime() + 1800000).toISOString(),
      timeZone: 'Asia/Ho_Chi_Minh', invitees: [{ userId: bId, required: true }] })).body.data.meeting;
    try {
      const booked = await api(a, 'PUT', `/api/v1/meetings/${made.id}/room`, { roomId: room });
      if (booked.status !== 200) throw new Error(`booking the room: ${booked.status}`);
      // The server looks every 30 seconds.
      await b.goto(`${base}/chat?c=${made.conversationId}`);
      const button = b.getByRole('button', { name: 'Check-in phòng', exact: true });
      await button.waitFor({ timeout: 60000 });
      await b.screenshot({ path: `accept/out/admin-T-1049-${size.name}-asked.png` });
      await button.click();
      await b.getByText(`Đã check-in phòng ${name}.`).waitFor();
      await button.waitFor({ state: 'detached' });
      await a.goto(`${base}/calendar`);
      await a.getByText('Đã check-in', { exact: true }).first().waitFor();
      await a.screenshot({ path: `accept/out/admin-T-1049-${size.name}-calendar.png` });
    } finally {
      await api(a, 'POST', `/api/v1/meetings/${made.id}/cancel`);
      await api(e, 'DELETE', `/api/v1/admin/meeting-rooms/${room}`);
    }
  } },
  { id: 'T-243', title: 'Nhật ký kiểm toán: lọc theo hành động, thấy thay đổi vừa làm, kiểm chuỗi, tải CSV', shot: true, async check(x) {
    const { e, size } = x;
    const name = `QT kiểm toán ${run} ${size.name}`;
    await newPolicy(e, 'Nhắn tin', name, { 'Tin khẩn': 'Tắt' });
    const id = ((await api(e, 'GET', '/api/v1/admin/policies?type=0')).body.data ?? []).find((p) => p.name === name).id;
    await e.goto(`${base}/admin?s=all`);
    const audit = section(e, 'Nhật ký kiểm toán');
    await audit.getByRole('textbox', { name: 'Hành động' }).fill('policy.create');
    await audit.getByRole('button', { name: 'Xem', exact: true }).click();
    const row = audit.getByRole('row').filter({ hasText: id });
    await row.waitFor();
    await row.getByText('Thành công').waitFor();
    if (await audit.getByRole('row').filter({ hasNot: e.getByRole('columnheader') }).filter({ hasNotText: 'policy.create' }).count()) throw new Error('the filter let other actions through');
    await audit.getByRole('button', { name: 'Kiểm tra có bị sửa không' }).click();
    await audit.getByRole('status').getByText(/^Nhật ký nguyên vẹn/).waitFor({ timeout: 60000 });
    await adminFits(e);
    const [download] = await Promise.all([e.waitForEvent('download'), audit.getByRole('link', { name: 'Tải CSV' }).click()]);
    const csv = readFileSync(await download.path(), 'utf8');
    if (!csv.includes(id)) throw new Error(`the policy is not in the CSV: ${csv.slice(0, 200)}`);
    await api(e, 'DELETE', `/api/v1/admin/policies/${id}`);
  } },
];

await runGroup('admin', setup, rows, { only: process.env.ONLY });
