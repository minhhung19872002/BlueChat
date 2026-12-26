import { useQuery } from "@tanstack/react-query";
import { useState, type CSSProperties } from "react";
import { useTranslation } from "react-i18next";
import { useParams, useSearchParams } from "react-router-dom";
import { dateFormat } from "../../format";
import { ApiError } from "../../api/errors";
import { RegistrationStatus, webinarLink, webinarsApi } from "../../api/webinars";
import { SafeHtml } from "../chat/SafeHtml";
import { GuestMeetPage } from "../guest/GuestMeetPage";
import "../guest/GuestMeetPage.css";
import { EventShare } from "./EventShare";
import { RegistrationAnswer } from "./RegistrationQuestions";
import "./WebinarPage.css";

const RESULT_KEY: Record<number, string> = {
  [RegistrationStatus.Registered]: "webinar.registered",
  [RegistrationStatus.Pending]: "webinar.pending",
  [RegistrationStatus.Waitlisted]: "webinar.waitlisted",
};

/**
 * A webinar's page (T-185, docs/00 D60): what it is, when, by whom and how many seats are left; registering (name, address
 * and the organiser's questions — or, signed in, as oneself). Opened from one's own link (`?t=`), it joins the webinar or
 * cancels the registration instead.
 */
export function WebinarPage({ signedIn, onSignIn }: { signedIn: boolean; onSignIn: () => void }) {
  const { t, i18n } = useTranslation();
  const { code = "" } = useParams();
  const [search] = useSearchParams();
  const token = search.get("t");
  // The first load in this browser session counts as a view (T-870); refetches and reloads do not.
  const page = useQuery({ queryKey: ["webinar-page", code], queryFn: () => {
    const key = `bc.webinar.viewed.${code}`;
    let view = false;
    try { view = !sessionStorage.getItem(key); sessionStorage.setItem(key, "1"); } catch { /* storage off: no count */ }
    return webinarsApi.page(code, view);
  }, retry: false });
  const [name, setName] = useState("");
  const [email, setEmail] = useState("");
  const [answers, setAnswers] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<number | null>(null);
  const [joining, setJoining] = useState(false);
  const [cancelled, setCancelled] = useState(false);
  const when = dateFormat(i18n.language, { dateStyle: "full", timeStyle: "short" });
  const until = dateFormat(i18n.language, { timeStyle: "short" });
  const why = (e: unknown) => (e instanceof ApiError && e.title ? e.title : t("error.generic"));

  if (joining && token) return <GuestMeetPage onSignIn={onSignIn} webinarToken={token} />;

  if (page.isError) {
    return <main className="bc-guest bc-webinar" aria-label={t("webinar.title")}>
      <h1>{t("webinar.title")}</h1>
      <p role="alert">{t("webinar.notFound")}</p>
      {!signedIn && <div className="bc-guest-actions"><button type="button" onClick={onSignIn}>{t("guest.signIn")}</button></div>}
    </main>;
  }
  if (!page.data) return <main className="bc-guest bc-webinar" aria-busy="true"><p>{t("app.loading")}</p></main>;
  const w = page.data;

  const register = async () => {
    setError(null);
    try {
      const filled = Object.fromEntries(Object.entries(answers).filter(([, v]) => v.trim()).map(([k, v]) => [k, v.trim()]));
      setResult(await webinarsApi.register(code, signedIn ? null : name.trim(), signedIn ? null : email.trim(), filled));
    } catch (e) {
      setError(why(e));
    }
  };
  const cancel = async () => {
    if (!token || !window.confirm(t("webinar.confirmCancel"))) return;
    setError(null);
    try {
      await webinarsApi.cancel(code, token);
      setCancelled(true);
    } catch (e) {
      setError(why(e));
    }
  };
  const complete = (signedIn || (name.trim() && /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email.trim())))
    && w.questions.every((q) => !q.required || answers[q.id]?.trim());

  return (
    <main className={`bc-guest bc-webinar${w.theming?.themeColor ? " bc-webinar-themed" : ""}`} aria-label={w.title}
      style={w.theming?.themeColor ? ({ "--bc-event": w.theming.themeColor } as CSSProperties) : undefined}>
      {/* The organiser's theming (T-337): banner, logo, and the colour of the buttons. */}
      {w.theming?.banner && <img className="bc-webinar-banner" src={webinarsApi.imageUrl(w.code, "banner")} alt="" />}
      {w.theming?.logo && <img className="bc-webinar-logo" src={webinarsApi.imageUrl(w.code, "logo")} alt={t("eventTheming.logoOf", { name: w.organizerName })} />}
      <span className="bc-webinar-kicker">{t("webinar.title")}</span>
      <h1>{w.title}</h1>
      <p className="bc-webinar-when">{when.format(new Date(w.startAt))} – {until.format(new Date(w.endAt))}</p>
      <p>{t("webinar.by", { name: w.organizerName })}</p>
      {/* The first six presenters, in the organiser's order (T-865). */}
      {(w.presenters?.length ?? 0) > 0 && <section className="bc-webinar-speakers" aria-label={t("webinar.presentersHeading")}>
        <h2>{t("webinar.presentersHeading")}</h2>
        <ul>{w.presenters!.map((p) => <li key={p.id}>
          {p.photo && <img src={webinarsApi.presenterPhotoUrl(w.code, p.id)} alt={p.name} />}
          <div><strong>{p.name}</strong>{p.title && <span>{p.title}</span>}{p.bio && <p>{p.bio}</p>}</div>
        </li>)}</ul>
      </section>}
      {w.descriptionHtml && <SafeHtml html={w.descriptionHtml} className="bc-webinar-details bc-message-body" />}
      {w.cancelled && <p role="alert">{t("webinar.cancelled")}</p>}
      {w.draft && <p className="bc-webinar-draft" role="status">{t("webinar.draftPage")}</p>}

      {token && !w.cancelled && (cancelled ? <p role="status">{t("webinar.cancelledMine")}</p> : <>
        <p>{t("webinar.yourLink")}</p>
        <div className="bc-guest-actions">
          <button type="button" className="bc-primary" onClick={() => setJoining(true)}>{t("webinar.join")}</button>
          <button type="button" onClick={() => void cancel()}>{t("webinar.cancelMine")}</button>
        </div>
        {/* The recording published to registrants (T-654). */}
        {w.recording && <p><a href={`/webinar/${encodeURIComponent(code)}/recording?t=${encodeURIComponent(token)}`}>{t("webinar.watchRecording")}</a></p>}
      </>)}

      {!token && result !== null && <p role="status">{t(RESULT_KEY[result] ?? "webinar.registered")}</p>}
      {/* "After attendees register for a public webinar, they can share the event on social media directly from the event site." (T-867) */}
      {!token && result !== null && w.socialSharing && <EventShare title={w.title} link={webinarLink(w.code)} />}
      {!token && result === null && !w.cancelled && !w.draft && (!w.registrationOpen ? <p role="status">{w.registrationOpensAt
        ? t("webinar.opensAt", { time: when.format(new Date(w.registrationOpensAt)) })
        : t("webinar.closed")}</p> : <form onSubmit={(e) => { e.preventDefault(); void register(); }}>
        {w.seatsLeft !== null && <p className="bc-guest-note">{w.seatsLeft > 0 ? t("webinar.seatsLeft", { count: w.seatsLeft }) : t("webinar.full")}</p>}
        {!signedIn && <>
          <label>{t("guest.name")}<input value={name} maxLength={100} autoComplete="name" required onChange={(e) => setName(e.target.value)} /></label>
          <label>{t("webinar.email")}<input type="email" value={email} maxLength={320} autoComplete="email" required onChange={(e) => setEmail(e.target.value)} /></label>
        </>}
        {w.questions.map((q) => <RegistrationAnswer key={q.id} question={q} value={answers[q.id] ?? ""}
          onChange={(value) => setAnswers({ ...answers, [q.id]: value })} />)}
        {error && <p role="alert">{error}</p>}
        <div className="bc-guest-actions">
          <button type="submit" className="bc-primary" disabled={!complete}>{t("webinar.register")}</button>
          {!signedIn && !w.public && <button type="button" onClick={onSignIn}>{t("guest.signIn")}</button>}
        </div>
      </form>)}
      {token && error && <p role="alert">{error}</p>}
    </main>
  );
}
