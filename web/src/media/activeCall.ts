import { create } from "zustand";

/** The chat of the call this tab is in, if any: its messages show in the call's own chat panel, so other parts of the app
 * (the in-app pop-ups, BUG-112) leave them alone. Set by the call provider. */
interface ActiveCallState {
  conversationId: string | null;
  set: (conversationId: string | null) => void;
}

export const useActiveCall = create<ActiveCallState>((set) => ({
  conversationId: null,
  set: (conversationId) => set({ conversationId }),
}));
