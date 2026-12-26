// Acceptance group "apps" (docs/doi-chieu-teams.md 8.3 T-086 in channels and chats, 10.1 T-213, T-214) through the web app against BlueID dev, at both sizes.
// E (admin@acme.test) adds an organisation app; A owns a team with B and adds its tab to a channel. The tab's page is an https page
// the browser is given by the test (Playwright routes tab-nt.example.test), loading BlueChat's own tab SDK from the same host.
// No app is registered in BlueID dev for SSO, so getAuthToken answers with BlueChat's refusal; tokens are AppTabsTests' part.
//   PASSWORD=… node accept/apps.mjs
import { readFileSync } from 'node:fs';
import { runGroup, signIn, api, base, until, fits, blueIdPortal } from './lib.mjs';
import { loginA, loginB } from './chat-lib.mjs';

const loginE = 'admin@acme.test';
const run = Date.now() % 100000;
const host = 'https://tab-nt.example.test';
const sdk = readFileSync(new URL('../../../web/public/sdk/bluechat-tabs.js', import.meta.url), 'utf8');
// The tab: shows what BlueChat tells it, and what getAuthToken answered.
const tabPage = `<!doctype html><meta charset="utf-8"><title>Tab NT</title><script src="${host}/sdk.js"></script>
<p id="context">…</p><p id="token">…</p><p id="theme">…</p>
<script>
  BlueChatTabs.onThemeChange((t) => { document.getElementById('theme').textContent = 'changed ' + t; })
    .then((t) => { const p = document.getElementById('theme'); if (p.textContent === '…') p.textContent = 'now ' + t; });
  BlueChatTabs.getContext().then((c) => { document.getElementById('context').textContent = JSON.stringify(c); },
    (e) => { document.getElementById('context').textContent = 'error ' + e.code; });
  // The token's audience only (the token itself stays in the page).
  BlueChatTabs.getAuthToken().then((t) => { document.getElementById('token').textContent = 'token ' + JSON.parse(atob(t.token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))).aud; },
    (e) => { document.getElementById('token').textContent = 'error ' + e.code; });
</script>`;

async function serveTab(page) {
  await page.context().route(`${host}/**`, (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/sdk.js') return route.fulfill({ status: 200, contentType: 'text/javascript', body: sdk });
    return route.fulfill({ status: 200, contentType: 'text/html; charset=utf-8', body: tabPage });
  });
}
async function channel(page, x) {
  await page.goto(`${base}/teams?team=${x.teamId}&channel=${x.channelId}`);
  const region = page.getByRole('region', { name: 'Chung', exact: true });
  await region.getByRole('heading', { name: 'Chung', exact: true }).waitFor();
  return region;
}
const appsSection = async (e) => {
  await e.goto(`${base}/admin?s=apps`);
  const s = e.getByRole('region', { name: 'Ứng dụng', exact: true });
  await s.getByRole('heading', { name: 'Ứng dụng', exact: true }).waitFor();
  return s;
};

async function setup(size) {
  const [a, b, e] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginE, size)];
  for (const p of [a, b]) await serveTab(p);
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb] = [await me(a), await me(b)];
  const teamName = `Nhóm ứng dụng ${run} ${size.name}`;
  const made = (await api(a, 'POST', '/api/v1/teams', { name: teamName, firstChannelName: 'Chung', memberIds: [mb.userId] })).body.data;
  const channelId = ((await api(a, 'GET', `/api/v1/teams/${made.id}`)).body.data.channels ?? []).find((c) => c.name === 'Chung').id;
  const appName = `Ứng dụng NT ${run} ${size.name}`;
  const blueIdApps = [];
  return { page: a, a, b, e, ma, mb, size, teamId: made.id, teamName, channelId, appName, blueIdApps,
    close: async () => {
      for (const id of blueIdApps) {
        await blueIdPortal(loginE, async (app) => (await fetch(`/admin/v1/applications/${app}`, { method: 'DELETE', headers: { 'X-BlueID-CSRF': '1' } })).status, id)
          .catch(() => undefined);
      }
      for (const p of ((await api(e, 'GET', '/api/v1/admin/policies?type=4')).body?.data ?? []).filter((x) => /^NT chặn /.test(x.name))) {
        await api(e, 'DELETE', `/api/v1/admin/policies/${p.id}`).catch(() => undefined);
      }
      for (const p of ((await api(e, 'GET', '/api/v1/admin/policies?type=5')).body?.data ?? []).filter((x) => /^NT gửi ứng dụng /.test(x.name))) {
        await api(e, 'DELETE', `/api/v1/admin/policies/${p.id}`).catch(() => undefined);
      }
      for (const app of ((await api(e, 'GET', '/api/v1/admin/apps')).body?.data ?? []).filter((x) => /^Ứng dụng NT /.test(x.name))) {
        await api(e, 'DELETE', `/api/v1/admin/apps/${app.id}`).catch(() => undefined);
      }
      await api(e, 'DELETE', `/api/v1/admin/teams/${made.id}`).catch(() => undefined);
      for (const p of [a, b, e]) await p.context().close();
    } };
}

const rows = [
  { id: 'T-213', title: 'Ứng dụng tab của tổ chức: quản trị thêm (mã BlueID, trang https, miền hợp lệ); tab trong kênh nhận ngữ cảnh qua SDK; xin thẻ khi BlueID chưa đăng ký ứng dụng thì bị từ chối rõ', shot: true, async check(x) {
    const { a, b, e, mb, appName, teamName } = x;
    const s = await appsSection(e);
    await s.getByRole('button', { name: 'Thêm ứng dụng' }).click();
    const form = s.getByRole('form', { name: 'Ứng dụng' });
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(appName);
    await form.getByRole('textbox', { name: 'Mô tả' }).fill('Ứng dụng thử của nghiệm thu');
    await form.getByRole('textbox', { name: 'Mã ứng dụng BlueID' }).fill(`nt-tab-${run}`);
    // Only https pages are taken.
    await form.getByRole('textbox', { name: 'Trang của tab (https)' }).fill('http://tab-nt.example.test/tab.html');
    const save = form.getByRole('button', { name: /Lưu/ });
    if (await save.isEnabled()) throw new Error('an http tab page can be saved');
    await form.getByRole('textbox', { name: 'Trang của tab (https)' }).fill(`${host}/tab.html`);
    await form.getByRole('textbox', { name: 'Tên miền hợp lệ (mỗi dòng một tên miền)' }).fill('login.example.test');
    await fits(e);
    await save.click();
    const row = s.locator('.bc-admin-list > li').filter({ hasText: appName });
    await row.waitFor();

    // A adds its tab to the channel; it sits beside the channel's own tabs and shows the page in a frame.
    const region = await channel(a, x);
    await region.getByRole('button', { name: 'Thêm tab trang web' }).click();
    const add = region.locator('form.bc-channel-addtab').last();
    await add.getByRole('combobox', { name: 'Loại tab' }).selectOption({ label: appName });
    await add.getByRole('textbox', { name: 'Tên tab' }).fill(`Tab NT ${x.size.name}`);
    await add.getByRole('button', { name: 'Thêm tab' }).click();
    const tabs = region.getByRole('tablist');
    await tabs.getByRole('tab', { name: `Tab NT ${x.size.name}` }).click();
    const frame = a.frameLocator("iframe.bc-app-tab");
    const context = frame.locator('#context');
    const logs = [];
    a.on('console', (m) => logs.push(m.text()));
    await until(async () => (await context.innerText().catch(() => '…')) !== '…', 'the tab got its context', 20000).catch(async () => {
      const frames = a.frames().map((f) => f.url());
      throw new Error(`no context; frames ${frames.join(' ')}; body ${await frame.locator('body').innerText().catch((e) => e.message)}; console ${logs.join(' | ')}`);
    });
    const told = JSON.parse(await context.innerText());
    const text = JSON.stringify(told);
    for (const want of [teamName, 'Chung', x.ma.displayName]) if (!text.includes(want)) throw new Error(`the context lacks ${want}: ${text}`);
    await until(async () => (await frame.locator('#token').innerText().catch(() => '…')).startsWith('error app_sso'), 'getAuthToken refused', 20000);
    // The theme changes (here from A's other device): the page that asked hears it (D87).
    await until(async () => (await frame.locator('#theme').innerText().catch(() => '…')).startsWith('now '), 'the tab heard the theme now', 20000);
    const settings = (await api(a, 'GET', '/api/v1/me/settings')).body.data;
    const other = settings.theme === 'dark' ? 'contrast' : 'dark';
    await api(a, 'PUT', '/api/v1/me/settings', { ...settings, theme: other });
    try {
      await until(async () => (await frame.locator('#theme').innerText().catch(() => '…')) === `changed ${other}`, 'the tab heard the theme change', 20000);
    } finally {
      await api(a, 'PUT', '/api/v1/me/settings', { ...settings });
    }
    await until(async () => (await frame.locator('#theme').innerText().catch(() => '…')) === `changed ${settings.theme}`, 'the tab heard the theme back', 20000);
    await fits(a);
    // B, a member, sees the same tab.
    const theirs = await channel(b, x);
    await theirs.getByRole('tablist').getByRole('tab', { name: `Tab NT ${x.size.name}` }).click();
    await until(async () => (await b.frameLocator("iframe.bc-app-tab").locator('#context').innerText().catch(() => '…')).includes(mb.displayName),
      'B\'s tab got B\'s context', 20000);
  } },
  { id: 'T-213-sso', title: 'SSO của tab: ứng dụng đăng ký ở BlueID (API bật, cho phép sẵn BlueChat) — trang của tab xin thẻ và nhận thẻ của người đang xem cho API của ứng dụng', shot: true, async check(x) {
    const { a, b, e, mb, size, blueIdApps } = x;
    // BlueID: the tab app's registration with its API (api://{clientId}) pre-authorizing BlueChat (contract 9.1).
    const registered = await blueIdPortal(loginE, async ([name]) => {
      const csrf = { 'Content-Type': 'application/json', 'X-BlueID-CSRF': '1' };
      const made = await (await fetch('/admin/v1/applications', { method: 'POST', headers: csrf,
        body: JSON.stringify({ name, kind: 'confidential', redirectUris: ['https://tab-nt.example.test/signin'], scopes: [], secretDays: 1 }) })).json();
      if (!made.success) return { error: JSON.stringify(made) };
      const api = await fetch(`/admin/v1/applications/${made.data.app.id}/api`, { method: 'PUT', headers: csrf,
        body: JSON.stringify({ enabled: true, preAuthorizedResources: ['https://api.chat.blue.test'] }) });
      return { id: made.data.app.id, clientId: made.data.app.clientId, api: api.status, apiBody: await api.text() };
    }, [`Tab SSO NT ${run} ${size.name}`]);
    if (registered.id) blueIdApps.push(registered.id);
    if (registered.error || registered.api !== 200) throw new Error(`BlueID did not register the tab app: ${JSON.stringify(registered)}`);
    const name = `Ứng dụng NT sso ${run} ${size.name}`;
    const app = (await api(e, 'POST', '/api/v1/admin/apps', { name, description: null, blueIdClientId: registered.clientId,
      contentUrl: `${host}/sso.html`, validDomains: [], enabled: true })).body.data;
    const tabName = `SSO NT ${size.name}`;
    const tab = (await api(a, 'POST', `/api/v1/teams/${x.teamId}/channels/${x.channelId}/tabs`, { name: tabName, appId: app.id })).body.data;
    for (const [who, page] of [['A', a], ['B', b]]) {
      const region = await channel(page, x);
      await region.getByRole('tablist').getByRole('tab', { name: tabName }).click();
      const token = page.frameLocator('iframe.bc-app-tab').locator('#token');
      await until(async () => (await token.innerText().catch(() => '…')) !== '…', `${who}'s tab asked for a token`, 30000);
      const got = await token.innerText();
      if (got !== `token api://${registered.clientId}`) throw new Error(`${who}'s tab got "${got}"`);
    }
    // B's token is B's: the context the page shows names B.
    if (!(await b.frameLocator('iframe.bc-app-tab').locator('#context').innerText()).includes(mb.displayName)) throw new Error("B's tab shows someone else");
    await fits(a);
    await api(a, 'DELETE', `/api/v1/teams/${x.teamId}/channels/${x.channelId}/tabs/${tab.id}`);
  } },
  { id: 'T-086', title: 'Tab ứng dụng trong kênh: đổi tên, gỡ; chủ nhóm làm, thành viên thấy theo', shot: true, async check(x) {
    const { a, b, size } = x;
    const region = await channel(a, x);
    const tabs = region.getByRole('tablist');
    await tabs.getByRole('tab', { name: `Tab NT ${size.name}` }).waitFor();
    await region.getByRole('button', { name: `Đổi tên Tab NT ${size.name}` }).click();
    const rename = region.getByRole('form', { name: 'Đổi tên tab' });
    await rename.getByRole('textbox', { name: 'Tên tab' }).fill(`Bảng NT ${size.name}`);
    await rename.getByRole('button', { name: 'Lưu', exact: true }).click();
    await tabs.getByRole('tab', { name: `Bảng NT ${size.name}` }).waitFor();
    await fits(a);
    const theirs = await channel(b, x);
    await theirs.getByRole('tablist').getByRole('tab', { name: `Bảng NT ${size.name}` }).waitFor();
    await region.getByRole('button', { name: `Bỏ tab Bảng NT ${size.name}` }).click();
    await tabs.getByRole('tab', { name: `Bảng NT ${size.name}` }).waitFor({ state: 'detached' });
    const after = await channel(b, x);
    if (await after.getByRole('tab', { name: `Bảng NT ${size.name}` }).count()) throw new Error('B still sees the removed tab');
  } },
  { id: 'T-086-chat', title: 'Tab ứng dụng trong chat: thêm, mở trong khung ngay trong chat (ngữ cảnh có chat), đổi tên, gỡ; người kia thấy theo', shot: true, async check(x) {
    const { a, b, ma, mb, appName, size } = x;
    const direct = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
    await api(a, 'POST', `/api/v1/chats/${direct}/messages`, { clientMessageId: crypto.randomUUID(), text: `tab ứng dụng ${run} ${size.name}` });
    await a.goto(`${base}/chat?c=${direct}`);
    await a.getByRole('heading', { name: mb.displayName, exact: true }).waitFor();
    const tabs = a.getByRole('tablist', { name: 'Các mục của chat' });
    await tabs.getByRole('button', { name: 'Thêm tab trang web' }).click();
    const add = a.getByRole('form', { name: 'Thêm tab trang web' });
    await add.getByRole('combobox', { name: 'Loại tab' }).selectOption({ label: appName });
    await add.getByRole('textbox', { name: 'Tên tab' }).fill(`Chat NT ${size.name}`);
    if (await add.getByRole('textbox', { name: 'Địa chỉ trang web' }).count()) throw new Error('an app tab asks for an address');
    await add.getByRole('button', { name: 'Thêm tab' }).click();
    await tabs.getByRole('tab', { name: `Chat NT ${size.name}` }).click();
    const frame = a.frameLocator('iframe.bc-app-tab');
    await until(async () => (await frame.locator('#context').innerText().catch(() => '…')) !== '…', 'the chat tab got its context', 20000);
    const told = JSON.parse(await frame.locator('#context').innerText());
    if (told.chat?.id !== direct || told.user?.displayName !== ma.displayName || told.channel) throw new Error(`the context is ${JSON.stringify(told)}`);
    await fits(a);
    await a.screenshot({ path: `accept/out/apps-T-086-chat-${size.name}-frame.png` });
    // Back to the messages and the composer is there.
    await tabs.getByRole('tab', { name: 'Trò chuyện' }).click();
    await a.getByRole('form', { name: 'Soạn tin nhắn' }).getByRole('textbox', { name: 'Soạn tin nhắn' }).waitFor();

    await b.goto(`${base}/chat?c=${direct}`);
    await b.getByRole('heading', { name: ma.displayName, exact: true }).waitFor();
    const theirs = b.getByRole('tablist', { name: 'Các mục của chat' });
    await theirs.getByRole('tab', { name: `Chat NT ${size.name}` }).click();
    await until(async () => (await b.frameLocator('iframe.bc-app-tab').locator('#context').innerText().catch(() => '…')).includes(mb.displayName),
      "B's chat tab got B's context", 20000);

    await tabs.getByRole('button', { name: `Đổi tên Chat NT ${size.name}` }).click();
    const rename = a.getByRole('form', { name: 'Đổi tên tab' });
    await rename.getByRole('textbox', { name: 'Tên tab' }).fill(`Bảng chat NT ${size.name}`);
    await rename.getByRole('button', { name: 'Lưu', exact: true }).click();
    await theirs.getByRole('tab', { name: `Bảng chat NT ${size.name}` }).waitFor();
    await tabs.getByRole('button', { name: `Bỏ tab Bảng chat NT ${size.name}` }).click();
    await theirs.getByRole('tab', { name: `Bảng chat NT ${size.name}` }).waitFor({ state: 'detached' });
    // B was looking at the tab: back to the messages.
    await theirs.getByRole('tab', { name: 'Trò chuyện', selected: true }).waitFor();
  } },
  { id: 'T-214-block', title: 'Chính sách quyền ứng dụng chặn một ứng dụng của tổ chức cho một người: người đó không thấy tab, không thêm được; người khác vẫn dùng', shot: true, async check(x) {
    const { a, b, e, mb, appName, size } = x;
    const appId = ((await api(e, 'GET', '/api/v1/admin/apps')).body.data ?? []).find((app) => app.name === appName).id;
    const tabName = `Chặn NT ${size.name}`;
    const tab = (await api(a, 'POST', `/api/v1/teams/${x.teamId}/channels/${x.channelId}/tabs`, { name: tabName, appId })).body.data;
    const policyName = `NT chặn ${run} ${size.name}`;
    await e.goto(`${base}/admin?s=policies`);
    const policies = e.getByRole('region', { name: 'Chính sách', exact: true });
    await policies.getByRole('tab', { name: 'Ứng dụng', exact: true }).click();
    await policies.getByRole('button', { name: 'Chính sách mới', exact: true }).click();
    const form = policies.getByRole('form', { name: 'Cài đặt chính sách' });
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(policyName);
    await form.getByRole('checkbox', { name: appName, exact: true }).check();
    await fits(e);
    await form.getByRole('button', { name: 'Lưu', exact: true }).click();
    await form.waitFor({ state: 'detached' });
    const row = policies.locator('.bc-admin-list > li').filter({ has: e.getByText(policyName, { exact: true }) });
    await row.getByRole('button', { name: 'Gán', exact: true }).click();
    const box = policies.getByRole('group', { name: `Gán ${policyName}` });
    await box.getByRole('textbox', { name: 'Người' }).fill(loginB);
    await box.getByRole('button', { name: new RegExp(`^${mb.displayName}`) }).first().click();
    await box.getByRole('listitem').filter({ hasText: mb.displayName }).waitFor();
    await box.getByRole('button', { name: 'Gán', exact: true }).click();
    await row.getByText('1 người được gán').waitFor();

    // B: no tab, nothing of the app to add; A keeps it.
    const theirs = await channel(b, x);
    await theirs.getByRole('tab', { name: 'Bài đăng' }).waitFor();
    if (await theirs.getByRole('tab', { name: tabName }).count()) throw new Error('B sees the tab of an app blocked for them');
    const direct = (await api(b, 'POST', '/api/v1/chats/direct', { userId: x.ma.userId })).body.data.id;
    await b.goto(`${base}/chat?c=${direct}`);
    await b.getByRole('heading', { name: x.ma.displayName, exact: true }).waitFor();
    await b.getByRole('tablist', { name: 'Các mục của chat' }).getByRole('button', { name: 'Thêm tab trang web' }).click();
    await b.getByRole('form', { name: 'Thêm tab trang web' }).getByRole('textbox', { name: 'Tên tab' }).waitFor();
    if (await b.getByRole('option', { name: appName }).count()) throw new Error('B may add an app blocked for them');
    await fits(b);
    await (await channel(a, x)).getByRole('tablist').getByRole('tab', { name: tabName }).waitFor();

    // Policy gone: B sees the tab again.
    await api(e, 'DELETE', `/api/v1/admin/policies/${((await api(e, 'GET', '/api/v1/admin/policies?type=4')).body.data ?? []).find((p) => p.name === policyName).id}`);
    await (await channel(b, x)).getByRole('tablist').getByRole('tab', { name: tabName }).waitFor();
    await api(a, 'DELETE', `/api/v1/teams/${x.teamId}/channels/${x.channelId}/tabs/${tab.id}`);
  } },
  { id: 'T-214-submit', title: 'Duyệt ứng dụng tuỳ chỉnh: người được phép gửi ứng dụng, quản trị viên xuất bản; bản cập nhật bị từ chối (có lý do) thì bản cũ giữ nguyên', shot: true, async check(x) {
    const { a, e, ma, size } = x;
    const name = `Ứng dụng NT gửi ${run} ${size.name}`;
    // Without the app setup policy's upload setting there is nothing to send from.
    await a.goto(`${base}/apps`);
    await a.getByRole('button', { name: /Webhook đến/ }).first().waitFor();
    if (await a.getByRole('button', { name: 'Ứng dụng tuỳ chỉnh của bạn' }).count()) throw new Error('A may send apps without the policy');
    const policy = (await api(e, 'POST', '/api/v1/admin/policies', { type: 5, name: `NT gửi ứng dụng ${run} ${size.name}`, settings: { uploadCustomApps: true } })).body.data;
    await api(e, 'POST', `/api/v1/admin/policies/${policy.id}/assignments`, { userIds: [ma.userId] });

    // A sends an app.
    await until(async () => (await api(a, 'GET', '/api/v1/me')).body.data.appSetup?.uploadCustomApps === true, 'the policy reached A', 90000);
    await a.goto(`${base}/apps`);
    await a.getByRole('button', { name: 'Ứng dụng tuỳ chỉnh của bạn' }).click();
    const mine = a.getByRole('article', { name: 'Ứng dụng tuỳ chỉnh của bạn' });
    await mine.getByRole('button', { name: 'Gửi ứng dụng để duyệt' }).click();
    const form = mine.getByRole('form', { name: 'Gửi ứng dụng để duyệt' });
    await form.getByRole('textbox', { name: 'Tên', exact: true }).fill(name);
    await form.getByRole('textbox', { name: 'Mô tả' }).fill('Ứng dụng gửi duyệt của nghiệm thu');
    await form.getByRole('textbox', { name: 'Mã ứng dụng BlueID' }).fill(`nt-sent-${run}`);
    await form.getByRole('textbox', { name: 'Trang của tab (https)' }).fill(`${host}/sent.html`);
    await fits(a);
    await form.getByRole('button', { name: 'Gửi duyệt' }).click();
    const item = mine.getByRole('listitem').filter({ hasText: name }).filter({ hasText: '/sent.html' });
    await item.getByText('Chờ duyệt', { exact: true }).waitFor();
    if (((await api(a, 'GET', '/api/v1/apps')).body.data ?? []).some((app) => app.name === name)) throw new Error('a waiting app can be added');

    // E sees it waiting, with who sent it, and publishes it.
    const s = await appsSection(e);
    const waiting = s.getByRole('region', { name: 'Chờ duyệt' });
    const row = waiting.getByRole('listitem').filter({ hasText: name });
    await row.getByText(`do ${ma.displayName} gửi`).waitFor();
    await row.getByText('Ứng dụng mới', { exact: true }).waitFor();
    await fits(e);
    await row.getByRole('button', { name: 'Xuất bản' }).click();
    await row.waitFor({ state: 'detached' });
    await s.locator('.bc-admin-list > li').filter({ hasText: name }).first().waitFor();
    await a.reload();
    await a.getByRole('button', { name: 'Ứng dụng tuỳ chỉnh của bạn' }).click();
    await item.getByText('Đã xuất bản', { exact: true }).waitFor();
    await until(async () => ((await api(a, 'GET', '/api/v1/apps')).body.data ?? []).some((app) => app.name === name), 'the published app can be added');

    // A sends an update; E rejects it with a reason; the published page stays.
    await item.getByRole('button', { name: 'Gửi bản cập nhật' }).click();
    const update = mine.getByRole('form', { name: 'Gửi bản cập nhật' });
    await update.getByRole('textbox', { name: 'Trang của tab (https)' }).fill(`${host}/sent-v2.html`);
    await update.getByRole('button', { name: 'Gửi duyệt' }).click();
    const updated = mine.getByRole('listitem').filter({ hasText: name }).filter({ hasText: 'sent-v2' });
    await updated.getByText('Chờ duyệt', { exact: true }).waitFor();
    const s2 = await appsSection(e);
    const pending = s2.getByRole('region', { name: 'Chờ duyệt' }).getByRole('listitem').filter({ hasText: name }).filter({ hasText: 'sent-v2' });
    await pending.getByText(`Bản cập nhật của ${name}`).waitFor();
    await pending.getByRole('button', { name: 'Từ chối' }).click();
    const reject = pending.getByRole('form', { name: 'Từ chối' });
    await reject.getByRole('textbox', { name: 'Lý do (người gửi thấy được)' }).fill('Trang v2 chưa sẵn sàng');
    await fits(e);
    await reject.getByRole('button', { name: 'Từ chối' }).click();
    await pending.waitFor({ state: 'detached' });
    await a.reload();
    await a.getByRole('button', { name: 'Ứng dụng tuỳ chỉnh của bạn' }).click();
    const rejected = updated;
    await rejected.getByText('Bị từ chối', { exact: true }).waitFor();
    await rejected.getByText('Lý do: Trang v2 chưa sẵn sàng').waitFor();
    const still = ((await api(a, 'GET', '/api/v1/apps')).body.data ?? []).find((app) => app.name === name);
    if (!still?.contentUrl.endsWith('/sent.html')) throw new Error(`the rejected update changed the app: ${JSON.stringify(still)}`);
    await fits(a);
  } },
  { id: 'T-214', title: 'Quản lý ứng dụng trong tenant: tắt ứng dụng thì tab của nó ẩn và không thêm được; bật lại thì hiện; xoá thì tab đi theo', shot: true, async check(x) {
    const { a, b, e, appName, size } = x;
    const region = await channel(a, x);
    await region.getByRole('button', { name: 'Thêm tab trang web' }).click();
    const add = region.locator('form.bc-channel-addtab').last();
    await add.getByRole('combobox', { name: 'Loại tab' }).selectOption({ label: appName });
    await add.getByRole('textbox', { name: 'Tên tab' }).fill(`Tab tắt NT ${size.name}`);
    await add.getByRole('button', { name: 'Thêm tab' }).click();
    await region.getByRole('tablist').getByRole('tab', { name: `Tab tắt NT ${size.name}` }).waitFor();

    const s = await appsSection(e);
    const row = s.locator('.bc-admin-list > li').filter({ hasText: appName });
    await row.getByRole('button', { name: 'Tắt', exact: true }).click();
    await row.getByText('Đang tắt').waitFor();
    const theirs = await channel(b, x);
    await theirs.getByRole('heading', { name: 'Chung', exact: true }).waitFor();
    if (await theirs.getByRole('tab', { name: `Tab tắt NT ${size.name}` }).count()) throw new Error('the tab of an app turned off is shown');
    const again = await channel(a, x);
    await again.getByRole('button', { name: 'Thêm tab trang web' }).click();
    const kinds = again.locator('form.bc-channel-addtab').last().getByRole('combobox', { name: 'Loại tab' });
    if (await kinds.count() && await kinds.getByRole('option', { name: appName }).count()) throw new Error('an app turned off can be added');

    await (await appsSection(e)).locator('.bc-admin-list > li').filter({ hasText: appName }).getByRole('button', { name: 'Bật', exact: true }).click();
    await (await channel(b, x)).getByRole('tablist').getByRole('tab', { name: `Tab tắt NT ${size.name}` }).waitFor();
    const s2 = await appsSection(e);
    e.once('dialog', (dlg) => dlg.accept());
    await s2.locator('.bc-admin-list > li').filter({ hasText: appName }).getByRole('button', { name: 'Xoá', exact: true }).click();
    await s2.locator('.bc-admin-list > li').filter({ hasText: appName }).waitFor({ state: 'detached' });
    const gone = await channel(b, x);
    await gone.getByRole('heading', { name: 'Chung', exact: true }).waitFor();
    if (await gone.getByRole('tab', { name: `Tab tắt NT ${size.name}` }).count()) throw new Error('a deleted app\'s tab is shown');
  } },
];

await runGroup('apps', setup, rows, { only: process.env.ONLY });
