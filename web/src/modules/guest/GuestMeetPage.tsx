import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useParams } from "react-router-dom";
import { ApiError } from "../../api/client";
import { GuestState, guestJoin, type GuestJoin, guestReportQuality } from "../../api/guest";
import { CallConnection, VIDEO_TILES, type CallSnapshot } from "../../media/callConnection";
import { CallView } from "../../media/CallView";
import "../../media/calls.css";
import "./GuestMeetPage.css";

/** How often a waiting guest asks again (the guest has no live events). */
export const GUEST_POLL_MS = 3000;

type Step =
  | { kind: "form"; error?: string }
  | { kind: "waiting"; join: GuestJoin }
  | { kind: "consent"; join: GuestJoin }
  | { kind: "denied" }
  | { kind: "left" }
  | { kind: "in"; connection: CallConnection; join: GuestJoin };

/**
 * Joining a meeting without an account (T-178, docs/00 D47): a name and the passcode, then waiting for the meeting to start
 * and in its lobby until someone lets them in; then the call itself. Guests have no chat, notes or Q&A (as in Teams).
 * A webinar registrant's own link (T-187) stands in for name and passcode: they go straight to waiting.
 */
export function GuestMeetPage({ onSignIn, webinarToken }: { onSignIn: () => void; webinarToken?: string }) {
  const { t } = useTranslation();
  const { code = "" } = useParams();
  const [name, setName] = useState("");
  const [passcode, setPasscode] = useState("");
  const [step, setStep] = useState<Step>({ kind: "form" });
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  const details = useRef({ name: "", passcode: "", consent: false });

  const ask = async (): Promise<void> => {
    try {
      const join = await (webinarToken ? guestJoin(code, "", "", webinarToken, details.current.consent)
        : guestJoin(code, details.current.name, details.current.passcode, undefined, details.current.consent));
      if (join.state === GuestState.Denied) setStep({ kind: "denied" });
      else if (join.state === GuestState.ConsentRequired) setStep({ kind: "consent", join });
      else if (join.state === GuestState.Admitted && join.ticket) enter(join);
      else setStep({ kind: "waiting", join });
    } catch (e) {
      // The API's own words, in the language asked for; a generic line otherwise.
      setStep({ kind: "form", error: e instanceof ApiError && e.title ? e.title : t("error.generic") });
    }
  };

  const enter = (join: GuestJoin) => {
    const ticket = join.ticket!;
    // Reconnecting asks for a fresh ticket the same way (the pass keeps the same guest).
    const connection = new CallConnection(ticket.participant, VIDEO_TILES, true, async () => {
      const again = await (webinarToken ? guestJoin(code, "", "", webinarToken, details.current.consent)
        : guestJoin(code, details.current.name, details.current.passcode, undefined, details.current.consent));
      if (!again.ticket) throw new Error("not admitted");
      return { signalUrl: again.ticket.signalUrl, ticket: again.ticket.ticket };
    });
    connection.subscribe(setSnapshot);
    // Guests' connections count in the call quality reports too (T-242).
    connection.onQuality = (summary) => void guestReportQuality(code, ticket.callId, summary).catch(() => undefined);
    void connection.join(ticket.signalUrl, ticket.ticket).catch(() => undefined);
    setStep({ kind: "in", connection, join });
  };

  // With a registrant's link there is nothing to fill in.
  useEffect(() => {
    if (webinarToken) void ask();
    // Once, on opening.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // While waiting, ask again every few seconds.
  useEffect(() => {
    if (step.kind !== "waiting") return;
    const timer = window.setTimeout(() => void ask(), GUEST_POLL_MS);
    return () => window.clearTimeout(timer);
    // Each answer schedules the next question.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [step]);

  if (step.kind === "in" && snapshot) {
    return <CallView snapshot={snapshot} connection={step.connection} callId={step.join.ticket!.callId} role={step.join.ticket!.role ?? null}
      permissions={step.join.ticket!.permissions ?? 0} onHangUp={() => { step.connection.leave(); setStep({ kind: "left" }); }} />;
  }

  return (
    <main className="bc-guest" aria-label={t("guest.title")}>
      <h1>{t("guest.title")}</h1>
      {step.kind === "form" && webinarToken && (step.error ? <p role="alert">{step.error}</p> : <p role="status">{t("call.connecting")}</p>)}
      {step.kind === "form" && !webinarToken && <form onSubmit={(e) => {
        e.preventDefault();
        details.current = { name: name.trim(), passcode: passcode.trim(), consent: false };
        void ask();
      }}>
        <label>{t("guest.name")}<input value={name} maxLength={64} autoComplete="name" required onChange={(e) => setName(e.target.value)} /></label>
        <label>{t("meeting.passcode")}<input value={passcode} maxLength={32} autoComplete="off" required onChange={(e) => setPasscode(e.target.value)} /></label>
        {step.error && <p role="alert">{step.error}</p>}
        <p className="bc-guest-note">{t("guest.unverified")}</p>
        <div className="bc-guest-actions">
          <button type="submit" className="bc-primary" disabled={!name.trim() || !passcode.trim()}>{t("guest.join")}</button>
          <button type="button" onClick={onSignIn}>{t("guest.signIn")}</button>
        </div>
      </form>}
      {step.kind === "waiting" && <section role="status">
        <h2>{step.join.title}</h2>
        <p>{t(step.join.state === GuestState.NotStarted ? "guest.notStarted" : "guest.lobby")}</p>
      </section>}
      {step.kind === "consent" && <section aria-labelledby="bc-guest-consent">
        <h2 id="bc-guest-consent">{t("call.consentTitle")}</h2>
        <p className="bc-call-consent-text">{step.join.consentMessage || t("call.consentDefault")}</p>
        <div className="bc-guest-actions">
          <button type="button" className="bc-primary" onClick={() => { details.current = { ...details.current, consent: true }; void ask(); }}>{t("call.consentAgree")}</button>
          <button type="button" onClick={() => setStep({ kind: "left" })}>{t("call.consentCancel")}</button>
        </div>
      </section>}
      {step.kind === "in" && <p role="status">{t("call.connecting")}</p>}
      {step.kind === "denied" && <p role="alert">{t("guest.denied")}</p>}
      {step.kind === "left" && <p role="status">{t("guest.left")}</p>}
    </main>
  );
}
