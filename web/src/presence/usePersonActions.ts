import { useMemo } from "react";
import { useInRouterContext, useNavigate, type NavigateFunction } from "react-router-dom";
import { api } from "../api/client";
import { useCalls } from "../media/CallProvider";
import type { PersonCardActions } from "./PersonCard";

const goTo = (to: string) => window.location.assign(to);

/** What a profile card does in the app (T-344): load the person, open or call them in their one-to-one chat. */
export function usePersonActions(): PersonCardActions {
  // Pages tested on their own render without a router: then opening the chat changes the address directly. Whether there is a router
  // never changes for a mounted page, so the hooks run in the same order every time.
  const navigate: NavigateFunction | ((to: string) => void) = useInRouterContext() ? useNavigate() : goTo;
  const calls = useCalls();
  return useMemo<PersonCardActions>(() => ({
    load: api.person,
    chat: (userId) => { void api.directConversation(userId).then((chat) => navigate(`/chat?c=${chat.id}`)).catch(() => undefined); },
    call: (userId, video) => { void api.directConversation(userId).then((chat) => calls.start(chat.id, video)).catch(() => undefined); },
  }), [navigate, calls]);
}
