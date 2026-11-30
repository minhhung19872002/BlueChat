import { PhoneOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { useTranslation } from "react-i18next";
import { callsApi, CallResponse, type CallHistoryEntry } from "../../api/calls";
import { EmptyModule } from "../../layout/EmptyModule";
import { useCalls } from "../../media/CallProvider";
import { callDuration } from "../../media/duration";
import { onEvent } from "../../realtime/gateway";
import "./CallsPage.css";

const historyKey = ["calls", "history"] as const;

/** Calls (T-138): the history of calls I was in or rung for, newest first, with "call back". */
export default function CallsPage() {
  const { t, i18n } = useTranslation();
  const calls = useCalls();
  const history = useQuery({ queryKey: historyKey, queryFn: () => callsApi.history() });
  const { refetch } = history;
  useEffect(() => onEvent((event) => {
    if (event.type === "call.ended" || event.type === "call.ringing") void refetch();
  }), [refetch]);

  if (history.isSuccess && history.data.length === 0) return <EmptyModule module="calls" />;
  const time = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  return (
    <section className="bc-calls" aria-labelledby="bc-calls-title">
      <h1 id="bc-calls-title">{t("calls.history")}</h1>
      <ul className="bc-calls-list">
        {(history.data ?? []).map((entry) => (
          <li key={entry.callId} className={entry.myResponse === CallResponse.Missed ? "bc-calls-missed" : undefined}>
            <div className="bc-calls-who">
              <strong>{entry.others.map((p) => p.displayName).join(", ") || t("calls.nobody")}</strong>
              <span>{t(describe(entry), { duration: entry.durationSeconds !== null ? callDuration(entry.durationSeconds) : "" })}</span>
              <time dateTime={entry.startedAt}>{time.format(new Date(entry.startedAt))}</time>
            </div>
            {!calls.inCall && <div className="bc-calls-actions">
              <button type="button" aria-label={t("calls.callBackAudio", { name: entry.others.map((p) => p.displayName).join(", ") })}
                onClick={() => void calls.start(entry.conversationId, false)}><PhoneOutlined aria-hidden="true" /></button>
              <button type="button" aria-label={t("calls.callBackVideo", { name: entry.others.map((p) => p.displayName).join(", ") })}
                onClick={() => void calls.start(entry.conversationId, true)}><VideoCameraOutlined aria-hidden="true" /></button>
            </div>}
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Which line describes the call for me: missed, declined, outgoing/incoming with or without a length. */
export function describe(entry: CallHistoryEntry): string {
  if (entry.myResponse === CallResponse.Missed) return "calls.missed";
  if (entry.myResponse === CallResponse.Declined) return "calls.declined";
  if (entry.durationSeconds === null) return entry.outgoing ? "calls.outgoingUnanswered" : "calls.incomingUnanswered";
  return entry.outgoing ? "calls.outgoing" : "calls.incoming";
}
