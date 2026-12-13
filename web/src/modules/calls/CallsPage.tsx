import { useSession } from "../../store/session";
import { PersonCardProvider, PersonName } from "../../presence/PersonCard";
import { usePersonActions } from "../../presence/usePersonActions";
import { CloseOutlined, PhoneOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { callsApi, CallResponse, type CallHistoryEntry, type SpeedDialEntry } from "../../api/calls";
import { EmptyModule } from "../../layout/EmptyModule";
import { useCalls } from "../../media/CallProvider";
import { callDuration } from "../../media/duration";
import { onEvent } from "../../realtime/gateway";
import "./CallsPage.css";

const historyKey = ["calls", "history"] as const;
const speedDialKey = ["calls", "speedDial"] as const;

/** Speed dial (T-138): my people to call in one click; add from the organisation, remove, call by voice or video. */
function SpeedDial() {
  const { t } = useTranslation();
  const calls = useCalls();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: speedDialKey, queryFn: callsApi.speedDial });
  const save = useMutation({
    mutationFn: (ids: string[]) => callsApi.setSpeedDial(ids),
    onSuccess: (saved) => queryClient.setQueryData(speedDialKey, saved),
  });
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<SpeedDialEntry[]>([]);
  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void callsApi.people(query.trim())
      .then((people) => { if (live) setFound(people.map((p) => ({ userId: p.userId, displayName: p.displayName }))); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);
  const people = list.data ?? [];
  const ids = people.map((p) => p.userId);
  const call = (userId: string, video: boolean) => void callsApi.direct(userId).then((chat) => calls.start(chat.id, video)).catch(() => undefined);
  return (
    <section className="bc-calls-speed" aria-labelledby="bc-calls-speed-title">
      <h2 id="bc-calls-speed-title">{t("calls.speedDial")}</h2>
      {people.length === 0 && list.isSuccess && <p className="bc-calls-hint">{t("calls.speedDialEmpty")}</p>}
      <ul className="bc-calls-list">
        {people.map((p) => (
          <li key={p.userId}>
            <div className="bc-calls-who"><PersonName userId={p.userId} name={p.displayName} /></div>
            <div className="bc-calls-actions">
              {!calls.inCall && <>
                <button type="button" aria-label={t("calls.callBackAudio", { name: p.displayName })} onClick={() => call(p.userId, false)}><PhoneOutlined aria-hidden="true" /></button>
                <button type="button" aria-label={t("calls.callBackVideo", { name: p.displayName })} onClick={() => call(p.userId, true)}><VideoCameraOutlined aria-hidden="true" /></button>
              </>}
              <button type="button" aria-label={t("calls.speedDialRemove", { name: p.displayName })}
                onClick={() => save.mutate(ids.filter((id) => id !== p.userId))}><CloseOutlined aria-hidden="true" /></button>
            </div>
          </li>
        ))}
      </ul>
      {people.length < 20 && <div className="bc-calls-add">
        <input aria-label={t("calls.speedDialAdd")} placeholder={t("calls.speedDialAdd")} value={query} onChange={(event) => setQuery(event.target.value)} />
        {found.filter((p) => !ids.includes(p.userId)).length > 0 && <ul>
          {found.filter((p) => !ids.includes(p.userId)).map((p) => (
            <li key={p.userId}><button type="button" onClick={() => { save.mutate([...ids, p.userId]); setQuery(""); }}>{p.displayName}</button></li>
          ))}
        </ul>}
      </div>}
    </section>
  );
}

/** Calls (T-138): speed dial, then the history of calls I was in or rung for, newest first, with "call back". */
export default function CallsPage() {
  const { t, i18n } = useTranslation();
  const calls = useCalls();
  // The calling policy can turn calling off (BUG-134): then nothing offers a call.
  const canCall = useSession((state) => state.me?.privateCalling) !== false;
  const history = useQuery({ queryKey: historyKey, queryFn: () => callsApi.history() });
  const { refetch } = history;
  useEffect(() => onEvent((event) => {
    if (event.type === "call.ended" || event.type === "call.ringing") void refetch();
  }), [refetch]);

  const time = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  // Profile cards from people's names (T-344).
  const personActions = usePersonActions();
  return (
    <PersonCardProvider actions={personActions}>
    <section className="bc-calls" aria-labelledby="bc-calls-title">
      <h1 id="bc-calls-title">{t("nav.calls")}</h1>
      {canCall && <SpeedDial />}
      <h2>{t("calls.history")}</h2>
      {history.isSuccess && history.data.length === 0 && <EmptyModule module="calls" />}
      <ul className="bc-calls-list">
        {(history.data ?? []).map((entry) => (
          <li key={entry.callId} className={entry.myResponse === CallResponse.Missed ? "bc-calls-missed" : undefined}>
            <div className="bc-calls-who">
              {entry.others.length === 0 ? <strong>{t("calls.nobody")}</strong>
                : <span className="bc-calls-names">{entry.others.map((p, index) => <span key={p.userId}>{index > 0 && ", "}<PersonName userId={p.userId} name={p.displayName} /></span>)}</span>}
              <span>{t(describe(entry), { duration: entry.durationSeconds !== null ? callDuration(entry.durationSeconds) : "" })}</span>
              <time dateTime={entry.startedAt}>{time.format(new Date(entry.startedAt))}</time>
            </div>
            {!calls.inCall && canCall && <div className="bc-calls-actions">
              <button type="button" aria-label={t("calls.callBackAudio", { name: entry.others.map((p) => p.displayName).join(", ") })}
                onClick={() => void calls.start(entry.conversationId, false)}><PhoneOutlined aria-hidden="true" /></button>
              <button type="button" aria-label={t("calls.callBackVideo", { name: entry.others.map((p) => p.displayName).join(", ") })}
                onClick={() => void calls.start(entry.conversationId, true)}><VideoCameraOutlined aria-hidden="true" /></button>
            </div>}
          </li>
        ))}
      </ul>
    </section>
    </PersonCardProvider>
  );
}

/** Which line describes the call for me: missed, declined, outgoing/incoming with or without a length. */
export function describe(entry: CallHistoryEntry): string {
  if (entry.myResponse === CallResponse.Missed) return "calls.missed";
  if (entry.myResponse === CallResponse.Declined) return "calls.declined";
  if (entry.durationSeconds === null) return entry.outgoing ? "calls.outgoingUnanswered" : "calls.incomingUnanswered";
  return entry.outgoing ? "calls.outgoing" : "calls.incoming";
}
