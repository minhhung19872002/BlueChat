import { api } from "../../api/client";
import { withDlpReason } from "../../api/dlp";
import { withMessageId } from "../../api/messageId";
import type { Team } from "../../api/types";

/** Where messages can be forwarded: a chat's id, or `channel:<team>:<channel>`. */
export interface ForwardTarget { id: string; title: string }

export interface ForwardSource { conversationId: string; messageId: string }

/** The channels of my teams as places to forward to; a shared channel is reached through the team it lives in. */
export function channelTargets(teams: Team[]): ForwardTarget[] {
  return teams.filter((team) => !team.archived).flatMap((team) => team.channels
    .map((channel) => ({ id: `channel:${channel.hostTeamId ?? team.id}:${channel.id}`, title: `# ${channel.name} · ${team.name}` })));
}

/** Forwards chat messages (T-024) or channel posts and replies (T-980): one message in a chat, or a new post in a channel. */
export async function forwardMessages(sources: ForwardSource[], targetId: string, note: string, askDlp: (title: string) => string | null): Promise<void> {
  const [kind, teamId, channelId] = targetId.split(":");
  await withMessageId<unknown>(["forward", sources, targetId, note], (clientMessageId) => withDlpReason<unknown>((reason) =>
    kind === "channel" && teamId && channelId
      ? api.createPost(teamId, channelId, clientMessageId, null, note, null, [], null, reason, sources)
      : api.sendMessage(targetId, clientMessageId, note, reason ? { forward: sources, dlpOverrideReason: reason } : { forward: sources }), askDlp));
}
