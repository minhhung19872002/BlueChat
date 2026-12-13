import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import type { Meeting } from "../../api/meetings";
import { uploadFile } from "../../api/tus";
import { webinarsApi } from "../../api/webinars";
import { ApiError } from "../../api/errors";
import { palettes } from "../../theme/tokens";
import "../calendar/CalendarWorkspace.css";

/** The sizes Microsoft recommends ("at least 920x230px" for the banner, "at least 280x280px" for the logo); smaller is allowed, with a warning. */
const MIN = { banner: [920, 230], logo: [280, 280] } as const;

type Part = "banner" | "logo";

/** How large a chosen image is, to warn when it is under the recommended size. */
function sizeOf(file: File): Promise<[number, number] | null> {
  return new Promise((resolve) => {
    const url = URL.createObjectURL(file);
    const image = new Image();
    image.onload = () => { resolve([image.naturalWidth, image.naturalHeight]); URL.revokeObjectURL(url); };
    image.onerror = () => { resolve(null); URL.revokeObjectURL(url); };
    image.src = url;
  });
}

/**
 * An event's theming (T-337; Microsoft Support "Customize a town hall in Microsoft Teams": "Banner image", "Logo", "Theme color"): the
 * organisers of a webinar or town hall choose them; the registration page and the event's mails show them.
 */
export function EventThemingDialog({ meeting, onClose }: { meeting: Meeting; onClose: () => void }) {
  const { t } = useTranslation();
  const [files, setFiles] = useState<Record<Part, string | null>>({ banner: null, logo: null });
  const [colour, setColour] = useState<string | null>(null);
  const [busy, setBusy] = useState<Part | "save" | null>(null);
  const [warning, setWarning] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loaded, setLoaded] = useState(false);
  useEffect(() => {
    void webinarsApi.theming(meeting.id).then((theming) => {
      setFiles({ banner: theming.bannerFileId ?? null, logo: theming.logoFileId ?? null });
      setColour(theming.themeColor);
      setLoaded(true);
    }).catch(() => setLoaded(true));
  }, [meeting.id]);
  const why = (e: unknown) => (e instanceof ApiError && e.title ? e.title : t("meeting.failed"));

  const choose = async (part: Part, file: File | undefined) => {
    if (!file) return;
    setError(null);
    setWarning(null);
    const size = await sizeOf(file);
    const [w, h] = MIN[part];
    if (size && (size[0] < w || size[1] < h)) setWarning(t(`eventTheming.${part}Small`, { width: w, height: h }));
    setBusy(part);
    try {
      const id = await uploadFile(meeting.conversationId, file);
      setFiles((current) => ({ ...current, [part]: id }));
    } catch (e) {
      setError(why(e));
    } finally {
      setBusy(null);
    }
  };

  const save = async () => {
    setBusy("save");
    setError(null);
    try {
      await webinarsApi.saveTheming(meeting.id, { bannerFileId: files.banner, logoFileId: files.logo, themeColor: colour });
      onClose();
    } catch (e) {
      setError(why(e));
    } finally {
      setBusy(null);
    }
  };

  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={t("eventTheming.title")}>
      <h2>{t("eventTheming.title")}</h2>
      <p>{t("eventTheming.hint")}</p>
      {loaded && (["banner", "logo"] as const).map((part) => (
        <fieldset key={part} className="bc-meeting-options">
          <legend>{t(`eventTheming.${part}`)}</legend>
          <p>{files[part] ? t("eventTheming.chosen") : t("eventTheming.default")}</p>
          <label>{t("eventTheming.choose")}
            <input type="file" accept="image/png,image/jpeg,image/gif,image/webp" disabled={busy !== null}
              onChange={(event) => { void choose(part, event.currentTarget.files?.[0]); event.currentTarget.value = ""; }} />
          </label>
          {files[part] && <button type="button" disabled={busy !== null} onClick={() => setFiles((current) => ({ ...current, [part]: null }))}>
            {t("eventTheming.remove")}</button>}
        </fieldset>
      ))}
      {loaded && <fieldset className="bc-meeting-options">
        <legend>{t("eventTheming.color")}</legend>
        <label className="bc-meeting-switch"><input type="checkbox" checked={colour !== null}
          onChange={(event) => setColour(event.target.checked ? palettes.light.primary : null)} />{t("eventTheming.customColor")}</label>
        {colour !== null && <label>{t("eventTheming.color")}
          <input type="color" value={colour} onChange={(event) => setColour(event.target.value)} /></label>}
      </fieldset>}
      {busy === "banner" || busy === "logo" ? <p role="status">{t("eventTheming.uploading")}</p> : null}
      {warning && <p role="status">{warning}</p>}
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-dialog-actions">
        <button type="button" className="bc-primary" disabled={!loaded || busy !== null} onClick={() => void save()}>{t("eventTheming.save")}</button>
        <button type="button" onClick={onClose}>{t("eventTheming.cancel")}</button>
      </div>
    </div>
  );
}

