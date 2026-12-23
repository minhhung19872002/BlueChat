import { useState } from "react";
import { useTranslation } from "react-i18next";
import { MAX_ALT_TEXT } from "../../api/altText";

/** Alt text for an image (T-707): up to 240 characters, saved or cancelled. */
export function AltTextForm({ name, initial, onSave, onCancel }: { name: string; initial: string; onSave: (text: string) => Promise<unknown> | void; onCancel: () => void }) {
  const { t } = useTranslation();
  const [text, setText] = useState(initial);
  const [failed, setFailed] = useState(false);
  return <form className="bc-alt-text" aria-label={t("files.altTextFor", { name })} onSubmit={(event) => {
    event.preventDefault();
    event.stopPropagation(); // it sits in the message box's form: saving the text must not send the message (BUG-171)
    setFailed(false);
    void Promise.resolve(onSave(text.trim())).then(onCancel, () => setFailed(true));
  }} onKeyDown={(event) => { event.stopPropagation(); if (event.key === "Escape") onCancel(); }}>
    <label>{t("files.altText")}<textarea autoFocus value={text} maxLength={MAX_ALT_TEXT} rows={3} onChange={(event) => setText(event.target.value)} /></label>
    <span className="bc-alt-text-count" aria-live="polite">{text.length}/{MAX_ALT_TEXT}</span>
    {failed && <p role="alert">{t("files.altTextFailed")}</p>}
    <span className="bc-alt-text-actions"><button type="submit">{t("files.altTextSave")}</button><button type="button" onClick={onCancel}>{t("files.altTextCancel")}</button></span>
  </form>;
}
