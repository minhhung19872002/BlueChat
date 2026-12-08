// Acceptance group "bots" (docs/doi-chieu-teams.md 10.1 T-212) through the web app against BlueID dev, at both sizes, with a real bot.
// Setup: admin@acme.test registers a confidential application in BlueID dev (portal API) and gives it BlueChat's application role
// Chat.Bot; the bot is a small HTTP server on 127.0.0.1 that checks BlueChat's HMAC, takes an application token from BlueID
// (client_credentials; the redirect address BlueID asks for is never used) and answers through BlueChat's Bot API. The admin adds it in BlueChat over the API: its address is plain
// http on loopback, which only a development API allows (the admin form takes https only). Both the BlueChat bot and the BlueID
// application are deleted at the end.
// Needs the API started with BC_CALLBACK_ALLOW_NETWORKS=127.0.0.1/32 BC_CALLBACK_ALLOW_HTTP=true, and NODE_EXTRA_CA_CERTS=../../.dev/blueid-dev-root.crt:
//   NODE_EXTRA_CA_CERTS=../../.dev/blueid-dev-root.crt PASSWORD=… node accept/bots.mjs
import { createHmac } from 'node:crypto';
import { createServer } from 'node:http';
import { runGroup, signIn, api, base, until, fits, launch } from './lib.mjs';
import { loginA, toList, send } from './chat-lib.mjs';

const loginE = 'admin@acme.test';
const run = Date.now() % 100000;
const blueId = process.env.BLUEID_URL ?? 'https://id.blue.test:54443';
const apiUrl = process.env.API_URL ?? 'http://127.0.0.1:5180';
const resource = process.env.BLUECHAT_RESOURCE ?? 'https://api.chat.blue.test';
const chatResource = '01a210db-d7fe-7263-b984-3101c2c793cd';

/** E in BlueID dev's admin portal: runs `work` (fetch calls) in the portal's page. */
async function portal(work, arg) {
  const context = await (await launch()).newContext({ ignoreHTTPSErrors: true });
  try {
    const page = await context.newPage();
    await page.goto(`${blueId}/login?fresh=true`);
    await page.locator('#UserName').fill(loginE);
    await page.locator('#login-next').click();
    await page.locator('#Password').fill(process.env.PASSWORD);
    await page.locator('#login-submit').click();
    await page.waitForURL('**/portal/**', { timeout: 30000 });
    return await page.evaluate(work, arg);
  } finally {
    await context.close();
  }
}

/** The bot: what it heard, and how it answers. */
function startBot(app) {
  const heard = [];
  let key = null;
  let token = null;
  const tokenFor = async () => {
    if (token && token.until > Date.now()) return token.value;
    // client_secret_basic (RFC 6749 2.3.1): id and secret form-encoded, then Base64.
    const basic = Buffer.from(`${encodeURIComponent(app.clientId)}:${encodeURIComponent(app.secret)}`).toString('base64');
    const r = await fetch(`${blueId}/connect/token`, { method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded', Authorization: `Basic ${basic}` },
      body: new URLSearchParams({ grant_type: 'client_credentials', resource }) });
    const body = await r.json();
    if (!r.ok) throw new Error(`BlueID token ${r.status} ${JSON.stringify(body)}`);
    token = { value: body.access_token, until: Date.now() + (body.expires_in - 60) * 1000 };
    return token.value;
  };
  const say = async (conversation, body) => {
    const r = await fetch(`${apiUrl}/api/v1/bot/conversations/${conversation}/activities`, { method: 'POST',
      headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${await tokenFor()}` }, body: JSON.stringify(body) });
    if (!r.ok) heard.push({ error: `Bot API ${r.status} ${await r.text()}` });
  };
  const answer = async (activity) => {
    const conversation = activity.conversation.id;
    if (activity.type === 'message' && activity.value) {
      await say(conversation, { text: `Cảm ơn, đã ghi: ${activity.value.note ?? ''}` });
    } else if (activity.type === 'message' && /thẻ/.test(activity.text ?? '')) {
      await say(conversation, { card: { type: 'AdaptiveCard', version: '1.5', body: [
        { type: 'TextBlock', text: 'Phiếu góp ý' }, { type: 'Input.Text', id: 'note', label: 'Góp ý' }],
        actions: [{ type: 'Action.Submit', title: 'Gửi góp ý', data: { form: 'nt' } }] } });
    } else if (activity.type === 'message') {
      await say(conversation, { text: `Đã nhận: ${activity.text}` });
    }
  };
  const server = createServer((req, res) => {
    const chunks = [];
    req.on('data', (c) => chunks.push(c));
    req.on('end', () => {
      const body = Buffer.concat(chunks);
      const expected = key && `HMAC ${createHmac('sha256', Buffer.from(key, 'base64')).update(body).digest('base64')}`;
      if (!expected || req.headers.authorization !== expected) {
        heard.push({ error: 'bad signature' });
        res.writeHead(401).end();
        return;
      }
      const activity = JSON.parse(body.toString('utf8'));
      heard.push(activity);
      res.writeHead(200).end();
      answer(activity).catch((e) => heard.push({ error: String(e) }));
    });
  });
  return new Promise((resolve) => server.listen(0, '127.0.0.1', () => resolve({
    port: server.address().port, heard, setKey: (k) => { key = k; }, close: () => new Promise((done) => server.close(done)) })));
}

async function setup(size) {
  const name = `Bot NT ${run} ${size.name}`;
  // BlueID: a confidential application with BlueChat's Chat.Bot role.
  const app = await portal(async ([appName, resourceId]) => {
    const csrf = { 'Content-Type': 'application/json', 'X-BlueID-CSRF': '1' };
    const made = await (await fetch('/admin/v1/applications', { method: 'POST', headers: csrf,
      body: JSON.stringify({ name: appName, kind: 'confidential', redirectUris: ['https://bot-nt.example.test/signin'], scopes: [], secretDays: 1 }) })).json();
    if (!made.success) return { error: JSON.stringify(made) };
    const role = await fetch('/admin/v1/app-role-assignments', { method: 'POST', headers: csrf,
      body: JSON.stringify({ resourceId, role: 'Chat.Bot', applicationId: made.data.app.id }) });
    return { id: made.data.app.id, clientId: made.data.app.clientId, secret: made.data.clientSecret, role: role.status };
  }, [name, chatResource]);
  if (app.error || app.role !== 200) throw new Error(`BlueID did not register the bot: ${JSON.stringify(app)}`);
  const bot = await startBot(app);
  const [a, e] = [await signIn(loginA, size), await signIn(loginE, size)];
  const made = await api(e, 'POST', '/api/v1/admin/bots', { name, description: 'Bot của nghiệm thu', blueIdClientId: app.clientId,
    endpoint: `http://127.0.0.1:${bot.port}/api/messages`, enabled: true });
  if (made.status !== 200) throw new Error(`BlueChat refused the bot (${made.status} ${JSON.stringify(made.body)}); is the API started with BC_CALLBACK_ALLOW_*?`);
  bot.setKey(made.body.data.key);
  return { page: a, a, e, size, name, bot, botId: made.body.data.id,
    close: async () => {
      await api(e, 'DELETE', `/api/v1/admin/bots/${made.body.data.id}`).catch(() => undefined);
      await portal(async (id) => (await fetch(`/admin/v1/applications/${id}`, { method: 'DELETE', headers: { 'X-BlueID-CSRF': '1' } })).status, app.id)
        .catch(() => undefined);
      await bot.close();
      for (const p of [a, e]) await p.context().close();
    } };
}

const botSays = (page, text) => page.locator('.bc-chat-message').filter({ hasText: text }).last();

const rows = [
  { id: 'T-212', title: 'Bot của tổ chức (BlueID, vai trò Chat.Bot): mở chat với bot, bot nhận tin đã ký và trả lời qua Bot API; thẻ có ô nhập, bấm gửi thì bot nhận giá trị và trả lời', shot: true, async check(x) {
    const { a, name, bot, size } = x;
    await a.goto(`${base}/chat`);
    await toList(a, size);
    await a.getByRole('button', { name: 'Chat mới' }).filter({ visible: true }).first().click();
    const panel = a.getByRole('region', { name: 'Chat mới' });
    await panel.getByRole('button', { name: `Chat với ${name}` }).click();
    await a.getByRole('heading', { name, exact: true }).waitFor();
    await fits(a);

    await send(a, `xin chào ${size.name}`);
    await until(async () => await botSays(a, `Đã nhận: xin chào ${size.name}`).count() > 0, 'the bot answered', 30000).catch(() => {
      throw new Error(`no answer; the bot heard ${JSON.stringify(bot.heard.map((h) => h.error ?? `${h.type}:${h.text ?? ''}`))}`);
    });
    const message = bot.heard.find((h) => h.type === 'message' && h.text === `xin chào ${size.name}`);
    if (message?.conversation?.conversationType !== 'personal') throw new Error(`the bot heard ${JSON.stringify(message)}`);
    // The bot's answer is under its name, marked as an app.
    const answer = botSays(a, `Đã nhận: xin chào ${size.name}`);
    if (!(await answer.innerText()).includes(name)) throw new Error('the answer is not under the bot\'s name');

    // A card with an input: A's note goes back to the bot.
    await send(a, 'gửi thẻ');
    const card = a.locator('.bc-chat-message').filter({ hasText: 'Phiếu góp ý' }).last();
    await card.waitFor({ timeout: 30000 });
    await card.getByRole('textbox', { name: 'Góp ý' }).fill(`nhanh ${size.name}`);
    await fits(a);
    await card.getByRole('button', { name: 'Gửi góp ý' }).click();
    await until(async () => await botSays(a, `Cảm ơn, đã ghi: nhanh ${size.name}`).count() > 0, 'the bot answered the card', 30000);
    const submitted = bot.heard.find((h) => h.type === 'message' && h.value?.note === `nhanh ${size.name}`);
    if (submitted?.value?.form !== 'nt') throw new Error(`the card's data did not reach the bot: ${JSON.stringify(submitted)}`);
    if (bot.heard.some((h) => h.error)) throw new Error(`bot errors: ${JSON.stringify(bot.heard.filter((h) => h.error))}`);
  } },
];

await runGroup('bots', setup, rows, { only: process.env.ONLY });
