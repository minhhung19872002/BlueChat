import { Card, Form, Input, Select } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import type { UserSettings } from "../../api/types";

/** UserSettingsDto.MaxGreetingText. */
export const MAX_GREETING_TEXT = 500;

/**
 * Typed voicemail greetings (T-772; Microsoft Support "Manage your call settings in Microsoft Teams"): "Set up text-to-speech customized
 * greeting by typing your greeting in the text box. If you've recorded a greeting, it will override this setting."; "Manage your
 * out-of-office voicemail by selecting when you want your greeting to play. You can also type your custom out-of-office greeting".
 * Callers' devices read them aloud. Saved when a box loses focus.
 */
export function TypedGreetingsCard({ settings, apply }: { settings: UserSettings; apply: (values: Partial<UserSettings>) => void }) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState(settings.voicemailGreetingText ?? "");
  const [away, setAway] = useState(settings.outOfOfficeGreetingText ?? "");
  useEffect(() => setTyped(settings.voicemailGreetingText ?? ""), [settings.voicemailGreetingText]);
  useEffect(() => setAway(settings.outOfOfficeGreetingText ?? ""), [settings.outOfOfficeGreetingText]);
  return <Card title={<h2 className="bc-card-title">{t("voicemail.typedTitle")}</h2>}>
    <Form.Item label={t("voicemail.typedGreeting")} extra={t("voicemail.typedGreetingHelp")} htmlFor="bc-typed-greeting">
      <Input.TextArea id="bc-typed-greeting" value={typed} maxLength={MAX_GREETING_TEXT} showCount autoSize={{ minRows: 2, maxRows: 5 }}
        onChange={(event) => setTyped(event.target.value)}
        onBlur={() => { if (typed !== (settings.voicemailGreetingText ?? "")) apply({ voicemailGreetingText: typed }); }} />
    </Form.Item>
    <Form.Item label={t("voicemail.greetingLanguage")} extra={t("voicemail.greetingLanguageHelp")} htmlFor="bc-greeting-language">
      <Select id="bc-greeting-language" value={settings.greetingLanguage ?? ""} style={{ minWidth: 240 }}
        onChange={(value: string) => apply({ greetingLanguage: value || null })}
        options={[{ value: "", label: t("voicemail.greetingLanguageMine") }, { value: "en", label: "English" }, { value: "vi", label: "Tiếng Việt" }]} />
    </Form.Item>
    <Form.Item label={t("voicemail.awayWhen")} htmlFor="bc-away-when">
      <Select id="bc-away-when" value={settings.outOfOfficeGreeting ?? "outOfOffice"} style={{ minWidth: 240 }}
        onChange={(value: "outOfOffice" | "never") => apply({ outOfOfficeGreeting: value })}
        options={[{ value: "outOfOffice", label: t("voicemail.awayWhenOut") }, { value: "never", label: t("voicemail.awayNever") }]} />
    </Form.Item>
    <Form.Item label={t("voicemail.awayGreeting")} htmlFor="bc-away-greeting">
      <Input.TextArea id="bc-away-greeting" value={away} maxLength={MAX_GREETING_TEXT} showCount autoSize={{ minRows: 2, maxRows: 5 }}
        onChange={(event) => setAway(event.target.value)}
        onBlur={() => { if (away !== (settings.outOfOfficeGreetingText ?? "")) apply({ outOfOfficeGreetingText: away }); }} />
    </Form.Item>
  </Card>;
}
