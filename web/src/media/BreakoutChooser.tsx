import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, type BreakoutState } from "../api/meetings";
import { onEvent } from "../realtime/gateway";

/** The meeting's breakout state when people choose their room and at least one is open (T-168); null otherwise. */
export function useChoosableRooms(meetingId: string | null, enabled: boolean): BreakoutState | null {
  const state = useBreakoutState(meetingId, enabled);
  return state?.selfSelect && state.rooms.some((r) => r.open) ? state : null;
}

/** The meeting's breakout rooms as I see them, kept current (T-168, T-714: whether I manage them). */
export function useBreakoutState(meetingId: string | null, enabled: boolean): BreakoutState | null {
  const [state, setState] = useState<BreakoutState | null>(null);
  useEffect(() => {
    if (!meetingId || !enabled) { setState(null); return; }
    let live = true;
    const load = () => void meetingsApi.breakouts(meetingId).then((s) => { if (live) setState(s); }).catch(() => undefined);
    load();
    const off = onEvent((event) => {
      if (event.type === "meeting.breakout" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId) load();
    });
    window.addEventListener("bc:connected", load);
    return () => { live = false; off(); window.removeEventListener("bc:connected", load); };
  }, [meetingId, enabled]);
  return state;
}

/**
 * Choosing one's own breakout room (T-168): the open rooms, join one or switch to another, or go back to the main meeting.
 * The call follows the choice through the meeting's "meeting.breakout" event.
 */
export function BreakoutChooser({ state, onChosen, onClose }: { state: BreakoutState; onChosen: (state: BreakoutState) => void; onClose: () => void }) {
  const { t } = useTranslation();
  const [failed, setFailed] = useState(false);
  const choose = (roomId: string | null) => {
    setFailed(false);
    void meetingsApi.chooseBreakout(state.meetingId, roomId).then(onChosen).catch(() => setFailed(true));
  };
  return (
    <aside className="bc-call-chat bc-call-breakouts" aria-label={t("breakout.chooseTitle")}>
      <header>
        <h2>{t("breakout.chooseTitle")}</h2>
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      <div className="bc-call-breakouts-body">
        <ul className="bc-call-breakout-rooms">
          {state.rooms.filter((r) => r.open).map((r) => (
            <li key={r.id}>
              <strong>{t("breakout.room", { name: r.name })}</strong>
              <span>{r.people.map((p) => p.displayName).join(", ") || t("breakout.empty")}</span>
              {r.id === state.myRoomId ? <small>{t("breakout.youAreHere")}</small>
                : <button type="button" aria-label={t(state.myRoomId ? "breakout.switchTo" : "breakout.joinRoom", { name: r.name })}
                  onClick={() => choose(r.id)}>{t(state.myRoomId ? "breakout.switch" : "breakout.join")}</button>}
            </li>
          ))}
        </ul>
        {state.myRoomId && <button type="button" onClick={() => choose(null)}>{t("breakout.backToMain")}</button>}
        {failed && <p role="alert">{t("qa.failed")}</p>}
      </div>
    </aside>
  );
}
