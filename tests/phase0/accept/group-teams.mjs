// Acceptance group "group-teams" (P-CHAT-24, docs/00 D156): a BlueID collaboration group has one team here, against BlueID dev.
// admin@acme.test makes the group in BlueID (portal API); A owns it, B is a member. The group is deleted at the end (BlueID keeps it
// 30 days), which closes its team. Start the API with a short round: BC_DIRECTORY_SYNC_SECONDS=15.
//   PASSWORD=… node accept/group-teams.mjs
import { api, base, blueIdPortal, runGroup, signIn, until } from './lib.mjs';
import { loginA, loginB } from './chat-lib.mjs';

const admin = 'admin@acme.test';
const run = Date.now() % 100000;
/** Calls BlueID's admin API in the administrator's portal session; each step is [method, path, body], "{id}" the first step's id. */
const blueId = (steps, id = null) => blueIdPortal(admin, async ([all, known]) => {
  let made = known;
  const results = [];
  for (const [method, path, body] of all) {
    const fill = (text) => text?.replaceAll('{id}', made);
    const response = await fetch(`/admin/v1/${fill(path)}`, { method, headers: { 'Content-Type': 'application/json', 'X-BlueID-CSRF': '1' }, body: body ? fill(JSON.stringify(body)) : undefined });
    const answer = await response.json().catch(() => null);
    if (!response.ok) throw new Error(`BlueID ${method} ${path}: ${response.status} ${JSON.stringify(answer)}`);
    made ??= answer?.data?.id ?? null;
    results.push(answer?.data);
  }
  return results;
}, [steps, id]);
const subjectOf = (login) => blueId([['GET', `users?search=${encodeURIComponent(login)}`]]).then(([page]) => {
  const found = (page.items ?? page).find((u) => [u.userPrincipalName, u.mail, u.email].includes(login));
  if (!found) throw new Error(`${login} is not in BlueID`);
  return found.id;
});
const teamNamed = async (page, name) => ((await api(page, 'GET', '/api/v1/teams')).body?.data ?? []).find((team) => team.name === name);
const wait = 90000;

async function setup(size) {
  const [a, b] = [await signIn(loginA, size), await signIn(loginB, size)];
  const [ownerId, memberId] = [await subjectOf(loginA), await subjectOf(loginB)];
  const name = `Nhóm cộng tác ${run} ${size.name}`;
  const [group] = await blueId([['POST', 'groups', { displayName: name, type: 'COLLABORATION', mail: `nhom-${run}-${size.name}@acme.test`, membership: 'ASSIGNED', visibility: 'PRIVATE' }],
    ['POST', 'groups/{id}/owners', { userId: ownerId }], ['POST', 'groups/{id}/members', { userId: memberId }]]);
  return { page: a, a, b, group: group.id, memberId, name, close: async () => {
    // Also when a row failed: nothing of this run stays in the directory.
    await blueId([['DELETE', 'groups/{id}']], group.id).catch(() => undefined);
    await a.context().close();
    await b.context().close();
  } };
}

const rows = [
  { id: 'P-CHAT-24', title: 'Nhóm cộng tác của BlueID có một nhóm trong BlueChat, theo tên, người và chủ của nó', shot: true, async check(x) {
    const { a, b } = x;
    const team = await until(() => teamNamed(a, x.name), 'the group has its team', wait);
    // B may come with the next round, when the first one ran between adding the owner and adding B.
    const theirs = await until(() => teamNamed(b, x.name), 'B has the team', wait);
    if (team.managedByGroup !== true || theirs.managedByGroup !== true) throw new Error('the team does not say that a group manages it');
    const members = (await api(a, 'GET', `/api/v1/teams/${team.id}/members`)).body.data;
    if (members.length !== 2) throw new Error(`${members.length} people in the team`);
    const refused = await api(a, 'PUT', `/api/v1/teams/${team.id}`, { name: 'Tên khác', description: null, visibility: team.visibility });
    if (refused.body?.code !== 'team_managed_by_group') throw new Error(`renaming answered ${refused.status} ${refused.body?.code}`);
    await a.goto(`${base}/teams`);
    await a.getByText(x.name).first().waitFor();
  } },
  { id: 'P-CHAT-24-follow', title: 'Đổi tên và bớt người ở BlueID thì nhóm đổi theo; xoá nhóm thì nhóm chat đóng', async check(x) {
    const { a, b } = x;
    const renamed = `${x.name} mới`;
    await blueId([['PATCH', 'groups/{id}', { displayName: renamed }], ['DELETE', `groups/{id}/members/${x.memberId}`]], x.group);
    await until(() => teamNamed(a, renamed), 'the team has the new name', wait);
    await until(async () => !(await teamNamed(b, renamed)) && !(await teamNamed(b, x.name)), 'B is out of the team', wait);
    await blueId([['DELETE', 'groups/{id}']], x.group);
    await until(async () => !(await teamNamed(a, renamed)), 'the team is closed', wait);
  } },
];

await runGroup('group-teams', setup, rows, { only: process.env.ONLY?.split(',') });
