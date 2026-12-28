// Acceptance group "calls" (docs/doi-chieu-teams.md 9.1: T-130…T-138) through the web app against BlueID dev and a media node
// run on the host (scripts/dev-blueid.sh media), at both sizes. Browsers use a fake camera and microphone (accept/lib.mjs).
//   PASSWORD=… node accept/calls.mjs   (A, B, C: sample members of acme.test; A and B share a chat, A, B and C a group chat)
import { runGroup, signIn, api, base, until } from './lib.mjs';
import { loginA, loginB, loginC } from './chat-lib.mjs';

const run = Date.now() % 100000;
const callView = (page) => page.getByRole('region', { name: 'Cuộc gọi' });
const control = (page, name) => callView(page).getByRole('button', { name, exact: true }).last();
const ringing = (page) => page.getByRole('alertdialog');
/** Remote tiles that show moving video (frames decoded), not the self view ("Bạn"); sound plays apart, so every video is muted. */
const movingVideo = (page) => page.evaluate(() => [...document.querySelectorAll('.bc-call-tile video')]
  .filter((v) => v.getAttribute('aria-label') !== 'Bạn').map((v) => ({ frames: v.getVideoPlaybackQuality?.().totalVideoFrames ?? 0, width: v.videoWidth })));
const seesVideo = (page) => until(async () => (await movingVideo(page)).some((v) => v.frames >= 30 && v.width > 0), 'moving video from the other side', 30000);
const messagesOf = async (page, chat) => (await api(page, 'GET', `/api/v1/chats/${chat}/messages?beforeSequence=${Number.MAX_SAFE_INTEGER}`)).body.data.messages;
const callsOf = async (page) => (await api(page, 'GET', '/api/v1/calls?limit=20')).body.data;

/** A call that is still open in this chat (an earlier one stays up to 30 s after it empties, D34) is waited out. */
async function noOpenCall(page, chat) {
  await until(async () => !(await callsOf(page)).some((c) => c.conversationId === chat && c.state !== 2), 'no open call', 60000);
}
async function openChat(page, chat, title) {
  await page.goto(`${base}/chat?c=${chat}`);
  await page.getByRole('heading', { name: title, exact: true }).waitFor();
}
/** A calls from the chat header; the other side's ringing pop-up is returned. */
async function call(x, from, chat, title, video, to) {
  // A row that failed may have left people in a call: everyone leaves first.
  await leave(x.a, x.b, x.c);
  await noOpenCall(from, x.direct);
  await noOpenCall(from, x.group);
  await openChat(from, chat, title);
  await from.getByRole('button', { name: video ? 'Gọi video' : 'Gọi thoại', exact: true }).first().click();
  for (const page of to) await ringing(page).waitFor({ timeout: 20000 });
}
async function leave(...pages) {
  for (const page of pages) {
    const button = control(page, 'Rời cuộc gọi');
    // A call of two ends for both as soon as one leaves: the button may be gone by the time it is clicked.
    if (await button.isVisible().catch(() => false)) await button.click({ timeout: 5000 }).catch(() => undefined);
  }
}
async function ended(page, chat) {
  await until(async () => (await callsOf(page)).find((c) => c.conversationId === chat)?.state === 2, 'the call ended', 60000);
}

async function setup(size) {
  const [a, b, c] = [await signIn(loginA, size), await signIn(loginB, size), await signIn(loginC, size)];
  const me = async (p) => (await api(p, 'GET', '/api/v1/me')).body.data;
  const [ma, mb, mc] = [await me(a), await me(b), await me(c)];
  const direct = (await api(a, 'POST', '/api/v1/chats/direct', { userId: mb.userId })).body.data.id;
  const groupTitle = `Gọi nhóm ${run} ${size.name}`;
  const group = (await api(a, 'POST', '/api/v1/chats/group', { title: groupTitle, participantIds: [mb.userId, mc.userId] })).body.data.id;
  for (const page of [b, c]) await page.goto(`${base}/activity`);
  return { page: a, a, b, c, ma, mb, mc, direct, group, groupTitle,
    close: async () => { await leave(a, b, c); for (const p of [a, b, c]) await p.context().close(); } };
}

const rows = [
  { id: 'T-130', title: 'Gọi video 1-1 từ chat: hình hai chiều, tắt tiếng, tắt camera, rời', shot: true, async check(x) {
    const { a, b, mb, ma, direct } = x;
    await call(x, a, direct, mb.displayName, true, [b]);
    await ringing(b).getByText(`${ma.displayName} đang gọi video cho bạn`).waitFor();
    await ringing(b).getByRole('button', { name: 'Nghe có video' }).click();
    await seesVideo(a);
    await seesVideo(b);
    await control(a, 'Tắt micro').click();
    await control(a, 'Bật micro').waitFor();
    await control(a, 'Tắt camera').click();
    await control(a, 'Bật camera').waitFor();
    await callView(b).getByLabel(`Micro của ${ma.displayName} đang tắt`).first().waitFor();
    await x.a.screenshot({ path: `${(await import('./lib.mjs')).outDir}calls-T-130-${x.size.name}-in-call.png` });
    await leave(a, b);
    await ended(a, direct);
    // The chat keeps the call with its length.
    await openChat(a, direct, mb.displayName);
    await a.getByText(/Cuộc gọi đã kết thúc · /).last().waitFor();
    return a;
  } },
  { id: 'T-135', title: 'Gọi thoại rồi bật camera', async check(x) {
    const { a, b, mb, direct } = x;
    await call(x, a, direct, mb.displayName, false, [b]);
    await ringing(b).getByRole('button', { name: 'Nghe', exact: true }).click();
    await control(a, 'Bật camera').waitFor({ timeout: 30000 });
    await control(a, 'Bật camera').click();
    await control(a, 'Tắt camera').waitFor();
    await seesVideo(b);
  } },
  { id: 'T-137', title: 'Giữ máy, người kia được báo', async check(x) {
    const { a, b } = x;
    await control(a, 'Giữ máy').click();
    await callView(a).getByText('Bạn đang giữ máy').waitFor();
    await callView(b).getByText('Cuộc gọi đang được giữ máy').waitFor({ timeout: 15000 });
    await control(a, 'Tiếp tục').click();
    await until(async () => !(await callView(b).getByText('Cuộc gọi đang được giữ máy').isVisible()), 'resumed', 15000);
  } },
  { id: 'T-136', title: 'Chia sẻ màn hình, chat trong cuộc gọi', async check(x) {
    const { a, b, ma } = x;
    await control(a, 'Chia sẻ màn hình').click();
    await control(a, 'Dừng chia sẻ').waitFor({ timeout: 15000 });
    await callView(b).getByText(`Màn hình của ${ma.displayName}`).first().waitFor({ timeout: 20000 });
    await control(a, 'Dừng chia sẻ').click();
    await control(a, 'Chia sẻ màn hình').waitFor();
    await control(a, 'Trò chuyện').click();
    const box = callView(a).getByRole('textbox', { name: 'Viết tin nhắn' });
    await box.fill(`trong cuộc gọi ${run} ${x.size.name}`);
    await box.press('Enter');
    await control(b, 'Trò chuyện').click();
    await callView(b).getByText(`trong cuộc gọi ${run} ${x.size.name}`).waitFor();
    await control(a, 'Trò chuyện').click();
    await control(b, 'Trò chuyện').click();
  } },
  { id: 'T-134', title: 'Thêm người vào cuộc gọi', async check(x) {
    const { a, b, c, mc, direct } = x;
    if (!(await control(a, 'Thêm người').isVisible())) await control(a, 'Tuỳ chọn khác').click();
    await control(a, 'Thêm người').click();
    const add = a.getByRole('dialog', { name: 'Thêm người' });
    await add.getByRole('textbox', { name: 'Tìm người' }).fill(mc.displayName);
    await add.getByRole('listitem').filter({ hasText: mc.displayName }).getByRole('button', { name: 'Thêm', exact: true }).click();
    await ringing(c).waitFor({ timeout: 20000 });
    await ringing(c).getByRole('button', { name: 'Nghe', exact: true }).click();
    await callView(c).waitFor();
    for (const page of [a, c]) await callView(page).getByText('3 người trong cuộc gọi').waitFor({ timeout: 30000 });
    await callView(c).locator('.bc-call-tile').filter({ hasText: x.ma.displayName }).first().waitFor();
    // Joining the call does not make C a member of the chat.
    if ((await api(c, 'GET', '/api/v1/chats')).body.data.some((chat) => chat.id === direct)) throw new Error('C joined the chat');
    await leave(c, b, a);
    await ended(a, direct);
  } },
  { id: 'T-131', title: 'Gọi nhóm từ chat nhóm', async check(x) {
    const { a, b, c, group, groupTitle } = x;
    await call(x, a, group, groupTitle, true, [b, c]);
    await ringing(b).getByRole('button', { name: 'Nghe có video' }).click();
    await ringing(c).getByRole('button', { name: 'Nghe có video' }).click();
    // Everyone sees the two others move.
    for (const page of [a, b, c]) {
      await until(async () => (await movingVideo(page)).filter((v) => v.frames >= 30 && v.width > 0).length >= 2, 'two moving tiles', 40000);
    }
    await leave(a, b, c);
    await ended(a, group);
  } },
  { id: 'T-132', title: 'Đổ chuông mọi thiết bị; nhận ở một nơi thì nơi kia thôi; từ chối; nhắn lại', async check(x, size) {
    const { a, b, mb, ma, direct } = x;
    // B on a second device: both ring; answering on one stops the other.
    const b2 = await signIn(loginB, size);
    try {
      await b2.goto(`${base}/activity`);
      await call(x, a, direct, mb.displayName, false, [b, b2]);
      await ringing(b).getByRole('button', { name: 'Nghe', exact: true }).click();
      await ringing(b2).waitFor({ state: 'detached', timeout: 15000 });
      await callView(b).waitFor();
      await leave(b, a);
      await ended(a, direct);
      // Declined with a reply: the call ends and the words land in the chat.
      await call(x, a, direct, mb.displayName, false, [b2]);
      await ringing(b2).getByRole('button', { name: 'Nhắn lại' }).click();
      await ringing(b2).getByRole('button', { name: 'Mình đang họp.' }).click();
      await ended(a, direct);
      await openChat(a, direct, mb.displayName);
      await a.getByText('Cuộc gọi của bạn đã bị từ chối.').last().waitFor();
      await a.locator('.bc-chat-message').filter({ hasText: mb.displayName }).filter({ hasText: 'Mình đang họp.' }).last().waitFor({ timeout: 20000 });
    } finally {
      await b2.context().close();
    }
  } },
  { id: 'T-133', title: 'Cuộc gọi nhỡ vào chat và hoạt động', async check(x) {
    const { a, b, ma, mb, direct } = x;
    await call(x, a, direct, mb.displayName, false, [b]);
    // Nobody answers: after 30 seconds the call is missed.
    await ringing(b).waitFor({ state: 'detached', timeout: 60000 });
    await ended(a, direct);
    await openChat(b, direct, ma.displayName);
    await b.getByText(`Cuộc gọi nhỡ từ ${ma.displayName}.`).last().waitFor({ timeout: 20000 });
    await b.goto(`${base}/activity`);
    await b.getByText(`Cuộc gọi nhỡ từ ${ma.displayName}`).first().waitFor({ timeout: 20000 });
  } },
  { id: 'T-138', title: 'Lịch sử cuộc gọi, quay số nhanh', async check(x) {
    const { a, b, mb, direct } = x;
    await a.goto(`${base}/calls`);
    const history = a.getByRole('region', { name: 'Cuộc gọi' }).or(a.locator('.bc-calls')).first();
    await history.getByText('Gọi đi · không ai nghe').first().waitFor();
    await history.getByText(/Gọi đi · \d/).first().waitFor();
    // Speed dial: add B, call from there, take B off again.
    const speed = a.locator('.bc-calls-speed');
    const remove = speed.getByRole('button', { name: `Bỏ ${mb.displayName} khỏi quay số nhanh` });
    if (await remove.count()) await remove.click();
    await speed.getByRole('textbox', { name: 'Thêm người vào quay số nhanh' }).or(speed.locator('input')).first().fill(mb.displayName);
    await speed.getByRole('button', { name: mb.displayName, exact: true }).first().click();
    await remove.waitFor();
    await noOpenCall(a, direct);
    await speed.getByRole('button', { name: `Gọi ${mb.displayName}`, exact: true }).click();
    await ringing(b).waitFor({ timeout: 20000 });
    await ringing(b).getByRole('button', { name: 'Từ chối' }).click();
    await ended(a, direct);
    await a.goto(`${base}/calls`);
    await remove.click();
    await remove.waitFor({ state: 'detached' });
    // Calling back from the history.
    await a.locator('.bc-calls').getByText(/Đã từ chối|Gọi đi/).first().waitFor();
  } },
  { id: 'T-1031', title: 'Cài đặt cuộc gọi ngay ở trang Cuộc gọi', async check(x) {
    const { a } = x;
    await a.goto(`${base}/calls`);
    const forward = a.getByRole('combobox', { name: 'Chuyển tiếp cuộc gọi' });
    await until(async () => await forward.inputValue() === 'none', 'not forwarded at first');
    await forward.selectOption('voicemail');
    await a.waitForTimeout(1000);
    await a.reload();
    await until(async () => await forward.inputValue() === 'voicemail', 'forwarding kept');
    await forward.selectOption('none');
    await a.waitForTimeout(1000);
    await a.getByRole('link', { name: 'Cài đặt khác' }).click();
    await a.getByText('Khi có người gọi 1-1 cho tôi').first().waitFor();
  } },
  { id: 'BUG-235', title: 'Đóng hẳn trang khi đang gọi 1-1: người kia thấy cuộc gọi kết thúc ngay', async check(x) {
    const { a, b, direct, mb, ma } = x;
    await call(x, a, direct, mb.displayName, false, [b]);
    await ringing(b).getByRole('button', { name: 'Nghe', exact: true }).click();
    await control(a, 'Rời cuộc gọi').waitFor();
    await control(b, 'Rời cuộc gọi').waitFor();
    await b.waitForTimeout(3000);
    // The browser asks first; the person closes it all the same.
    b.once('dialog', (dialog) => dialog.accept());
    const at = Date.now();
    await b.close({ runBeforeUnload: true });
    await control(a, 'Rời cuộc gọi').waitFor({ state: 'hidden', timeout: 8000 });
    console.log(`     over for ${ma.displayName} after ${Date.now() - at} ms`);
    x.b = await b.context().newPage();
    await x.b.goto(`${base}/activity`);
  } },
];

await runGroup('calls', setup, rows.map((row) => ({ ...row, check: (x, size) => row.check(Object.assign(x, { size }), size) })), { only: process.env.ONLY?.split(',') });
