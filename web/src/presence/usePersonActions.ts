import { useQueryClient } from "@tanstack/react-query";
import { useMemo } from "react";
import { useInRouterContext, useNavigate, type NavigateFunction } from "react-router-dom";
import { api } from "../api/client";
import { ConversationType } from "../api/types";
import { useCalls } from "../media/CallProvider";
import { useSession } from "../store/session";
import type { PersonCardActions } from "./PersonCard";

const goTo = (to: string) => window.location.assign(to);

/** What a profile card does in the app (T-344): load the person, open or call them in their one-to-one chat. */
export function usePersonActions(): PersonCardActions {
  // Pages tested on their own render without a router: then opening the chat changes the address directly. Whether there is a router
  // never changes for a mounted page, so the hooks run in the same order every time.
  const navigate: NavigateFunction | ((to: string) => void) = useInRouterContext() ? useNavigate() : goTo;
  const calls = useCalls();
  const queryClient = useQueryClient();
  const priorityChatControl = useSession((state) => state.me?.priorityChatControl) === true;
  // Our existing one-on-one chat: blocking works on it (an external one, or a colleague's under priority account chat control, T-743).
  const directWith = async (userId: string) => (await api.allConversations())
    .find((chat) => chat.type === ConversationType.OneOnOne && (chat.directUserOneId === userId || chat.directUserTwoId === userId) && chat.directUserOneId !== chat.directUserTwoId);
  return useMemo<PersonCardActions>(() => ({
    blocking: {
      state: async (userId) => {
        const chat = await directWith(userId);
        return !chat ? null : chat.externalState === 2 ? "blocked" : chat.external || priorityChatControl ? "blockable" : null;
      },
      set: async (userId, blocked) => {
        const chat = await directWith(userId);
        if (!chat) return;
        await api.answerExternal(chat.id, blocked);
        void queryClient.invalidateQueries({ queryKey: ["chats"] });
        void queryClient.invalidateQueries({ queryKey: ["me", "blocked-contacts"] });
      },
    },
    load: api.person,
    chat: (userId) => { void api.directConversation(userId).then((chat) => navigate(`/chat?c=${chat.id}`)).catch(() => undefined); },
    call: (userId, video) => { void api.directConversation(userId).then((chat) => calls.start(chat.id, video)).catch(() => undefined); },
  }), [navigate, calls, queryClient, priorityChatControl]);
}
