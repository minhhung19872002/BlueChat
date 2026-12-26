// Acceptance group "compliance" (docs/doi-chieu-teams.md 10.3: T-250…T-254) through the web app against BlueID dev, at both sizes.
// E is the organisation's admin (admin@acme.test); K (ana.sharma@acme.test) is made its compliance officer for the run (BlueID role
// Chat.ComplianceReader, given in BlueID dev's admin portal by E and taken back at the end: a tenant admin does not edit compliance).
// A owns two teams made here; B is in them.
// Retention runs when the API starts and then every hour: T-250 ages its own posts and restarts the host-run API (scripts/dev-blueid.sh).
// Information barriers (T-253) take people out of the group chats and teams they share, so the pair used there shares none.
//   PASSWORD=… node accept/compliance.mjs
import { execFileSync } from 'node:child_process';
import { readFileSync, mkdtempSync, readdirSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { runGroup, signIn, api, base, until, fits, launch, outDir } from './lib.mjs';
import { loginA, loginB, send, toList } from './chat-lib.mjs';

const loginE = 'admin@acme.test';
const loginK = 'ana.sharma@acme.test';
const blueId = 'https://id.blue.test:54443';
// BlueChat's resource in BlueID dev and its compliance role.
const chatResource = '01a210db-d7fe-7263-b984-3101c2c793cd';
const officerRole = 'Chat.ComplianceReader';
// Two members who share no chat or team (checked in T-253 before the barrier goes up).
const loginF = 'agnieszka.tupou@acme.test';
const loginG = 'ana.ivanova@acme.test';
const run = Date.now() % 100000;
const repo = new URL('../../../', import.meta.url);
const section = (page, name) => page.getByRole('region', { name, exact: true });
const psql = (sql) => execFileSync('docker', ['exec', 'bluechat-postgres-1', 'psql', '-U', 'bluechat', '-d', process.env.DB ?? 'bluechat', '-tAc', sql],
  { env: { ...process.env, MSYS_NO_PATHCONV: '1' } }).toString().trim();
const postsOf = async (page, teamId, channelId) => (await api(page, 'GET', `/api/v1/teams/${teamId}/channels/${channelId}/posts?limit=50`)).body?.data ?? [];

/** The admin page never scrolls sideways: only a wide table, inside its own section (BUG-132). */
async function adminFits(e) {
  const { sw, cw } = await e.locator('.bc-admin').evaluate((el) => ({ sw: el.scrollWidth, cw: el.clientWidth }));
  if (sw > cw + 1) throw new Error(`the admin page scrolls sideways (${sw} > ${cw})`);
}
async function compliance(e, name) {
  await e.goto(`${base}/admin?s=all`);
  const s = section(e, name);
  await s.getByRole('heading', { name, exact: true }).waitFor();
  return s;
}
/** Restarts the host-run API, so the retention pass that runs at start-up runs now. */
async function restartApi(page) {
  execFileSync('powershell', ['-NoProfile', '-Command', "Get-CimInstance Win32_Process | ? { $_.CommandLine -match 'BlueChat.Api' -and $_.CommandLine -notmatch 'Gateway' } | % { Stop-Process -Id $_.ProcessId -Force }"]);
  execFileSync('bash', ['-c', '(BC_SMTP_HOST=127.0.0.1 BC_SMTP_PORT=54126 BC_SMTP_SECURITY=None BC_MAIL_FROM=no-reply@chat.blue.test nohup sh scripts/dev-blueid.sh api > .dev/api.log 2>&1 &)'],
    { cwd: repo });
  await until(async () => (await api(page, 'GET', '/api/v1/me').catch(() => ({ status: 0 }))).status === 200, 'the API back', 240000);
}

/** E in BlueID dev's admin portal gives (or takes back) K's compliance role. */
async function officerRoleFor(login, give) {
  const context = await (await launch()).newContext({ ignoreHTTPSErrors: true, locale: 'vi-VN' });
  try {
    const page = await context.newPage();
    await page.goto(`${blueId}/portal/`);
    await page.locator('input[type=email], input[name=UserName]').first().fill(loginE);
    await page.keyboard.press('Enter');
    await page.locator('input[type=password]').fill(process.env.PASSWORD);
    await page.keyboard.press('Enter');
    await page.getByRole('link', { name: 'Người dùng' }).first().waitFor({ timeout: 30000 });
    const result = await page.evaluate(async ([login, give, resourceId, role]) => {
      const users = (await (await fetch(`/admin/v1/users?search=${encodeURIComponent(login)}`)).json()).data.items;
      const userId = users.find((u) => u.userPrincipalName === login).id;
      const held = (await (await fetch(`/admin/v1/app-role-assignments?resourceId=${resourceId}`)).json()).data
        .some((r) => r.userId === userId && r.role === role);
      if (held === give) return 200;
      const res = await fetch(`/admin/v1/app-role-assignments${give ? '' : '/remove'}`, { method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-BlueID-CSRF': '1' }, body: JSON.stringify({ resourceId, role, userId }) });
      return res.status;
    }, [login, give, chatResource, officerRole]);
    if (result !== 200) throw new Error(`BlueID refused to ${give ? 'give' : 'take back'} ${officerRole} (${result})`);
  } finally {
    await context.close();
  }
}

async function setup(size) {
  await officerRoleFor(loginK, true);
  const [a, b, e, k] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginE, size), await signIn(loginK, size)];
  const perms = (await api(k, 'GET', '/api/v1/me')).body.data.permissions;
  if (!perms.includes('chat.admin.compliance.edit')) throw new Error(`${loginK} is not a compliance officer in BlueChat: ${perms.join(', ')}`);
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, me_] = [await me(a), await me(b), await me(e)];
  const team = async (name) => {
    const made = (await api(a, 'POST', '/api/v1/teams', { name, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
    const channelId = ((await api(a, 'GET', `/api/v1/teams/${made.id}`)).body.data.channels ?? []).find((c) => c.name === 'Chung').id;
    return { id: made.id, name, channelId };
  };
  const kept = await team(`Lưu giữ thường ${run} ${size.name}`);
  const held = await team(`Lưu giữ có giữ pháp lý ${run} ${size.name}`);
  return { page: k, a, b, e, k, ma, mb, me: me_, size, kept, held,
    close: async () => {
      // Whatever a failed row left: test retention policies, holds, DLP policies, barriers and segments; the teams.
      const c = (await api(k, 'GET', '/api/v1/admin/compliance/retention')).body?.data ?? [];
      for (const p of c.filter((p) => /^NT /.test(p.name))) await api(k, 'DELETE', `/api/v1/admin/compliance/retention/${p.id}`).catch(() => undefined);
      const holds = (await api(k, 'GET', '/api/v1/admin/compliance/holds')).body?.data ?? [];
      for (const h of holds.filter((h) => /^NT /.test(h.name) && !h.releasedAt)) await api(k, 'POST', `/api/v1/admin/compliance/holds/${h.id}/release`).catch(() => undefined);
      for (const p of ((await api(k, 'GET', '/api/v1/admin/compliance/dlp')).body?.data ?? []).filter((p) => /^NT /.test(p.name))) {
        await api(k, 'DELETE', `/api/v1/admin/compliance/dlp/${p.id}`).catch(() => undefined);
      }
      const walls = (await api(k, 'GET', '/api/v1/admin/compliance/barriers')).body?.data;
      const ours = new Set((walls?.segments ?? []).filter((x) => /^NT /.test(x.name)).map((x) => x.id));
      for (const w of (walls?.barriers ?? []).filter((w) => ours.has(w.segmentA) || ours.has(w.segmentB))) await api(k, 'DELETE', `/api/v1/admin/compliance/barriers/${w.id}`).catch(() => undefined);
      for (const id of ours) await api(k, 'DELETE', `/api/v1/admin/compliance/segments/${id}`).catch(() => undefined);
      for (const t of [kept, held]) await api(e, 'DELETE', `/api/v1/admin/teams/${t.id}`).catch(() => undefined);
      for (const p of [a, b, e, k]) await p.context().close();
      await officerRoleFor(loginK, false);
    } };
}

const rows = [
  { id: 'T-251', title: 'Giữ pháp lý: lệnh giữ một nhóm (tìm theo tên) và một người, liệt kê, tác dụng kiểm ở T-250', shot: true, async check(x) {
    const { k: e, mb, held } = x;
    const s = await compliance(e, 'Lưu giữ và giữ pháp lý');
    const form = s.getByRole('form', { name: 'Lệnh giữ mới' });
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(`NT giữ ${run} ${x.size.name}`);
    await form.getByRole('textbox', { name: 'Nhóm', exact: true }).fill(held.name.slice(0, 20));
    await form.getByRole('button', { name: held.name, exact: true }).click();
    await form.getByRole('textbox', { name: 'Người', exact: true }).fill(loginB);
    await form.getByRole('button', { name: mb.displayName, exact: true }).first().click();
    await adminFits(e);
    await form.getByRole('button', { name: 'Giữ', exact: true }).click();
    const row = s.locator('.bc-admin-list > li').filter({ hasText: `NT giữ ${run} ${x.size.name}` });
    await row.getByText(/1 người, 1 nhóm, từ/).waitFor();
    // T-963, T-964: the person is taken off, the hold gets another name; what the person had stays kept for 30 days.
    await row.getByRole('button', { name: 'Sửa', exact: true }).or(row.getByRole('button', { name: 'Sửa lệnh giữ' })).click();
    const change = s.getByRole('form', { name: 'Sửa lệnh giữ' });
    await change.getByRole('button', { name: `Bỏ ${mb.displayName} khỏi lệnh giữ` }).click();
    await change.getByRole('textbox', { name: 'Tên', exact: true }).fill(`NT giữ ${run} ${x.size.name} (sửa)`);
    await change.scrollIntoViewIfNeeded();
    await adminFits(e);
    await change.getByRole('button', { name: 'Lưu lệnh giữ' }).click();
    await row.filter({ hasText: '(sửa)' }).getByText(/0 người, 1 nhóm, từ/).waitFor();
    await row.filter({ hasText: mb.displayName }).getByText(/còn giữ tới/).waitFor();
    await adminFits(e);
  } },
  { id: 'T-250', title: 'Lưu giữ: chính sách xoá tin kênh sau 1 ngày cho hai nhóm, xem trước, lượt quét xoá tin cũ (người đọc thấy lý do), nhóm đang bị giữ không mất gì; gỡ giữ', shot: true, async check(x) {
    const { a, b, k: e, kept, held, size } = x;
    // Two old posts (aged in the database: the policy counts from when a message was sent).
    const old = `tin cũ ${run} ${size.name}`;
    for (const t of [kept, held]) {
      await api(a, 'POST', `/api/v1/teams/${t.id}/channels/${t.channelId}/posts`, { clientMessageId: crypto.randomUUID(), subject: null, text: `${old} ${t.name}` });
      psql(`update chat.messages set created_at = now() - interval '3 days' where conversation_id in (select id from chat.conversations where team_id = '${t.id}')`);
    }
    if (!(await api(e, 'GET', '/api/v1/admin/compliance/holds')).body.data.some((h) => !h.releasedAt && (h.teamIds ?? []).includes(held.id))) {
      throw new Error('T-251 holds the second team first (ONLY=T-251,T-250)');
    }
    const s = await compliance(e, 'Lưu giữ và giữ pháp lý');
    const form = s.getByRole('form', { name: 'Chính sách lưu giữ mới' });
    const name = `NT xoá sau 1 ngày ${run} ${size.name}`;
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(name);
    await form.getByRole('checkbox', { name: 'Chat', exact: true }).uncheck();
    await form.getByRole('checkbox', { name: 'Tin kênh', exact: true }).check();
    await form.getByRole('combobox', { name: 'Hành động' }).selectOption({ label: 'Xoá' });
    await form.getByRole('spinbutton', { name: 'Số ngày kể từ khi gửi' }).fill('1');
    const scope = form.getByRole('group', { name: 'Áp dụng cho' });
    for (const t of [kept, held]) {
      await scope.getByRole('textbox', { name: 'Nhóm', exact: true }).fill(t.name.slice(0, 22));
      await scope.getByRole('button', { name: t.name, exact: true }).click();
    }
    await adminFits(e);
    e.once('dialog', (dlg) => dlg.accept());
    await form.getByRole('button', { name: 'Thêm chính sách', exact: true }).click();
    const row = s.locator('.bc-admin-list > li').filter({ hasText: name });
    await until(async () => /Xoá sau 1 ngày/i.test(await row.innerText()) && /kênh của 2 nhóm/.test(await row.innerText()), 'the policy listed with its rule and scope');
    // The preview counts what would go now.
    const preview = s.getByRole('status').first();
    let shown = '';
    await until(async () => /Tin kênh: [1-9]\d* mục lúc này, theo chính sách cho một số người hoặc nhóm/.test(shown = await preview.innerText().catch(() => '')), 'the preview counts the policy')
      .catch(() => { throw new Error(`the preview says: ${shown}`); });

    // T-965: turned off it would remove nothing; changed to 2 days and on again it counts as before.
    await row.getByRole('button', { name: 'Tắt', exact: true }).click();
    await row.getByText('đang tắt').waitFor();
    await row.getByRole('button', { name: 'Sửa chính sách' }).click();
    const change = s.getByRole('form', { name: 'Sửa chính sách' });
    await change.getByRole('spinbutton', { name: 'Số ngày kể từ khi gửi' }).fill('2');
    await change.getByRole('button', { name: 'Lưu chính sách' }).scrollIntoViewIfNeeded();
    await adminFits(e);
    await e.screenshot({ path: `${outDir}compliance-T-965-${size.name}.png` });
    e.once('dialog', (dlg) => dlg.accept());
    await change.getByRole('button', { name: 'Lưu chính sách' }).click();
    await row.getByText(/Xoá sau 2 ngày/i).waitFor();
    e.once('dialog', (dlg) => dlg.accept());
    await row.getByRole('button', { name: 'Bật', exact: true }).click();
    await row.getByText('đang tắt').waitFor({ state: 'detached' });

    await restartApi(e);
    const message = async (t) => (await postsOf(a, t.id, t.channelId)).find((p) => p.post.bodyText?.includes(old) || p.post.purged)?.post;
    await until(async () => (await message(kept))?.purged === true, 'the old post deleted by the retention pass', 120000);
    // Members see why; the held team lost nothing.
    await b.goto(`${base}/teams?team=${kept.id}&channel=${kept.channelId}`);
    await b.getByRole('region', { name: 'Chung', exact: true }).getByText('Tin này đã bị xoá theo chính sách lưu giữ của tổ chức.').waitFor();
    await fits(b);
    if ((await message(held))?.purged) throw new Error('a post of a held team was deleted');
    await b.goto(`${base}/teams?team=${held.id}&channel=${held.channelId}`);
    await b.getByRole('region', { name: 'Chung', exact: true }).getByText(`${old} ${held.name}`).waitFor();

    // The hold is released and the policy deleted, through the page.
    const s2 = await compliance(e, 'Lưu giữ và giữ pháp lý');
    const hold = s2.locator('.bc-admin-list > li').filter({ hasText: `NT giữ ${run} ${size.name} (sửa)` });
    await hold.getByRole('button', { name: 'Gỡ', exact: true }).click();
    await hold.getByText(/còn giữ tới/).waitFor(); // T-964
    await s2.locator('.bc-admin-list > li').filter({ hasText: name }).getByRole('button', { name: 'Xoá', exact: true }).click();
    await s2.locator('.bc-admin-list > li').filter({ hasText: name }).waitFor({ state: 'detached' });
  } },
  { id: 'T-252', title: 'eDiscovery: tìm theo từ khoá cả tin đã xoá và phiên bản trước, tải ZIP, kê khai SHA-256 khớp', shot: true, async check(x) {
    const { a, b, k: e, mb } = x;
    const word = `chungcu${run}${x.size.name}`;
    const chat = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
    const send1 = (await api(a, 'POST', `/api/v1/chats/${chat}/messages`, { clientMessageId: crypto.randomUUID(), text: `bản đầu ${word}` })).body.data;
    await api(a, 'PUT', `/api/v1/chats/${chat}/messages/${send1.id}`, { text: `bản sửa ${word}` });
    const send2 = (await api(a, 'POST', `/api/v1/chats/${chat}/messages`, { clientMessageId: crypto.randomUUID(), text: `sẽ xoá ${word}` })).body.data;
    await api(a, 'DELETE', `/api/v1/chats/${chat}/messages/${send2.id}`);

    const s = await compliance(e, 'eDiscovery');
    await s.getByRole('textbox', { name: 'Từ khoá' }).fill(word);
    await s.getByRole('button', { name: 'Tìm', exact: true }).click();
    await s.getByRole('status').filter({ hasText: 'Tìm thấy 2 tin' }).waitFor();
    await s.getByRole('row').filter({ hasText: `bản sửa ${word}` }).getByText('1 phiên bản trước').waitFor();
    await s.getByRole('row').filter({ hasText: `sẽ xoá ${word}` }).getByText('đã xoá').waitFor();
    await adminFits(e);
    const [download] = await Promise.all([e.waitForEvent('download'), s.getByRole('button', { name: 'Tải kết quả' }).click()]);
    const dir = mkdtempSync(join(tmpdir(), 'ediscovery-'));
    const zip = join(dir, 'export.zip');
    await download.saveAs(zip);
    execFileSync('C:/Windows/System32/tar.exe', ['-xf', zip, '-C', dir]);
    const manifestName = readdirSync(dir).find((f) => /manifest/i.test(f));
    if (!manifestName) throw new Error(`no manifest in ${readdirSync(dir).join(', ')}`);
    const manifest = readFileSync(join(dir, manifestName), 'utf8');
    const messages = readFileSync(join(dir, 'messages.jsonl'));
    const digest = createHash('sha256').update(messages).digest('hex');
    if (!manifest.toLowerCase().includes(digest)) throw new Error(`messages.jsonl's SHA-256 ${digest} is not in the manifest`);
    // One JSON object a line; the earlier wording of an edited message is among its versions.
    const texts = messages.toString('utf8').split(/\r?\n/).filter(Boolean).map((line) => JSON.parse(line))
      .flatMap((m) => [m.text, ...(m.versions ?? []).map((v) => v.text)]);
    for (const text of [`bản đầu ${word}`, `bản sửa ${word}`, `sẽ xoá ${word}`]) {
      if (!texts.includes(text)) throw new Error(`"${text}" is not in the export: ${JSON.stringify(texts)}`);
    }
    void b;
  } },
  { id: 'T-254', title: 'Ngăn rò rỉ dữ liệu: chính sách theo từ khoá chặn khi gửi và người gửi thấy lý do; chính sách cho gửi đè có lý do; lần khớp hiện cho quản trị', shot: true, async check(x) {
    const { a, k: e, mb, size } = x;
    const word = `mattinh${run}${size.name}`;
    const s = await compliance(e, 'Rào chắn thông tin và ngăn rò rỉ dữ liệu');
    const form = s.getByRole('form', { name: 'Chính sách DLP mới' });
    const name = `NT DLP ${run} ${size.name}`;
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(name);
    await form.getByRole('textbox', { name: 'Từ hoặc cụm từ (cách nhau bằng dấu phẩy)' }).fill(word);
    await form.getByRole('checkbox', { name: 'Chat', exact: true }).check();
    await adminFits(e);
    await form.getByRole('button', { name: 'Thêm chính sách DLP' }).click();
    const policy = s.locator('.bc-admin-list > li').filter({ hasText: name });
    await policy.waitFor();

    const chat = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
    await a.goto(`${base}/chat?c=${chat}`);
    const composer = a.getByRole('form', { name: 'Soạn tin nhắn' });
    const box = composer.getByRole('textbox', { name: 'Soạn tin nhắn' });
    await box.click();
    await box.pressSequentially(`số liệu ${word}`);
    await a.keyboard.press('Enter');
    // Blocked before it is posted, and the sender is told why.
    await a.getByRole('alert').filter({ hasText: 'Tin có thông tin mà chính sách của tổ chức không cho chia sẻ' }).waitFor();
    await fits(a);
    if ((await api(a, 'GET', `/api/v1/chats/${chat}/messages`)).body.data.messages.some((m) => m.bodyText?.includes(word))) throw new Error('the message went out');

    // The policy now lets people send with a reason: asked once, then sent.
    await policy.getByRole('button', { name: 'Xoá', exact: true }).click();
    await policy.waitFor({ state: 'detached' });
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(name);
    await form.getByRole('textbox', { name: 'Từ hoặc cụm từ (cách nhau bằng dấu phẩy)' }).fill(word);
    await form.getByRole('checkbox', { name: 'Chat', exact: true }).check();
    await form.getByRole('checkbox', { name: 'Cho phép vẫn gửi nếu nêu lý do (có ghi kiểm toán)' }).check();
    await form.getByRole('button', { name: 'Thêm chính sách DLP' }).click();
    await policy.waitFor();
    let asked = null;
    a.once('dialog', (dlg) => { asked = dlg.message(); void dlg.accept('khách hàng yêu cầu'); });
    await box.click();
    await a.keyboard.press('Enter');
    const sent = a.locator('.bc-chat-message.is-own .bc-message-body').filter({ hasText: word }).last();
    await until(async () => (await sent.count()) > 0, 'the message sent with a reason', 30000).catch(async () => {
      throw new Error(`not sent; asked "${asked}"; the page says "${await a.getByRole('alert').allInnerTexts()}"`);
    });
    if (!asked?.includes('Nêu lý do')) throw new Error(`the reason was asked as "${asked}"`);

    // The compliance officer sees both, without the text.
    await e.reload();
    const matches = section(e, 'Rào chắn thông tin và ngăn rò rỉ dữ liệu').getByRole('list', { name: 'Tin khớp chính sách DLP gần đây' });
    await matches.getByRole('listitem').filter({ hasText: 'Vẫn gửi' }).filter({ hasText: 'lý do: khách hàng yêu cầu' }).first().waitFor();
    await matches.getByRole('listitem').filter({ hasText: 'Bị chặn' }).filter({ hasText: name }).first().waitFor();
    if (await matches.getByText(word).count()) throw new Error('the matched text is shown to the officer');
    await adminFits(e);
    await section(e, 'Rào chắn thông tin và ngăn rò rỉ dữ liệu').locator('.bc-admin-list > li').filter({ hasText: name })
      .getByRole('button', { name: 'Xoá', exact: true }).click();
  } },
  { id: 'T-253', title: 'Rào thông tin: hai phân đoạn, rào giữa chúng; hai bên không tìm thấy nhau, không mở chat được; gỡ rào thì thấy lại', shot: true, async check(x) {
    const { k: e, size } = x;
    const [f, g] = [await signIn(loginF, size), await signIn(loginG, size)];
    try {
      const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
      const [mf, mg] = [await me(f), await me(g)];
      const together = psql(`select count(*) from chat.conversation_members a join chat.conversation_members b on a.conversation_id = b.conversation_id
        join chat.conversations c on c.id = a.conversation_id where c.type <> 'Self' and a.deleted_at is null and b.deleted_at is null
        and a.user_id = '${mf.userId}' and b.user_id = '${mg.userId}'`);
      const teamed = psql(`select count(*) from team.team_members a join team.team_members b on a.team_id = b.team_id
        where a.deleted_at is null and b.deleted_at is null and a.user_id = '${mf.userId}' and b.user_id = '${mg.userId}'`);
      if (together !== '0' || teamed !== '0') throw new Error(`${loginF} and ${loginG} share chats or teams: a barrier would take them out`);
      const s = await compliance(e, 'Rào chắn thông tin và ngăn rò rỉ dữ liệu');
      const segment = async (name, login, person) => {
        const form = s.getByRole('form', { name: 'Phân đoạn mới' });
        await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(name);
        await form.getByRole('textbox', { name: 'Người', exact: true }).fill(login);
        await form.getByRole('button', { name: person, exact: true }).first().click();
        await form.getByRole('button', { name: 'Thêm phân đoạn' }).click();
        await s.locator('.bc-admin-list > li').filter({ hasText: name }).waitFor();
      };
      const [sf, sg] = [`NT phân đoạn F ${run} ${size.name}`, `NT phân đoạn G ${run} ${size.name}`];
      await segment(sf, loginF, mf.displayName);
      await segment(sg, loginG, mg.displayName);
      const barrier = s.getByRole('form', { name: 'Rào chắn mới' });
      await barrier.getByRole('combobox', { name: 'Phân đoạn', exact: true }).selectOption({ label: sf });
      await barrier.getByRole('combobox', { name: 'không liên lạc với' }).selectOption({ label: sg });
      await adminFits(e);
      await barrier.getByRole('button', { name: 'Thêm rào chắn' }).click();
      const between = s.locator('.bc-admin-list > li').filter({ hasText: `${sf} ⟷ ${sg}` });
      await between.waitFor();

      // F cannot find G nor open a chat with them.
      const lookFor = async () => {
        await f.goto(`${base}/chat`);
        await toList(f, size);
        await f.getByRole('button', { name: 'Chat mới' }).filter({ visible: true }).first().click();
        await f.getByRole('textbox', { name: /Tìm người/ }).first().fill(loginG);
        await f.waitForTimeout(1500);
        return f.getByRole('button', { name: new RegExp(`^${mg.displayName}`) }).count();
      };
      await until(async () => (await lookFor()) === 0, 'G hidden from F', 30000);
      await fits(f);
      const open = await api(f, 'POST', '/api/v1/chats/direct', { userId: mg.userId });
      if (open.status !== 403) throw new Error(`F opened a chat with G (${open.status})`);

      // The barrier and segments go: F finds G again.
      await between.getByRole('button', { name: 'Xoá', exact: true }).click();
      await between.waitFor({ state: 'detached' });
      for (const name of [sf, sg]) {
        const row = s.locator('.bc-admin-list > li').filter({ hasText: name });
        await row.getByRole('button', { name: 'Xoá', exact: true }).click();
        await row.waitFor({ state: 'detached' });
      }
      await until(async () => (await lookFor()) > 0, 'G found again', 30000);
    } finally {
      for (const p of [f, g]) await p.context().close();
    }
  } },
];

await runGroup('compliance', setup, rows, { only: process.env.ONLY });
