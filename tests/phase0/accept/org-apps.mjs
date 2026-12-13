// Acceptance of an organisation's application roles (docs/doi-chieu-teams.md 10.1 T-215, docs/00 D89) against BlueID dev, API only.
// admin@acme.test registers a confidential application in BlueID dev (portal API) and gives it BlueChat's application roles; the
// application takes a token from BlueID (client_credentials) and, with it alone, creates a chat, manages a team, schedules a meeting
// for a person and reads presence. The people involved are looked up in the dev database by address (the application has no people
// directory). The application is deleted in BlueID at the end; what it made in BlueChat stays, named after this run.
//   NODE_EXTRA_CA_CERTS=../../.dev/blueid-dev-root.crt PASSWORD=… node accept/org-apps.mjs
import { execFileSync } from 'node:child_process';
import { blueIdPortal, blueIdUrl as blueId, chatResourceId } from './lib.mjs';
import { loginA, loginB } from './chat-lib.mjs';

const admin = 'admin@acme.test';
const people = [admin, loginA, loginB];
const apiUrl = process.env.API_URL ?? 'http://127.0.0.1:5180';
const resource = process.env.BLUECHAT_RESOURCE ?? 'https://api.chat.blue.test';
const roles = ['Chat.Create.All', 'Team.Read.All', 'Team.Manage.All', 'Meetings.ReadWrite.All', 'Presence.Read.All'];
const run = Date.now() % 100000;
const results = [];

/** BlueChat user ids of these addresses in the dev database. */
function userIds(addresses) {
  const list = addresses.map((a) => `'${a.replace(/'/g, "''")}'`).join(',');
  const out = execFileSync('docker', ['exec', 'bluechat-postgres-1', 'psql', '-U', 'bluechat', '-d', 'bluechat', '-At', '-c',
    `select email, id from org.users_cache where lower(email) in (${list.toLowerCase()}) and deleted_at is null`], { encoding: 'utf8' });
  const ids = Object.fromEntries(out.trim().split('\n').filter(Boolean).map((line) => line.split('|')).map(([e, id]) => [e.toLowerCase(), id]));
  return addresses.map((a) => ids[a.toLowerCase()] ?? (() => { throw new Error(`${a} has not signed in to BlueChat dev yet`); })());
}

async function check(id, title, work) {
  try {
    await work();
    results.push({ id, title, ok: true });
    console.log(`ok   ${id} ${title}`);
  } catch (e) {
    results.push({ id, title, ok: false, error: String(e.message ?? e) });
    console.log(`FAIL ${id} ${title}: ${e.message ?? e}`);
  }
}

const app = await blueIdPortal(admin, async ([name, resourceId, wanted]) => {
  const csrf = { 'Content-Type': 'application/json', 'X-BlueID-CSRF': '1' };
  const made = await (await fetch('/admin/v1/applications', { method: 'POST', headers: csrf,
    body: JSON.stringify({ name, kind: 'confidential', redirectUris: ['https://org-app-nt.example.test/signin'], scopes: [], secretDays: 1 }) })).json();
  if (!made.success) return { error: JSON.stringify(made) };
  const granted = {};
  for (const role of wanted) {
    const r = await fetch('/admin/v1/app-role-assignments', { method: 'POST', headers: csrf,
      body: JSON.stringify({ resourceId, role, applicationId: made.data.app.id }) });
    granted[role] = r.status === 200 ? 'ok' : `${r.status} ${await r.text()}`;
  }
  return { id: made.data.app.id, clientId: made.data.app.clientId, secret: made.data.clientSecret, granted };
}, [`Ứng dụng NT ${run}`, chatResourceId, roles]);
if (app.error) throw new Error(`BlueID did not register the application: ${app.error}`);

try {
  console.log(`roles granted by BlueID: ${JSON.stringify(app.granted)}`);
  const basic = Buffer.from(`${encodeURIComponent(app.clientId)}:${encodeURIComponent(app.secret)}`).toString('base64');
  const tokenResponse = await fetch(`${blueId}/connect/token`, { method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded', Authorization: `Basic ${basic}` },
    body: new URLSearchParams({ grant_type: 'client_credentials', resource }) });
  const tokenBody = await tokenResponse.json();
  if (!tokenResponse.ok) throw new Error(`BlueID token ${tokenResponse.status} ${JSON.stringify(tokenBody)}`);
  const claims = JSON.parse(Buffer.from(tokenBody.access_token.split('.')[1], 'base64url').toString('utf8'));
  console.log(`token: idtyp=${claims.idtyp} roles=${JSON.stringify(claims.roles)}`);
  const call = async (method, path, body) => {
    const r = await fetch(`${apiUrl}${path}`, { method, headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${tokenBody.access_token}` },
      body: body === undefined ? undefined : JSON.stringify(body) });
    const text = await r.text();
    let json = null;
    try { json = JSON.parse(text); } catch { /* not JSON */ }
    return { status: r.status, body: json, text };
  };
  const expect = (r, status, what) => {
    if (r.status !== status) throw new Error(`${what}: ${r.status} ${r.text.slice(0, 300)}`);
    return r.body?.data;
  };
  const [adminId, aId, bId] = userIds(people);

  await check('T-215', 'Chat.Create.All: chat nhóm có tên giữa ba người, ứng dụng không là thành viên; chat một-một trả chat sẵn có', async () => {
    const group = expect(await call('POST', '/api/v1/chats', { chatType: 1, topic: `Chat NT ${run}`, members: [adminId, aId, bId] }), 200, 'group chat');
    if (group.members.length !== 3) throw new Error(`members ${JSON.stringify(group.members)}`);
    const one = expect(await call('POST', '/api/v1/chats', { chatType: 0, members: [aId, bId] }), 200, 'one-on-one');
    const again = expect(await call('POST', '/api/v1/chats', { chatType: 0, members: [bId, aId] }), 200, 'one-on-one again');
    if (one.id !== again.id) throw new Error('a second one-on-one chat was made');
  });

  let teamId = null;
  await check('T-215', 'Team.Manage.All: tạo nhóm với chủ nhóm được chỉ định, thêm thành viên, kênh riêng tư có chủ kênh, lưu trữ rồi bỏ lưu trữ', async () => {
    const team = expect(await call('POST', '/api/v1/teams', { name: `Nhóm NT ${run}`, firstChannelName: 'Chung', ownerId: adminId, memberIds: [aId] }), 200, 'team');
    teamId = team.id;
    expect(await call('POST', `/api/v1/teams/${teamId}/members`, { userIds: [bId] }), 200, 'add member');
    const channel = expect(await call('POST', `/api/v1/teams/${teamId}/channels`, { name: 'Riêng', type: 1, ownerId: aId, memberIds: [bId] }), 200, 'private channel');
    const channelMembers = expect(await call('GET', `/api/v1/teams/${teamId}/channels/${channel.id}/members`), 200, 'channel members');
    if (!channelMembers.some((m) => m.userId === aId && m.role === 0)) throw new Error(`channel owner ${JSON.stringify(channelMembers)}`);
    expect(await call('POST', `/api/v1/teams/${teamId}/archive`), 200, 'archive');
    expect(await call('POST', `/api/v1/teams/${teamId}/unarchive`), 200, 'unarchive');
    const members = expect(await call('GET', `/api/v1/teams/${teamId}/members`), 200, 'members');
    const byId = Object.fromEntries(members.map((m) => [m.userId, m.role]));
    if (byId[adminId] !== 0 || byId[aId] !== 1 || byId[bId] !== 1 || members.length !== 3) throw new Error(`members ${JSON.stringify(members)}`);
    const refused = await call('DELETE', `/api/v1/teams/${teamId}`);
    if (refused.status !== 403) throw new Error(`deleting a team: ${refused.status}`);
  });

  await check('T-215', 'Meetings.ReadWrite.All: họp do ứng dụng đặt thay người tổ chức, đọc, đổi tên, huỷ', async () => {
    const start = new Date(Date.now() + 2 * 86400000);
    const body = (title) => ({ title, startAt: start.toISOString(), endAt: new Date(start.getTime() + 3600000).toISOString(), timeZone: 'Asia/Ho_Chi_Minh',
      invitees: [{ userId: aId, required: true }] });
    const made = expect(await call('POST', `/api/v1/users/${adminId}/meetings`, body(`Họp NT ${run}`)), 200, 'meeting');
    if (made.meeting.organizerId !== adminId) throw new Error(`organiser ${made.meeting.organizerId}`);
    const id = made.meeting.id;
    const notHers = await call('GET', `/api/v1/users/${aId}/meetings/${id}`);
    if (notHers.status !== 404) throw new Error(`an invitee's address: ${notHers.status}`);
    const renamed = expect(await call('PUT', `/api/v1/users/${adminId}/meetings/${id}`, body(`Họp NT ${run} (đổi)`)), 200, 'rename');
    if (renamed.title !== `Họp NT ${run} (đổi)`) throw new Error(`title ${renamed.title}`);
    const cancelled = expect(await call('DELETE', `/api/v1/users/${adminId}/meetings/${id}`), 200, 'cancel');
    if (!cancelled.cancelled) throw new Error('not cancelled');
  });

  await check('T-215', 'Presence.Read.All và Team.Read.All: đọc hiện diện người trong tổ chức, danh sách mọi nhóm có nhóm vừa tạo', async () => {
    const presence = expect(await call('GET', `/api/v1/presence?ids=${adminId},${aId}`), 200, 'presence');
    if (presence.length !== 2) throw new Error(`presence ${JSON.stringify(presence)}`);
    const teams = expect(await call('GET', '/api/v1/teams'), 200, 'teams');
    if (!teams.some((t) => t.id === teamId)) throw new Error('the new team is not listed');
    const me = await call('GET', '/api/v1/me');
    if (me.status !== 403) throw new Error(`an application token opened /me: ${me.status}`);
  });
} finally {
  await blueIdPortal(admin, async (id) => (await fetch(`/admin/v1/applications/${id}`, { method: 'DELETE', headers: { 'X-BlueID-CSRF': '1' } })).status, app.id)
    .catch(() => undefined);
}

const failed = results.filter((r) => !r.ok);
console.log(`org-apps: ${results.length - failed.length}/${results.length} rows ok`);
process.exit(failed.length ? 1 : 0);
