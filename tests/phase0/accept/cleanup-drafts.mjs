// Clears the drafts a run left behind for a sample account: PASSWORD=… LOGIN=… node accept/cleanup-drafts.mjs
import { signIn, api, launch } from './lib.mjs';
const page = await signIn(process.env.LOGIN ?? 'ana.nguyen@acme.test');
for (const d of (await api(page, 'GET', '/api/v1/chats/drafts')).body.data ?? []) {
  const r = await api(page, 'PUT', `/api/v1/chats/${d.conversationId}/draft`, { text: '', html: null, importance: 0, revision: (d.revision ?? 0) + 1, device: 'accept' });
  console.log(d.conversationId, r.status);
}
await (await launch()).close();
