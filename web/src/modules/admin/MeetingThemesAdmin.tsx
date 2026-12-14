import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { meetingThemesApi, NEW_THEME_COLOR, type MeetingTheme, type ThemeImageKind } from "../../api/meetingThemes";

const MAX_THEMES = 5;
const IMAGE_TYPES = "image/png,image/gif,image/jpeg,image/webp";

/** One theme image, loaded with the session. */
function ThemeImage({ id, kind, version }: { id: string; kind: ThemeImageKind; version: string }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    let made: string | null = null;
    void meetingThemesApi.image(id, kind).then((value) => { made = value; if (live) setUrl(value); else URL.revokeObjectURL(value); }).catch(() => undefined);
    return () => { live = false; if (made) URL.revokeObjectURL(made); };
  }, [id, kind, version]);
  return url ? <img className={kind === "logo" ? "bc-admin-theme-logo" : "bc-admin-theme-image"} src={url} alt="" /> : null;
}

/**
 * Meeting themes (T-606; Microsoft Support "Use meeting themes in Microsoft Teams": "an organization's logo, brand image, and color theme",
 * "applied to meetings and events by default"): up to 5; the first is every meeting's unless its organiser picks another or turns it off.
 */
export function MeetingThemesAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const themes = useQuery({ queryKey: ["admin-meeting-themes"], queryFn: meetingThemesApi.list });
  const [name, setName] = useState("");
  const [color, setColor] = useState(NEW_THEME_COLOR);
  const [error, setError] = useState<string | null>(null);
  // Each upload changes the version, so the shown image reloads.
  const [versions, setVersions] = useState<Record<string, number>>({});
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-meeting-themes"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  const upload = (theme: MeetingTheme, kind: ThemeImageKind, file: File | null) =>
    void run(meetingThemesApi.setImage(theme.id, kind, file)).then(() => setVersions((v) => ({ ...v, [theme.id + kind]: (v[theme.id + kind] ?? 0) + 1 })))
      .catch(() => undefined);
  const list: MeetingTheme[] = themes.data ?? [];
  return <section className="bc-admin-section" aria-label={t("admin.meetingThemes.title")}>
    <h2>{t("admin.meetingThemes.title")}</h2>
    <p className="bc-admin-hint">{t("admin.meetingThemes.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">
      {list.map((theme, index) => <li key={theme.id} aria-label={theme.name}>
        <span className="bc-admin-theme-swatch" style={{ background: theme.color }} aria-hidden="true" />
        <strong>{theme.name}</strong>{index === 0 && <small> · {t("admin.meetingThemes.default")}</small>}
        {theme.logo && <ThemeImage id={theme.id} kind="logo" version={String(versions[theme.id + "logo"] ?? 0)} />}
        {theme.image && <ThemeImage id={theme.id} kind="image" version={String(versions[theme.id + "image"] ?? 0)} />}
        {canEdit && <span className="bc-admin-actions">
          {(["logo", "image"] as const).map((kind) => <span key={kind}>
            <label>{t(`admin.meetingThemes.${kind}`)}<input type="file" accept={IMAGE_TYPES} onChange={(e) => { const file = e.target.files?.[0]; if (file) upload(theme, kind, file); }} /></label>
            {theme[kind] && <button type="button" onClick={() => upload(theme, kind, null)}>{t(`admin.meetingThemes.remove_${kind}`)}</button>}
          </span>)}
          <button type="button" onClick={() => { if (window.confirm(t("admin.meetingThemes.confirmDelete", { name: theme.name }))) void run(meetingThemesApi.remove(theme.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {themes.data?.length === 0 && <p>{t("admin.meetingThemes.none")}</p>}
    {canEdit && list.length < MAX_THEMES && <form className="bc-admin-form" aria-label={t("admin.meetingThemes.add")} onSubmit={(event) => {
      event.preventDefault();
      void run(meetingThemesApi.create(name.trim(), color)).then(() => setName("")).catch(() => undefined);
    }}>
      <label>{t("admin.meetingThemes.name")}<input value={name} maxLength={64} onChange={(e) => setName(e.target.value)} /></label>
      <label>{t("admin.meetingThemes.color")}<input type="color" value={color} onChange={(e) => setColor(e.target.value)} /></label>
      <button type="submit" className="bc-primary" disabled={!name.trim()}>{t("admin.meetingThemes.add")}</button>
    </form>}
  </section>;
}
