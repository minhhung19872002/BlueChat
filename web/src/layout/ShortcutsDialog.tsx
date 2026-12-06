import { Modal, Table } from "antd";
import { useTranslation } from "react-i18next";
import { railApps } from "./apps";

const modifier = typeof navigator !== "undefined" && /Mac/.test(navigator.platform) ? "⌘" : "Ctrl";

/** Lists the shortcuts that exist (spec §7.1: Ctrl+. opens it). Only working shortcuts are listed. */
export function ShortcutsDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const rows = [
    { key: "open", keys: `${modifier}+.`, action: t("shortcuts.open") },
    { key: "settings", keys: `${modifier}+,`, action: t("shortcuts.settings") },
    { key: "search", keys: `${modifier}+E`, action: t("shortcuts.search") },
    ...railApps.map((a, i) => ({
      key: a.key,
      keys: `${modifier}+Shift+${i + 1}`,
      action: t("shortcuts.goTo", { app: t(`nav.${a.key}`) }),
    })),
    // Where they work: in an open chat (T-044) and in a call or meeting (T-153, T-154).
    { key: "find", keys: `${modifier}+F`, action: t("shortcuts.findInChat") },
    { key: "mic", keys: `${modifier}+Shift+M`, action: t("shortcuts.mic") },
    { key: "camera", keys: `${modifier}+Shift+O`, action: t("shortcuts.camera") },
    { key: "hand", keys: `${modifier}+Shift+K`, action: t("shortcuts.hand") },
  ];
  return (
    <Modal open={open} onCancel={onClose} footer={null} title={t("shortcuts.title")} destroyOnHidden>
      <Table
        size="small"
        pagination={false}
        rowKey="key"
        dataSource={rows}
        showHeader={false}
        columns={[
          { dataIndex: "keys", render: (k: string) => <kbd className="bc-kbd">{k}</kbd>, width: "40%" },
          { dataIndex: "action" },
        ]}
      />
    </Modal>
  );
}
