import { Card, Form, Radio } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { efficiencyMode, setEfficiencyMode, type EfficiencyMode } from "../../media/efficiency";

/** Settings › General › "Efficiency mode" (T-748), kept on this device. */
export function EfficiencyCard() {
  const { t } = useTranslation();
  const [mode, setMode] = useState<EfficiencyMode>(efficiencyMode);
  return <Card title={<h2 className="bc-card-title">{t("settings.efficiency")}</h2>}>
    <Form.Item extra={t("settings.efficiencyHelp")}>
      <Radio.Group value={mode} onChange={(event) => { const next = event.target.value as EfficiencyMode; setMode(next); setEfficiencyMode(next); }}>
        <Radio value="auto">{t("settings.efficiencyAuto")}</Radio>
        <Radio value="never">{t("settings.efficiencyNever")}</Radio>
        <Radio value="always">{t("settings.efficiencyAlways")}</Radio>
      </Radio.Group>
    </Form.Item>
  </Card>;
}
