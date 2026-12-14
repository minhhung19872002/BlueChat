import { Card, Form, Input } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { UserSettings } from "../../api/types";
import { effectiveShortcuts, MESSAGE_SHORTCUT_ACTIONS, shortcutKey, type MessageShortcutAction } from "../chat/messageShortcuts";

/**
 * Single-character message shortcuts (T-536). Microsoft Support "What's new in Microsoft Teams" (August-September 2026, read 2026-12-14):
 * "Predefine single-character shortcuts in Teams to quickly take common messaging actions, like editing, deleting, replying, and more."
 * Each box takes the next key pressed in it; Backspace turns the action's key off. A key another action uses is not saved.
 */
export function MessageShortcutsCard({ settings, apply }: { settings: UserSettings; apply: (values: Partial<UserSettings>) => void }) {
  const { t } = useTranslation();
  const keys = effectiveShortcuts(settings.messageShortcuts);
  const [taken, setTaken] = useState<MessageShortcutAction | null>(null);
  const choose = (action: MessageShortcutAction, key: string) => {
    if (key !== "" && MESSAGE_SHORTCUT_ACTIONS.some((other) => other !== action && keys[other] === key)) {
      setTaken(action);
      return;
    }
    setTaken(null);
    apply({ messageShortcuts: { ...(settings.messageShortcuts ?? {}), [action]: key } });
  };
  const shown = (key: string) => key === "" ? t("settings.shortcutOff") : key === "Delete" ? t("settings.shortcutDelete") : key.toUpperCase();
  return (
    <Card title={<h2 className="bc-card-title">{t("settings.messageShortcuts")}</h2>}>
      <p>{t("settings.messageShortcutsHelp")}</p>
      {MESSAGE_SHORTCUT_ACTIONS.map((action) => (
        <Form.Item key={action} label={t(`settings.shortcut_${action}`)} htmlFor={`bc-shortcut-${action}`}
          validateStatus={taken === action ? "error" : undefined} help={taken === action ? t("settings.shortcutTaken") : undefined}>
          <Input id={`bc-shortcut-${action}`} readOnly value={shown(keys[action])} style={{ width: "8rem" }}
            onKeyDown={(event) => {
              if (event.key === "Tab" || event.ctrlKey || event.metaKey || event.altKey) return;
              event.preventDefault();
              if (event.key === "Backspace") choose(action, "");
              else {
                const key = shortcutKey(event.key);
                if (key) choose(action, key);
              }
            }} />
        </Form.Item>
      ))}
    </Card>
  );
}
