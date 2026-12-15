import type { TFunction } from "i18next";
import { useTranslation } from "react-i18next";
import type { WebinarQuestion } from "../../api/webinars";

/**
 * A webinar's registration questions (T-648; Microsoft Learn "Manage the registration form for Teams events", updated 2026-11-07, read
 * 2026-12-15): standard ones ("Organizers can't edit these preset questions") and custom ones as "Text input, Choices, Checkbox (Yes/No)".
 * The events policy's AllowedQuestionTypesInRegistrationForm decides which of them the organiser may add.
 */
export const PRESETS = ["address", "city", "state", "postalCode", "country", "industry", "jobTitle", "organization", "legalTerms"] as const;
/** The legal terms the organiser writes (T-661): registrants "view and accept" them. */
export const MAX_TERMS = 4000;
export const MAX_QUESTIONS = 10;
export const MAX_CHOICES = 10;
type Kind = "text" | "choice" | "yesNo";

/** What a question reads as: a standard one in the reader's language. */
export function questionLabel(t: TFunction, q: WebinarQuestion): string {
  return q.preset ? t(`webinar.preset_${q.preset}`) : q.label;
}

/** A question ready to save, or null when it is not filled in yet. */
export function finished(q: WebinarQuestion): WebinarQuestion | null {
  if (q.preset === "legalTerms") {
    const terms = q.terms?.trim() ?? "";
    return terms ? { id: q.id, label: "", required: q.required, preset: q.preset, terms } : null;
  }
  if (q.preset) return { id: q.id, label: "", required: q.required, preset: q.preset };
  const label = q.label.trim();
  if (!label) return null;
  if (q.kind === "choice") {
    const choices = (q.choices ?? []).map((c) => c.trim()).filter(Boolean);
    return choices.length >= 2 ? { id: q.id, label, required: q.required, kind: "choice", choices } : null;
  }
  return { id: q.id, label, required: q.required, ...(q.kind === "yesNo" ? { kind: "yesNo" } : {}) };
}

const newId = (n: number) => `q${Date.now().toString(36)}${n}`;

export function RegistrationQuestionsEditor({ questions, onChange, allowed }: {
  questions: WebinarQuestion[]; onChange: (questions: WebinarQuestion[]) => void; allowed: string;
}) {
  const { t } = useTranslation();
  const set = (id: string, change: Partial<WebinarQuestion>) => onChange(questions.map((x) => (x.id === id ? { ...x, ...change } : x)));
  const standardAllowed = allowed !== "DefaultOnly";
  const customAllowed = allowed === "AllQuestions";
  const unused = PRESETS.filter((p) => !questions.some((q) => q.preset === p));
  const room = questions.length < MAX_QUESTIONS;
  return <fieldset className="bc-webinar-settings">
    <legend>{t("webinar.questions")}</legend>
    {!customAllowed && <p className="bc-webinar-note">{t(standardAllowed ? "webinar.questionsStandardOnly" : "webinar.questionsNone")}</p>}
    {questions.map((q, index) => <div key={q.id} className="bc-webinar-question">
      {q.preset ? <span>{questionLabel(t, q)}</span> : <>
        <input aria-label={t("webinar.questionLabel", { number: index + 1 })} value={q.label} maxLength={200}
          onChange={(e) => set(q.id, { label: e.target.value })} />
        <select aria-label={t("webinar.questionKind", { number: index + 1 })} value={q.kind ?? "text"}
          onChange={(e) => {
            const kind = e.target.value as Kind;
            set(q.id, { kind: kind === "text" ? undefined : kind, choices: kind === "choice" ? (q.choices?.length ? q.choices : ["", ""]) : undefined });
          }}>
          {(["text", "choice", "yesNo"] as const).map((k) => <option key={k} value={k}>{t(`webinar.kind_${k}`)}</option>)}
        </select>
      </>}
      <label><input type="checkbox" checked={q.required} onChange={(e) => set(q.id, { required: e.target.checked })} />{t("meeting.required")}</label>
      <button type="button" aria-label={t("webinar.removeQuestion", { number: index + 1 })} onClick={() => onChange(questions.filter((x) => x.id !== q.id))}>×</button>
      {q.preset === "legalTerms" && <textarea className="bc-webinar-terms" aria-label={t("webinar.termsText")} value={q.terms ?? ""} maxLength={MAX_TERMS}
        rows={4} placeholder={t("webinar.termsPlaceholder")} onChange={(e) => set(q.id, { terms: e.target.value })} />}
      {q.kind === "choice" && <ol className="bc-webinar-choices">
        {(q.choices ?? []).map((c, i) => <li key={i}>
          <input aria-label={t("webinar.choiceLabel", { number: i + 1 })} value={c} maxLength={100}
            onChange={(e) => set(q.id, { choices: (q.choices ?? []).map((x, j) => (j === i ? e.target.value : x)) })} />
          {(q.choices?.length ?? 0) > 2 && <button type="button" aria-label={t("webinar.removeChoice", { number: i + 1 })}
            onClick={() => set(q.id, { choices: (q.choices ?? []).filter((_, j) => j !== i) })}>×</button>}
        </li>)}
        {(q.choices?.length ?? 0) < MAX_CHOICES && <li><button type="button" onClick={() => set(q.id, { choices: [...(q.choices ?? []), ""] })}>
          {t("webinar.addChoice")}</button></li>}
      </ol>}
    </div>)}
    {room && standardAllowed && unused.length > 0 && <select aria-label={t("webinar.addStandard")} value=""
      onChange={(e) => onChange([...questions, { id: newId(questions.length), label: "", required: false, preset: e.target.value }])}>
      <option value="">{t("webinar.addStandard")}</option>
      {unused.map((p) => <option key={p} value={p}>{t(`webinar.preset_${p}`)}</option>)}
    </select>}
    {room && customAllowed && <button type="button" onClick={() => onChange([...questions, { id: newId(questions.length), label: "", required: false }])}>
      {t("webinar.addQuestion")}</button>}
  </fieldset>;
}

/** One answer on the registration page: free text, one of the choices, or yes/no. */
export function RegistrationAnswer({ question: q, value, onChange }: { question: WebinarQuestion; value: string; onChange: (value: string) => void }) {
  const { t } = useTranslation();
  const label = questionLabel(t, q);
  const title = q.required ? t("webinar.requiredQuestion", { label }) : label;
  if (q.preset === "legalTerms") {
    return <fieldset className="bc-webinar-answer"><legend>{title}</legend>
      <p className="bc-webinar-terms-text">{q.terms}</p>
      <label><input type="checkbox" checked={value === "yes"} required={q.required} onChange={(e) => onChange(e.target.checked ? "yes" : "")} />
        {t("webinar.acceptTerms")}</label>
    </fieldset>;
  }
  if (q.kind === "choice" || q.kind === "yesNo") {
    const options: [string, string][] = q.kind === "choice" ? (q.choices ?? []).map((c) => [c, c]) : [["yes", t("webinar.yes")], ["no", t("webinar.no")]];
    return <fieldset className="bc-webinar-answer"><legend>{title}</legend>
      {options.map(([v, text]) => <label key={v}><input type="radio" name={`answer-${q.id}`} value={v} checked={value === v} required={q.required}
        onChange={() => onChange(v)} />{text}</label>)}
    </fieldset>;
  }
  return <label>{title}<input value={value} maxLength={1000} required={q.required} onChange={(e) => onChange(e.target.value)} /></label>;
}
