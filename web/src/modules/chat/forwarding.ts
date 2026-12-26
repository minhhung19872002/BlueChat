import { api } from "../../api/client";
import { withDlpReason } from "../../api/dlp";
import { ApiError } from "../../api/errors";
import { withMessageId } from "../../api/messageId";
import type { Team } from "../../api/types";

/** Where messages can be forwarded: a chat's id, or `channel:<team>:<channel>`. */
export interface ForwardTarget { id: string; title: string }

export interface ForwardSource { conversationId: string; messageId: string; /** Its attached files (T-1011). */ fileIds?: string[] }

/** Copies made for a forward whose answer was lost: the next try sends them, not new ones. */
const copies = new Map<string, string>();

/** The channels of my teams as places to forward to; a shared channel is reached through the team it lives in. */
export function channelTargets(teams: Team[]): ForwardTarget[] {
  return teams.filter((team) => !team.archived).flatMap((team) => team.channels
    .map((channel) => ({ id: `channel:${channel.hostTeamId ?? team.id}:${channel.id}`, title: `# ${channel.name} · ${team.name}` })));
}

/** Forwards chat messages (T-024) or channel posts and replies (T-980): one message in a chat, or a new post in a channel. Their files go with
 * it as copies in the new place (T-1011; "You can forward chat messages, files, Loop components, app cards, and images", Microsoft Support
 * "Forward messages in Microsoft Teams", read 2026-12-27): people there need not be able to open the original. */
export async function forwardMessages(chosen: ForwardSource[], targetId: string, note: string, askDlp: (title: string) => string | null): Promise<void> {
  const [kind, teamId, channelId] = targetId.split(":");
  const sources = chosen.map(({ conversationId, messageId }) => ({ conversationId, messageId }));
  const files = chosen.flatMap((source) => source.fileIds ?? []);
  const keyOf = (fileId: string) => `${targetId}|${fileId}`;
  for (const fileId of files) {
    if (copies.has(keyOf(fileId))) continue;
    copies.set(keyOf(fileId), (kind === "channel" && teamId && channelId ? await api.copyFileToChannel(teamId, channelId, fileId) : await api.copyFileToChat(targetId, fileId)).id);
  }
  const attachmentIds = files.map((fileId) => copies.get(keyOf(fileId))!);
  const forget = () => files.forEach((fileId) => copies.delete(keyOf(fileId)));
  await withMessageId<unknown>(["forward", sources, targetId, note], (clientMessageId) => withDlpReason<unknown>((reason) =>
    kind === "channel" && teamId && channelId
      ? api.createPost(teamId, channelId, clientMessageId, null, note, null, attachmentIds, null, reason, sources)
      : api.sendMessage(targetId, clientMessageId, note, { forward: sources, ...(files.length > 0 ? { attachmentIds } : {}), ...(reason ? { dlpOverrideReason: reason } : {}) }), askDlp))
    .then(forget, (error: unknown) => { if (error instanceof ApiError) forget(); throw error; });
}
