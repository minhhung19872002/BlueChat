import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useParams } from "react-router-dom";
import { ApiError } from "../../api/client";
import { GuestState, guestJoin, type GuestJoin, guestReportQuality, guestRate } from "../../api/guest";
import { CallConnection, VIDEO_TILES, type CallSnapshot } from "../../media/callConnection";
import { CallSurvey } from "../../media/CallSurvey";
import { CallView } from "../../media/CallView";
import { dropDevices } from "../../media/openDevices";
import { PreJoin, type PreJoinChoice } from "../../media/PreJoin";
import { CallPermission } from "../../api/calls";
import { useMeetingSecret } from "../calendar/meetingSecret";
import "../../media/calls.css";
import { ConsentMessage } from "../../media/ConsentMessage";
import "./GuestMeetPage.css";

/** How often a waiting guest asks again (the guest has no live events). */
export const GUEST_POLL_MS = 3000;

type Step =
  | { kind: "form"; error?: string }
  | { kind: "devices" }
  | { kind: "asking" }
  | { kind: "waiting"; join: GuestJoin }
  | { kind: "consent"; join: GuestJoin }
  | { kind: "verify"; error?: string }
  | { kind: "code"; error?: string }
  | { kind: "captcha"; image: string; error?: string }
  | { kind: "denied" }
  | { kind: "left"; survey?: string }
  | { kind: "in"; connection: CallConnection; join: GuestJoin; speaker?: string; noAudio?: boolean };

/**
 * Joining a meeting without an account (T-178, docs/00 D47): a name, and the passcode when they came by the ID
 * alone (a shared link carries a secret instead, T-1000), then waiting for the meeting to start
 * and in its lobby until someone lets them in; then the call itself. Guests have no chat, notes or Q&A (as in Teams).
 * A webinar registrant's own link (T-187) stands in for name and passcode. Everyone sees and chooses their devices before joining, as
 * people with an account do, and joins without a microphone or camera when none opens (BUG-335).
 */
export function GuestMeetPage({ onSignIn, webinarToken }: { onSignIn: () => void; webinarToken?: string | undefined }) {
  const { t } = useTranslation();
  const { code = "" } = useParams();
  const [secret, forget] = useMeetingSecret(code);
  const [name, setName] = useState("");
  const [passcode, setPasscode] = useState("");
  const [step, setStep] = useState<Step>({ kind: webinarToken ? "devices" : "form" });
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  const details = useRef({ name: "", passcode: "", linkSecret: null as string | null, consent: false, email: "", emailCode: "", captcha: "" });
  /** The devices chosen before joining, open while I wait to be let in; the call takes them. */
  const prepared = useRef<PreJoinChoice | null>(null);
  const closeDevices = () => { prepared.current?.media.getTracks().forEach((track) => track.stop()); prepared.current = null; };
  useEffect(() => closeDevices, []);
  // The CAPTCHA the organiser's policy may ask for (T-758).
  const [captcha, setCaptcha] = useState("");
  // Verifying my address (T-605): the address, then the code mailed to it.
  const [email, setEmail] = useState("");
  const [emailCode, setEmailCode] = useState("");
  const verifying = useRef<"verify" | "code" | null>(null);

  const send = (captchaTyped?: string) => webinarToken ? guestJoin(code, "", "", webinarToken, details.current.consent)
    : guestJoin(code, details.current.name, details.current.passcode, undefined, details.current.consent,
      { email: details.current.email, emailCode: details.current.emailCode, captcha: captchaTyped,
        ...(details.current.linkSecret ? { linkSecret: details.current.linkSecret } : {}) });

  const ask = async (): Promise<void> => {
    try {
      const join = await send(details.current.captcha);
      // A wrong answer comes back with a new picture; once solved, the server remembers it.
      const answered = details.current.captcha !== "";
      details.current = { ...details.current, captcha: "" };
      if (join.state === GuestState.CaptchaRequired && join.captchaImage) {
        setCaptcha("");
        setStep({ kind: "captcha", image: join.captchaImage, error: answered ? t("guest.captchaWrong") : undefined });
      } else if (join.state === GuestState.Denied) { closeDevices(); setStep({ kind: "denied" }); }
      else if (join.state === GuestState.ConsentRequired) setStep({ kind: "consent", join });
      else if (join.state === GuestState.VerificationRequired) { verifying.current = "verify"; setStep({ kind: "verify" }); }
      else if (join.state === GuestState.CodeSent) { verifying.current = "code"; setStep({ kind: "code" }); }
      else if (join.state === GuestState.Admitted && join.ticket) enter(join);
      else setStep({ kind: "waiting", join });
    } catch (e) {
      // The API's own words, in the language asked for; a generic line otherwise.
      const error = e instanceof ApiError && e.title ? e.title : t("error.generic");
      // A wrong or old code keeps me where I was, to try again or ask for a new one.
      if (verifying.current === "code" && e instanceof ApiError && e.code.startsWith("guest_code_")) setStep({ kind: "code", error });
      else if (verifying.current === "verify" && e instanceof ApiError && e.code === "guest_email_invalid") setStep({ kind: "verify", error });
      // The organiser renewed the link since: the new link or the passcode is needed.
      else if (details.current.linkSecret && e instanceof ApiError && e.code === "meeting_not_found") {
        closeDevices();
        forget();
        setStep({ kind: "form", error: t("meeting.linkEnded") });
      } else { closeDevices(); setStep({ kind: "form", error }); }
    }
  };

  const enter = (join: GuestJoin) => {
    const ticket = join.ticket!;
    const choice = prepared.current;
    prepared.current = null; // the call's to close from here
    const permissions = ticket.permissions ?? 0;
    const [mayTalk, mayShow] = [(permissions & CallPermission.Microphone) !== 0, (permissions & CallPermission.Camera) !== 0];
    if (choice && !mayTalk) dropDevices(choice.media, "audio");
    if (choice && !mayShow) dropDevices(choice.media, "video");
    // Reconnecting asks for a fresh ticket the same way (the pass keeps the same guest).
    const connection = new CallConnection(ticket.participant, VIDEO_TILES, mayShow && choice?.cameraOn !== false, async () => {
      const again = await send();
      if (!again.ticket) throw new Error("not admitted");
      return { signalUrl: again.ticket.signalUrl, ticket: again.ticket.ticket };
    });
    connection.subscribe(setSnapshot);
    // Guests' connections count in the call quality reports too (T-242).
    connection.onQuality = (summary) => void guestReportQuality(code, ticket.callId, summary).catch(() => undefined);
    void connection.join(ticket.signalUrl, ticket.ticket, choice?.media, mayTalk).then(() => {
      if (!mayTalk || choice?.micOn === false) connection.setMic(false);
    }).catch(() => {
      // The node cannot be reached: back to the start, saying so.
      connection.leave();
      setStep({ kind: "form", error: t("call.unreachable") });
    });
    setStep({ kind: "in", connection, join, speaker: choice?.speaker, noAudio: choice?.noAudio });
  };

  // While waiting, ask again every few seconds.
  useEffect(() => {
    if (step.kind !== "waiting") return;
    const timer = window.setTimeout(() => void ask(), GUEST_POLL_MS);
    return () => window.clearTimeout(timer);
    // Each answer schedules the next question.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [step]);

  // "When a meeting or event ends, anonymous participants see a prompt on the screen that gives them the option to provide feedback"
  // (T-804), unless the organisation turned it off.
  const leave = (current: Extract<Step, { kind: "in" }>) => {
    current.connection.leave();
    setStep({ kind: "left", survey: current.join.survey ? current.join.ticket!.callId : undefined });
  };
  useEffect(() => {
    if (step.kind === "in" && snapshot?.state === "closed") leave(step);
    // Only when the node closes the connection.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [snapshot?.state]);

  if (step.kind === "in" && snapshot && snapshot.state !== "closed") {
    return <CallView snapshot={snapshot} connection={step.connection} callId={step.join.ticket!.callId} role={step.join.ticket!.role ?? null}
      permissions={step.join.ticket!.permissions ?? 0} speaker={step.speaker} noAudio={step.noAudio} guestCode={step.join.chat ? code : null} cartCaptions={step.join.ticket!.cartCaptions === true} onHangUp={() => leave(step)} />;
  }

  if (step.kind === "devices") {
    return <PreJoin title={t("guest.title")} onCancel={() => setStep(webinarToken ? { kind: "left" } : { kind: "form" })}
      onJoin={(choice) => { prepared.current = choice; setStep({ kind: "asking" }); void ask(); }} />;
  }

  return (
    <main className="bc-guest" aria-label={t("guest.title")}>
      <h1>{t("guest.title")}</h1>
      {step.kind === "form" && webinarToken && <><p role="alert">{step.error}</p>
        <div className="bc-guest-actions"><button type="button" className="bc-primary" onClick={() => setStep({ kind: "devices" })}>{t("call.trouble.retry")}</button></div></>}
      {step.kind === "asking" && <p role="status">{t("call.connecting")}</p>}
      {step.kind === "form" && !webinarToken && <form onSubmit={(e) => {
        e.preventDefault();
        details.current = { name: name.trim(), passcode: secret ? "" : passcode.trim(), linkSecret: secret, consent: false, email: "", emailCode: "", captcha: "" };
        setStep({ kind: "devices" });
      }}>
        <label>{t("guest.name")}<input value={name} maxLength={64} autoComplete="name" required onChange={(e) => setName(e.target.value)} /></label>
        {/* Not required: a town hall's invitation has none (BUG-336), and only the server may say which meetings those are. */}
        {!secret && <><label>{t("meeting.passcode")}<input value={passcode} maxLength={32} autoComplete="off" aria-describedby="bc-guest-passcode"
          onChange={(e) => setPasscode(e.target.value)} /></label>
          <p id="bc-guest-passcode" className="bc-guest-note">{t("guest.passcodeHint")}</p></>}
        {step.error && <p role="alert">{step.error}</p>}
        <p className="bc-guest-note">{t("guest.unverified")}</p>
        <div className="bc-guest-actions">
          <button type="submit" className="bc-primary" disabled={!name.trim()}>{t("guest.next")}</button>
          <button type="button" onClick={onSignIn}>{t("guest.signIn")}</button>
        </div>
      </form>}
      {step.kind === "waiting" && <section role="status">
        <h2>{step.join.title}</h2>
        <p>{t(step.join.state === GuestState.NotStarted ? "guest.notStarted" : "guest.lobby")}</p>
        {typeof step.join.peopleIn === "number" && <p>
          {t("meeting.peopleIn", { count: step.join.peopleIn })} · {t(step.join.organizerIn ? "meeting.organizerIn" : "meeting.organizerNotIn")}</p>}
        {/* The organisers' lobby chat (T-732), read-only, as for people with an account (T-711). */}
        {(step.join.lobbyMessages?.length ?? 0) > 0 && <section className="bc-lobby-chat" aria-label={t("call.lobbyChat")}>
          <h3>{t("call.lobbyChat")}</h3>
          <ol aria-live="polite">{step.join.lobbyMessages!.map((message) => <li key={message.id}>
            <strong>{message.senderName}</strong>{" "}
            <time dateTime={message.sentAt}>{new Date(message.sentAt).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}</time>
            <p>{message.text}</p>
          </li>)}</ol>
        </section>}
      </section>}
      {step.kind === "consent" && <section aria-labelledby="bc-guest-consent">
        <h2 id="bc-guest-consent">{step.join.consentTitle || t("call.consentTitle")}</h2>
        <ConsentMessage text={step.join.consentMessage || t("call.consentDefault")} />
        <div className="bc-guest-actions">
          <button type="button" className="bc-primary" onClick={() => { details.current = { ...details.current, consent: true }; void ask(); }}>{t("call.consentAgree")}</button>
          <button type="button" onClick={() => { closeDevices(); setStep({ kind: "left" }); }}>{t("call.consentCancel")}</button>
        </div>
      </section>}
      {/* "Require unverified participants to verify their info before joining" (T-605): my address, then the code mailed to it. */}
      {step.kind === "verify" && <form aria-labelledby="bc-guest-verify" onSubmit={(e) => {
        e.preventDefault();
        details.current = { ...details.current, email: email.trim(), emailCode: "" };
        void ask();
      }}>
        <h2 id="bc-guest-verify">{t("guest.verifyTitle")}</h2>
        <p>{t("guest.verifyText")}</p>
        <label>{t("guest.email")}<input type="email" value={email} maxLength={320} autoComplete="email" required onChange={(e) => setEmail(e.target.value)} /></label>
        {step.error && <p role="alert">{step.error}</p>}
        <div className="bc-guest-actions"><button type="submit" className="bc-primary" disabled={!email.trim()}>{t("guest.sendCode")}</button></div>
      </form>}
      {step.kind === "code" && <form aria-labelledby="bc-guest-code" onSubmit={(e) => {
        e.preventDefault();
        details.current = { ...details.current, emailCode: emailCode.trim() };
        void ask();
      }}>
        <h2 id="bc-guest-code">{t("guest.codeTitle")}</h2>
        <p>{t("guest.codeSent", { email: details.current.email })}</p>
        <label>{t("guest.code")}<input value={emailCode} inputMode="numeric" maxLength={6} autoComplete="one-time-code" required
          onChange={(e) => setEmailCode(e.target.value.replace(/\D/g, ""))} /></label>
        {step.error && <p role="alert">{step.error}</p>}
        <div className="bc-guest-actions">
          <button type="submit" className="bc-primary" disabled={emailCode.length !== 6}>{t("guest.verify")}</button>
          <button type="button" onClick={() => { details.current = { ...details.current, emailCode: "" }; setEmailCode(""); void ask(); }}>{t("guest.newCode")}</button>
          <button type="button" onClick={() => { verifying.current = "verify"; setStep({ kind: "verify" }); }}>{t("guest.otherEmail")}</button>
        </div>
      </form>}
      {/* "Anonymous users … must complete a CAPTCHA challenge to join the meeting" (T-758). */}
      {step.kind === "captcha" && <form aria-labelledby="bc-guest-captcha" onSubmit={(e) => {
        e.preventDefault();
        details.current = { ...details.current, captcha: captcha.trim() };
        void ask();
      }}>
        <h2 id="bc-guest-captcha">{t("guest.captchaTitle")}</h2>
        <p>{t("guest.captchaText")}</p>
        <img className="bc-guest-captcha" src={step.image} alt={t("guest.captchaImage")} />
        <label>{t("guest.captchaAnswer")}<input value={captcha} maxLength={16} autoComplete="off" autoCapitalize="characters" spellCheck={false} required
          onChange={(e) => setCaptcha(e.target.value)} /></label>
        {step.error && <p role="alert">{step.error}</p>}
        <div className="bc-guest-actions">
          <button type="submit" className="bc-primary" disabled={!captcha.trim()}>{t("guest.captchaSubmit")}</button>
          <button type="button" onClick={() => void ask()}>{t("guest.captchaNew")}</button>
        </div>
      </form>}
      {step.kind === "in" && <p role="status">{t("call.connecting")}</p>}
      {step.kind === "denied" && <p role="alert">{t("guest.denied")}</p>}
      {step.kind === "left" && <p role="status">{t("guest.left")}</p>}
      {step.kind === "left" && step.survey && <CallSurvey callId={step.survey} send={(callId, rating, comment) => guestRate(code, callId, rating, comment)}
        onDone={() => setStep({ kind: "left" })} />}
    </main>
  );
}
