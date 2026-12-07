import { request } from "./client";
import type { Conversation } from "./types";

/** A bot of the organisation (T-212, D91); key only right after it was made or renewed. */
export interface BotAdmin { id: string; name: string; description: string | null; blueIdClientId: string; endpoint: string; enabled: boolean; key: string | null }
export interface BotInfo { id: string; name: string; description: string | null }
export interface BotInput { name: string; description: string | null; blueIdClientId: string; endpoint: string; enabled: boolean }

export const botsApi = {
  list: () => request<BotAdmin[]>("GET", "/api/v1/admin/bots"),
  create: (bot: BotInput) => request<BotAdmin>("POST", "/api/v1/admin/bots", bot),
  update: (id: string, bot: BotInput) => request<BotAdmin>("PUT", `/api/v1/admin/bots/${id}`, bot),
  renewKey: (id: string) => request<BotAdmin>("POST", `/api/v1/admin/bots/${id}/key`),
  remove: (id: string) => request<boolean>("DELETE", `/api/v1/admin/bots/${id}`),
  available: () => request<BotInfo[]>("GET", "/api/v1/bots"),
  chat: (id: string) => request<Conversation>("POST", `/api/v1/bots/${id}/chat`),
  teamBots: (teamId: string) => request<BotInfo[]>("GET", `/api/v1/teams/${teamId}/bots`),
  install: (teamId: string, botId: string) => request<BotInfo[]>("POST", `/api/v1/teams/${teamId}/bots`, { botId }),
  uninstall: (teamId: string, botId: string) => request<boolean>("DELETE", `/api/v1/teams/${teamId}/bots/${botId}`),
  /** A group chat's bots (T-212): each member may add or remove one. */
  chatBots: (conversationId: string) => request<BotInfo[]>("GET", `/api/v1/chats/${conversationId}/bots`),
  installInChat: (conversationId: string, botId: string) => request<BotInfo[]>("POST", `/api/v1/chats/${conversationId}/bots`, { botId }),
  uninstallFromChat: (conversationId: string, botId: string) => request<boolean>("DELETE", `/api/v1/chats/${conversationId}/bots/${botId}`),
};
