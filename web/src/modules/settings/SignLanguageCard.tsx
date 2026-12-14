import { useQueries } from "@tanstack/react-query";
import { Card, Form, Switch } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { UserSettings } from "../../api/types";
import { usePeopleSearch } from "../calls/peopleSearch";
import "./SignLanguageCard.css";

/** As many preferred signers as the server keeps (UserSettingsDto.MaxPreferredSigners). */
export const MAX_SIGNERS = 20;

/**
 * Sign language mode (T-498). Microsoft Support "Use Sign Language Mode in Microsoft Teams meetings" (read 2026-12-14): turned on in
 * Settings › Accessibility, "Manage preferred signers" keeps the interpreters one works with; in meetings they stay on the stage. A
 * personal setting: other people's view does not change.
 */
export function SignLanguageCard({ settings, apply }: { settings: UserSettings; apply: (values: Partial<UserSettings>) => void }) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const signers = settings.preferredSigners ?? [];
  const found = usePeopleSearch(query).filter((p) => !signers.includes(p.userId));
  const names = useQueries({ queries: signers.map((id) => ({ queryKey: ["people", id], queryFn: () => api.person(id), staleTime: 300_000 })) });
  const nameOf = (index: number) => names[index]?.data?.displayName ?? t("app.loading");
  return <Card title={<h2 className="bc-card-title">{t("settings.accessibility")}</h2>}>
    <Form.Item label={t("settings.signLanguage")} extra={t("settings.signLanguageHelp")} htmlFor="bc-sign-language">
      <Switch id="bc-sign-language" checked={settings.signLanguage === true} onChange={(value) => apply({ signLanguage: value })} />
    </Form.Item>
    <fieldset className="bc-settings-signers" disabled={settings.signLanguage !== true}>
      <legend>{t("settings.preferredSigners")}</legend>
      {signers.length === 0 ? <p>{t("settings.noSigners")}</p>
        : <ul>{signers.map((id, index) => <li key={id}>{nameOf(index)}
          <button type="button" aria-label={t("settings.removeSigner", { name: nameOf(index) })}
            onClick={() => apply({ preferredSigners: signers.filter((s) => s !== id) })}>{t("settings.remove")}</button></li>)}</ul>}
      {signers.length < MAX_SIGNERS && <>
        <label>{t("settings.addSigner")}<input value={query} onChange={(event) => setQuery(event.target.value)} /></label>
        {found.length > 0 && <ul aria-label={t("settings.signerResults")}>{found.slice(0, 8).map((p) => <li key={p.userId}>
          <button type="button" onClick={() => { apply({ preferredSigners: [...signers, p.userId] }); setQuery(""); }}>
            {t("settings.addSignerNamed", { name: p.displayName })}</button></li>)}</ul>}
      </>}
    </fieldset>
  </Card>;
}
