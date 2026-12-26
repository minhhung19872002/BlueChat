// Acceptance group "shell" (docs/doi-chieu-teams.md: T-200, T-201, T-202) through the web app against BlueID dev, at both sizes.
// Shortcuts from the keyboard, appearance settings applied at once and carried to another session of the same person, and
// the installable app with every main screen fitting the window.
//   PASSWORD=… node accept/shell.mjs
import { runGroup, signIn, api, base, until, fits } from './lib.mjs';
import { loginA, loginB } from './chat-lib.mjs';

const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
// Ant Design hides the radio input itself under its label: click the label, as a person does.
const pick = async (page, name) => { await page.locator('label').filter({ has: page.getByRole('radio', { name, exact: true }) }).click(); await until(() => page.getByRole('radio', { name, exact: true }).isChecked(), `${name} chosen`); };
const root = (page) => page.evaluate(() => ({ theme: document.documentElement.dataset.theme, density: document.documentElement.dataset.density,
  font: document.documentElement.style.fontSize }));

async function setup(size) {
  const a = await signIn(loginA, size);
  const b = await signIn(loginB, size);
  const mb = (await api(b, 'GET', '/api/v1/me')).body.data;
  const settings = (await api(a, 'GET', '/api/v1/me/settings')).body.data;
  return { page: a, a, b, mb, size, settings,
    close: async () => {
      const leave = control(a, 'Rời cuộc gọi');
      if (await leave.isVisible().catch(() => false)) await leave.click().catch(() => undefined);
      // The person's own appearance as it was.
      await api(a, 'PUT', '/api/v1/me/settings', settings);
      for (const p of [a, b]) await p.context().close();
    } };
}

const rows = [
  { id: 'T-200', title: 'Phím tắt: bảng Ctrl+., cài đặt, tìm, chuyển ứng dụng, tìm trong chat, micro/camera/giơ tay', async check(x) {
    const { a, mb } = x;
    await a.goto(`${base}/activity`);
    await a.getByRole('navigation', { name: 'Ứng dụng' }).waitFor();
    // Ctrl+. lists the shortcuts that exist.
    await a.keyboard.press('Control+.');
    const dialog = a.getByRole('dialog', { name: 'Phím tắt' });
    await dialog.waitFor();
    for (const text of ['Hiện danh sách phím tắt', 'Mở cài đặt', 'Tới ô tìm kiếm', 'Mở Trò chuyện', 'Tìm trong chat đang mở', 'Giơ/hạ tay (trong cuộc họp)']) {
      await dialog.getByText(text, { exact: true }).first().waitFor(); // Ctrl+. and Alt+/ share a text
    }
    await dialog.getByText('Ctrl+Shift+2', { exact: true }).waitFor();
    // The dialog takes the focus as it opens (so Esc reaches it), as any dialog opened from the keyboard.
    await until(() => a.evaluate(() => Boolean(document.activeElement?.closest('[role=dialog]'))), 'the shortcuts dialog has the focus');
    await a.keyboard.press('Escape');
    await dialog.waitFor({ state: 'hidden' });
    // Ctrl+, settings; Ctrl+Shift+n the rail's apps in order; Ctrl+E the search box.
    await a.keyboard.press('Control+,');
    await a.waitForURL(/\/settings/);
    await a.getByRole('heading', { name: 'Cài đặt', level: 1 }).waitFor();
    await a.keyboard.press('Control+Shift+3');
    await a.waitForURL(/\/teams/);
    await a.keyboard.press('Control+Shift+4');
    await a.waitForURL(/\/calendar/);
    await a.keyboard.press('Control+e');
    await until(async () => (await a.evaluate(() => document.activeElement?.getAttribute('placeholder') ?? '')).startsWith('Tìm kiếm'), 'Ctrl+E puts the caret in search');
    await a.keyboard.press('Escape');
    // Ctrl+F in an open chat searches that chat, not the page.
    const chat = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data;
    await a.keyboard.press('Control+Shift+2');
    await a.waitForURL(/\/chat/);
    await a.goto(`${base}/chat?c=${chat.id}`);
    await a.getByRole('form', { name: 'Soạn tin nhắn' }).waitFor();
    await a.keyboard.press('Control+f');
    const find = a.getByRole('textbox', { name: 'Tìm trong chat này' });
    await find.waitFor();
    if (!(await find.evaluate((el) => el === document.activeElement))) throw new Error('Ctrl+F did not put the caret in the chat search');
    // In a meeting: Ctrl+Shift+M microphone, Ctrl+Shift+O camera, Ctrl+Shift+K hand.
    const title = `Phím tắt ${run} ${x.size.name}`;
    const team = (await api(a, 'POST', '/api/v1/teams', { name: `Nhóm phím ${run} ${x.size.name}`, firstChannelName: 'Chung', memberIds: [] })).body.data;
    const channelId = (await api(a, 'GET', `/api/v1/teams/${team.id}`)).body.data.channels[0].id;
    await a.goto(`${base}/teams?team=${team.id}&channel=${channelId}`);
    const region = a.getByRole('region', { name: 'Chung', exact: true });
    await region.getByRole('button', { name: 'Họp ngay' }).click();
    await region.getByRole('form', { name: 'Họp ngay' }).getByRole('textbox', { name: 'Tên cuộc họp' }).fill(title);
    await region.getByRole('form', { name: 'Họp ngay' }).getByRole('button', { name: 'Bắt đầu họp' }).click();
    await a.getByRole('region', { name: `Tham gia ${title}` }).getByRole('button', { name: 'Vào ngay' }).click();
    await callView(a).getByText('Bạn là người tổ chức').waitFor({ timeout: 30000 });
    await control(a, 'Tắt micro').waitFor();
    await a.keyboard.press('Control+Shift+M');
    await control(a, 'Bật micro').waitFor();
    await a.keyboard.press('Control+Shift+M');
    await control(a, 'Tắt micro').waitFor();
    await control(a, 'Tắt camera').waitFor();
    await a.keyboard.press('Control+Shift+O');
    await control(a, 'Bật camera').waitFor();
    await a.keyboard.press('Control+Shift+K');
    await control(a, 'Hạ tay').waitFor();
    await a.keyboard.press('Control+Shift+K');
    await control(a, 'Giơ tay').waitFor();
    await control(a, 'Rời cuộc gọi').click();
    await api(a, 'DELETE', `/api/v1/teams/${team.id}`);
  } },
  { id: 'T-201', title: 'Giao diện sáng/tối/tương phản cao, mật độ, cỡ chữ: áp ngay, lưu, sang phiên khác', shot: true, async check(x) {
    const { a, size } = x;
    // A second session of the same person (another browser), open on Chat.
    const other = await signIn(loginA, size);
    try {
      await other.goto(`${base}/chat`);
      await a.goto(`${base}/settings#appearance`);
      await a.getByRole('heading', { name: 'Cài đặt', level: 1 }).waitFor();
      await pick(a, 'Sáng');
      await pick(a, 'Thoải mái');
      await pick(a, '100%');
      await until(async () => (await root(a)).theme === 'light', 'light first');
      const lightBg = await a.evaluate(() => getComputedStyle(document.body).backgroundColor);
      await pick(a, 'Tối');
      await until(async () => (await root(a)).theme === 'dark', 'dark at once');
      const darkBg = await a.evaluate(() => getComputedStyle(document.body).backgroundColor);
      if (darkBg === lightBg) throw new Error(`the page looks the same dark and light (${darkBg})`);
      await pick(a, 'Tương phản cao');
      await until(async () => (await root(a)).theme === 'contrast', 'high contrast at once');
      await pick(a, 'Gọn');
      await until(async () => (await root(a)).density === 'compact', 'compact at once');
      await pick(a, '125%');
      await until(async () => (await root(a)).font === '125%', 'larger text at once');
      // The other session follows without reloading.
      await until(async () => JSON.stringify(await root(other)) === JSON.stringify({ theme: 'contrast', density: 'compact', font: '125%' }),
        'the other session follows', 20000);
      // Kept: after reloading it is still so.
      await a.reload();
      await a.getByRole('heading', { name: 'Cài đặt', level: 1 }).waitFor();
      const kept = await root(a);
      if (kept.theme !== 'contrast' || kept.density !== 'compact' || kept.font !== '125%') throw new Error(`not kept: ${JSON.stringify(kept)}`);
      const fit = await fits(a);
      if (!fit.ok) throw new Error(`larger text scrolls sideways: ${fit.scroll} > ${fit.width} (${fit.wide.join(', ')})`);
    } finally {
      await other.context().close();
    }
  } },
  { id: 'T-202', title: 'Ứng dụng cài được (PWA); mọi màn chính vừa khung ở cả hai cỡ, thanh ứng dụng xuống đáy trên điện thoại', async check(x) {
    const { a, size } = x;
    await a.goto(`${base}/activity`);
    const rail = a.getByRole('navigation', { name: 'Ứng dụng' });
    await rail.waitFor();
    // Chromium itself says whether the app can be installed.
    const cdp = await a.context().newCDPSession(a);
    const { installabilityErrors } = await cdp.send('Page.getInstallabilityErrors');
    if (installabilityErrors.length) throw new Error(`not installable: ${JSON.stringify(installabilityErrors)}`);
    const manifest = await (await a.request.get(`${base}/manifest.webmanifest`)).json();
    if (manifest.display !== 'standalone') throw new Error(`display ${manifest.display}`);
    // Where the rail is: down the left on a laptop, along the bottom on a phone.
    const box = await rail.boundingBox();
    if (size.width < 720 ? box.y + box.height < size.height - 2 || box.width < size.width - 2 : box.x > 2 || box.height < size.height / 2) {
      throw new Error(`the rail is at ${JSON.stringify(box)}`);
    }
    for (const path of ['/activity', '/chat', '/teams', '/calendar', '/calls', '/files', '/apps', '/settings']) {
      await a.goto(`${base}${path}`);
      await rail.waitFor();
      await a.waitForLoadState('networkidle').catch(() => undefined);
      const fit = await fits(a);
      if (!fit.ok) throw new Error(`${path} scrolls sideways: ${fit.scroll} > ${fit.width} (${fit.wide.join(', ')})`);
    }
  } },
];

await runGroup('shell', setup, rows, { only: process.env.ONLY?.split(',') });
