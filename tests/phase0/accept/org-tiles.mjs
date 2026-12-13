// Acceptance of the organisation's custom app tiles (P-CHAT-15, docs/00 D115) against BlueID dev and a running BlueAdmin dev stack.
// BlueAdmin's operator adds the expected tiles to acme.test beforehand and removes them afterwards. admin@acme.test signs in to the
// web app: the API exchanges the session's token for launcher.read and reads BlueAdmin's tiles; the Apps page lists them as links.
// The API runs with BC_BLUEADMIN_URL, BC_BLUEADMIN_RESOURCE and BC_BLUEADMIN_CA_FILE (BlueAdmin's Caddy root, outside the repo).
//   TILES="BC e2e Wiki,BC e2e Portal" PASSWORD=… node accept/org-tiles.mjs
import { signIn, api, until } from './lib.mjs';

const expected = (process.env.TILES ?? '').split(',').map((name) => name.trim()).filter(Boolean);
const page = await signIn('admin@acme.test');
const results = [];
const check = (name, ok, detail) => { results.push({ name, ok }); console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${detail ? ` — ${detail}` : ''}`); };

const read = await api(page, 'GET', '/api/v1/me/organisation-tiles');
const tiles = read.body?.data ?? [];
check('the API answers 200', read.status === 200, `status ${read.status}`);
check('every expected tile is there', expected.every((name) => tiles.some((tile) => tile.name === name)), tiles.map((tile) => tile.name).join(', '));
check('every tile is https', tiles.every((tile) => tile.url.startsWith('https://') && (tile.iconUrl == null || tile.iconUrl.startsWith('https://'))));

await page.goto(new URL('/apps', page.url()).toString());
for (const name of expected) {
  const link = await until(async () => (await page.getByRole('link', { name }).count()) > 0 && page.getByRole('link', { name }), `the Apps page links ${name}`)
    .catch(() => null);
  check(`the Apps page links "${name}" in a new tab`, link !== null && (await link.getAttribute('target')) === '_blank'
    && (await link.getAttribute('rel'))?.includes('noopener') === true);
}

console.log(new Date().toISOString(), results.every((result) => result.ok) ? 'all good' : 'FAILED');
await page.context().browser()?.close();
process.exit(results.every((result) => result.ok) ? 0 : 1);
