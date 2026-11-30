import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import { callsApi, CallResponse, CallState, type CallInfo } from "../api/calls";
import { onConnected, onEvent } from "../realtime/gateway";
import { CallConnection, type CallSnapshot } from "./callConnection";
import { CallView } from "./CallView";
import { IncomingCall } from "./IncomingCall";
import "./calls.css";

interface Ringing { call: CallInfo; callerName: string }

interface CallContextValue {
  /** Starts a call in a chat, or joins the one going on there (T-130). */
  start: (conversationId: string, video: boolean) => Promise<void>;
  inCall: boolean;
}

const CallContext = createContext<CallContextValue>({ start: async () => undefined, inCall: false });

export function useCalls(): CallContextValue {
  return useContext(CallContext);
}

/** How many video tiles a call opens with (D33: one video slot per visible tile; more come with meeting layouts). */
const TILES = 4;

/**
 * Calls app-wide: incoming calls ring on every open device (call.ringing) and stop when answered elsewhere or ended; one
 * active call at a time shown over the app.
 */
export function CallProvider({ me, children }: { me: string | undefined; children: ReactNode }) {
  const { t } = useTranslation();
  const [ringing, setRinging] = useState<Ringing | null>(null);
  const [active, setActive] = useState<{ call: CallInfo; connection: CallConnection } | null>(null);
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  const [error, setError] = useState<string | null>(null);
  const activeRef = useRef(active);
  activeRef.current = active;

  const join = useCallback(async (call: CallInfo, video: boolean) => {
    if (!me || activeRef.current) return;
    setError(null);
    const ticket = await callsApi.ticket(call.id);
    const connection = new CallConnection(ticket.participant, TILES, video);
    connection.subscribe(setSnapshot);
    setActive({ call, connection });
    setRinging(null);
    try {
      await connection.join(ticket.signalUrl, ticket.ticket);
    } catch (failure) {
      connection.leave();
      setActive(null);
      setError(failure instanceof Error && failure.message === "signal_unreachable" ? t("call.unreachable") : t("call.deviceFailed"));
    }
  }, [me, t]);

  // A call that started ringing while this tab was not connected (page just opened, network back): its one ringing event
  // is gone, so on every (re)connect the newest calls are asked for and one still ringing for me rings here.
  useEffect(() => onConnected(() => {
    if (!me) return;
    void callsApi.history(undefined, 5).then(async (entries) => {
      const waiting = entries.find((e) => e.state === CallState.Ringing && !e.outgoing && e.myResponse === CallResponse.Pending);
      if (!waiting || activeRef.current) return;
      const call = await callsApi.get(waiting.callId);
      if (call.state !== CallState.Ended) {
        setRinging((current) => current ?? { call, callerName: waiting.others.map((o) => o.displayName).join(", ") });
      }
    }).catch(() => undefined);
  }), [me]);

  // Answered from a call notification (T-132): the app opens at /calls?answer=<call id> and joins it, by voice.
  const [answerFromLink] = useState(() => {
    const id = window.location.pathname === "/calls" ? new URLSearchParams(window.location.search).get("answer") : null;
    return id && /^[0-9a-f-]{36}$/i.test(id) ? id : null;
  });
  const answered = useRef(false);
  useEffect(() => {
    if (!answerFromLink || !me || answered.current) return;
    answered.current = true;
    window.history.replaceState(window.history.state, "", window.location.pathname);
    void callsApi.get(answerFromLink)
      .then((call) => (call.state === CallState.Ended ? setError(t("call.over")) : join(call, false)))
      .catch(() => setError(t("call.failed")));
  }, [answerFromLink, me, join, t]);

  const start = useCallback(async (conversationId: string, video: boolean) => {
    try {
      const call = await callsApi.start(conversationId, video);
      await join(call, video);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("call.failed"));
    }
  }, [join, t]);

  useEffect(() => onEvent((event) => {
    const payload = event.payload as { call?: CallInfo; callerName?: string; callId?: string };
    if (event.type === "call.ringing" && payload.call && payload.call.startedBy !== me && !activeRef.current) {
      setRinging({ call: payload.call, callerName: payload.callerName ?? "" });
    } else if (event.type === "call.changed" && payload.call) {
      // Answered (or declined) on another of my devices: this one stops ringing.
      const mine = payload.call.participants.find((p) => p.userId === me);
      if (mine && mine.response !== CallResponse.Pending) setRinging((current) => current?.call.id === payload.call!.id ? null : current);
    } else if (event.type === "call.ended" && payload.callId) {
      setRinging((current) => current?.call.id === payload.callId ? null : current);
      if (activeRef.current?.call.id === payload.callId) {
        activeRef.current.connection.leave();
        setActive(null);
      }
    }
  }), [me]);

  const hangUp = useCallback(() => {
    active?.connection.leave();
    setActive(null);
    setSnapshot(null);
  }, [active]);

  const value = useMemo(() => ({ start, inCall: active !== null }), [start, active]);
  return (
    <CallContext.Provider value={value}>
      {children}
      {ringing && !active && <IncomingCall callerName={ringing.callerName} video={ringing.call.video}
        onAccept={(video) => void join(ringing.call, video)}
        onDecline={() => { void callsApi.decline(ringing.call.id).catch(() => undefined); setRinging(null); }}
        onReply={(text) => {
          // Decline, then say why in the chat the call came from (T-132 "reply with a message").
          const { id, conversationId } = ringing.call;
          setRinging(null);
          void callsApi.decline(id).catch(() => undefined)
            .then(() => api.sendMessage(conversationId, crypto.randomUUID(), text))
            .catch(() => setError(t("call.replyFailed")));
        }} />}
      {active && snapshot && snapshot.state !== "closed" && <CallView snapshot={snapshot} connection={active.connection} callId={active.call.id} conversationId={active.call.conversationId} onHangUp={hangUp} />}
      {error && <div className="bc-call-error" role="alert">{error}<button type="button" onClick={() => setError(null)}>{t("call.dismiss")}</button></div>}
    </CallContext.Provider>
  );
}

