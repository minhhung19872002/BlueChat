import { create } from "zustand";
import { defaultSettings, type Me, type UserSettings } from "../api/types";
import { setReaderClock } from "../format";

// Client state of the signed-in session. Server data (me, settings) is fetched with TanStack Query and mirrored
// here only for what has to be applied globally (appearance, language) and for live updates from the Gateway.
interface SessionState {
  me: Me | null;
  settings: UserSettings;
  setMe: (me: Me) => void;
  setSettings: (s: UserSettings) => void;
  clear: () => void;
}

export const useSession = create<SessionState>((set) => ({
  me: null,
  settings: defaultSettings,
  setMe: (me) => set({ me, settings: { ...defaultSettings, ...me.settings } }),
  setSettings: (s) => set((st) => ({ settings: s, me: st.me ? { ...st.me, settings: s } : null })),
  clear: () => set({ me: null, settings: defaultSettings }),
}));

// Every date and time on the screens follows the time zone and clock chosen in Settings (format.ts).
useSession.subscribe((state) => setReaderClock(state.settings));
