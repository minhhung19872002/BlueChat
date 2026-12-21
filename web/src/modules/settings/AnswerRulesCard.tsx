import { Card, Form, Select } from "antd";
import { useTranslation } from "react-i18next";
import type { UserSettings, VoicemailAnswerRule } from "../../api/types";
import { People } from "./CallHandlingCard";

const RULES: VoicemailAnswerRule[] = ["record", "recordOrTransfer", "endWithoutGreeting", "greetingThenEnd", "transfer"];

/**
 * Call answer rules (T-849; Microsoft Support "Manage your call settings in Microsoft Teams", read 2026-12-21): what happens once a call
 * reaches voicemail. "By default, Teams plays your voicemail greeting and lets the caller record a message."; the others let the caller
 * record or be transferred, end the call with or without the greeting, or transfer it, to the person under "Where should they be
 * transferred?".
 */
export function AnswerRulesCard({ settings, apply }: { settings: UserSettings; apply: (values: Partial<UserSettings>) => void }) {
  const { t } = useTranslation();
  const rule = settings.voicemailAnswerRule ?? "record";
  return <Card title={<h2 className="bc-card-title">{t("voicemail.rulesTitle")}</h2>}>
    <Form.Item label={t("voicemail.rule")} htmlFor="bc-answer-rule">
      <Select id="bc-answer-rule" value={rule} style={{ minWidth: 320 }} onChange={(value: VoicemailAnswerRule) => apply({ voicemailAnswerRule: value })}
        options={RULES.map((value) => ({ value, label: t(`voicemail.rules.${value}`) }))} />
    </Form.Item>
    {(rule === "transfer" || rule === "recordOrTransfer") && <People legend={t("voicemail.transferTo")}
      chosen={settings.voicemailTransferUserId ? [settings.voicemailTransferUserId] : []} max={1}
      onChange={(ids) => apply({ voicemailTransferUserId: ids[0] ?? null })} />}
  </Card>;
}
