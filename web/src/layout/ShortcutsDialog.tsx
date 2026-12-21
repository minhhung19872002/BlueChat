import { Input, Modal, Table } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { railApps } from "./apps";
import { inDesktopApp } from "../desktop/bridge";

const modifier = typeof navigator !== "undefined" && /Mac/.test(navigator.platform) ? "⌘" : "Ctrl";

/** Lists the shortcuts that exist (spec §7.1: Ctrl+. opens it). Only working shortcuts are listed. */
export function ShortcutsDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  // Search (T-311; Microsoft Support "What's new in Microsoft Teams", July 2026, read 2026-12-13: the shortcut dialog has a search).
  const [query, setQuery] = useState("");
  const all = [
    { key: "open", keys: `${modifier}+.`, action: t("shortcuts.open") },
    { key: "openAlt", keys: "Alt+/", action: t("shortcuts.open") },
    { key: "settings", keys: `${modifier}+,`, action: t("shortcuts.settings") },
    { key: "search", keys: `${modifier}+E`, action: t("shortcuts.search") },
    { key: "nextSection", keys: `${modifier}+F6`, action: t("shortcuts.nextSection") },
    { key: "previousSection", keys: `${modifier}+Shift+F6`, action: t("shortcuts.previousSection") },
    { key: "help", keys: inDesktopApp() ? "F1" : `${modifier}+F1`, action: t("shortcuts.help") },
    { key: "history", keys: `${modifier}+H`, action: t("shortcuts.history") },
    { key: "toast", keys: `${modifier}+Alt+T`, action: t("shortcuts.toast") },
    { key: "goto", keys: `${modifier}+G`, action: t("shortcuts.goto") },
    ...(inDesktopApp() ? [{ key: "keepOnTop", keys: `${modifier}+Shift+T`, action: t("shortcuts.keepOnTop") },
      { key: "newChatWindow", keys: `${modifier}+Shift+N`, action: t("shortcuts.newChatWindow") }] : []),
    { key: "feedback", keys: `${modifier}+Alt+Shift+R`, action: t("shortcuts.feedback") },
    { key: "diagnostics", keys: `${modifier}+Alt+Shift+1`, action: t("shortcuts.diagnostics") },
    ...railApps.map((a, i) => ({
      key: a.key,
      // In the desktop app Ctrl+<n> works as well (T-408).
      keys: inDesktopApp() ? `${modifier}+${i + 1} / ${modifier}+Shift+${i + 1}` : `${modifier}+Shift+${i + 1}`,
      action: t("shortcuts.goTo", { app: t(`nav.${a.key}`) }),
    })),
    // Where they work: in an open chat (T-044) and in a call or meeting (T-153, T-154).
    { key: "find", keys: `${modifier}+F`, action: t("shortcuts.findInChat") },
    { key: "newChat", keys: `${modifier}+N / Alt+N`, action: t("shortcuts.newChat") },
    { key: "movePinned", keys: `${modifier}+Alt+Shift+↑ ↓`, action: t("shortcuts.movePinned") },
    { key: "foldSections", keys: "Alt+Q", action: t("shortcuts.foldSections") },
    { key: "filterBox", keys: `${modifier}+Shift+F`, action: t("shortcuts.filterBox") },
    { key: "members", keys: "Alt+P", action: t("shortcuts.members") },
    { key: "paneDivider", keys: `${modifier}+Alt+Enter`, action: t("shortcuts.paneDivider") },
    { key: "paneDefault", keys: `${modifier}+Shift+Enter`, action: t("shortcuts.paneDefault") },
    { key: "popOut", keys: `${modifier}+O`, action: t("shortcuts.popOut") },
    { key: "composeExpand", keys: `${modifier}+Shift+X`, action: t("shortcuts.composeExpand") },
    { key: "composeAttach", keys: "Alt+Shift+O", action: t("shortcuts.composeAttach") },
    { key: "composeClip", keys: "Alt+Shift+E", action: t("shortcuts.composeClip") },
    { key: "composeImportant", keys: `${modifier}+Shift+I`, action: t("shortcuts.composeImportant") },
    { key: "toolbar", keys: "Alt+F10", action: t("shortcuts.toolbar") },
    { key: "fmtStrike", keys: `${modifier}+Alt+X`, action: t("shortcuts.fmtStrike") },
    { key: "fmtQuote", keys: `${modifier}+Alt+4`, action: t("shortcuts.fmtQuote") },
    { key: "fmtCode", keys: `${modifier}+Shift+C`, action: t("shortcuts.fmtCode") },
    { key: "fmtCodeBlock", keys: `${modifier}+Shift+B / ${modifier}+Alt+5`, action: t("shortcuts.fmtCodeBlock") },
    { key: "fmtHeading", keys: `${modifier}+Alt+1 2 3`, action: t("shortcuts.fmtHeading") },
    { key: "fmtParagraph", keys: `${modifier}+Alt+P`, action: t("shortcuts.fmtParagraph") },
    { key: "fmtLink", keys: `${modifier}+K`, action: t("shortcuts.fmtLink") },
    { key: "activityReadAll", keys: `${modifier}+Alt+K`, action: t("shortcuts.activityReadAll") },
    { key: "activityUnread", keys: `${modifier}+Alt+U`, action: t("shortcuts.activityUnread") },
    { key: "activityCalls", keys: `${modifier}+Alt+C`, action: t("shortcuts.activityCalls") },
    { key: "activityMentions", keys: `${modifier}+Alt+M`, action: t("shortcuts.activityMentions") },
    { key: "focusList", keys: `${modifier}+L`, action: t("shortcuts.focusList") },
    { key: "focusMessages", keys: `${modifier}+M`, action: t("shortcuts.focusMessages") },
    { key: "focusCompose", keys: `${modifier}+R`, action: t("shortcuts.focusCompose") },
    { key: "newestMessage", keys: `${modifier}+J`, action: t("shortcuts.newestMessage") },
    { key: "filterUnread", keys: `${modifier}+Alt+U`, action: t("shortcuts.filterUnread") },
    { key: "filterChats", keys: `${modifier}+Alt+C`, action: t("shortcuts.filterChats") },
    { key: "filterChannels", keys: `${modifier}+Alt+A`, action: t("shortcuts.filterChannels") },
    { key: "filterMeetings", keys: `${modifier}+Alt+B`, action: t("shortcuts.filterMeetings") },
    { key: "filterClear", keys: `${modifier}+Alt+Z`, action: t("shortcuts.filterClear") },
    { key: "chatTabs", keys: "Alt+1 … 9", action: t("shortcuts.chatTabs") },
    { key: "replyLast", keys: "Alt+Shift+R", action: t("shortcuts.replyLast") },
    { key: "reactLast", keys: `${modifier}+Alt+R`, action: t("shortcuts.reactLast") },
    { key: "markAllRead", keys: "Shift+Enter", action: t("shortcuts.markAllRead") },
    { key: "markAllReadEsc", keys: "Shift+Esc", action: t("shortcuts.markAllRead") },
    // On a message chosen with Tab or the arrows (T-327).
    { key: "msgReply", keys: "R", action: t("shortcuts.msgReply") },
    { key: "msgEdit", keys: "E", action: t("shortcuts.msgEdit") },
    { key: "msgDelete", keys: "Delete", action: t("shortcuts.msgDelete") },
    { key: "msgSave", keys: "S", action: t("shortcuts.msgSave") },
    { key: "msgForward", keys: "F", action: t("shortcuts.msgForward") },
    { key: "msgMove", keys: "↑ ↓", action: t("shortcuts.msgMove") },
    { key: "downloads", keys: `${modifier}+Alt+D`, action: t("shortcuts.downloads") },
    { key: "mic", keys: `${modifier}+Shift+M`, action: t("shortcuts.mic") },
    { key: "camera", keys: `${modifier}+Shift+O`, action: t("shortcuts.camera") },
    { key: "hand", keys: `${modifier}+Shift+K`, action: t("shortcuts.hand") },
    { key: "talk", keys: "Ctrl+Space", action: t("shortcuts.talk") },
    { key: "leave", keys: `${modifier}+Shift+H`, action: t("shortcuts.leave") },
    { key: "hands", keys: `${modifier}+Shift+L`, action: t("shortcuts.hands") },
    { key: "schedule", keys: "Alt+N / Ctrl+Shift+Q", action: t("shortcuts.schedule") },
    { key: "calendarViews", keys: "Alt+Shift+1 2 3 4", action: t("shortcuts.calendarViews") },
    { key: "calendarAgenda", keys: "Alt+Shift+5", action: t("shortcuts.calendarAgenda") },
    { key: "calendarWeekMonth", keys: "Alt+- / Alt+=", action: t("shortcuts.calendarWeekMonth") },
    { key: "calendarPeriod", keys: "Ctrl+Alt+← →", action: t("shortcuts.calendarPeriod") },
    { key: "calendarWeek", keys: "Alt+↑ ↓", action: t("shortcuts.calendarWeek") },
    { key: "calendarMonth", keys: "Alt+PageUp PageDown", action: t("shortcuts.calendarMonth") },
    { key: "calendarDays", keys: "Alt+1 … 7", action: t("shortcuts.calendarDays") },
    { key: "calendarToday", keys: "Alt+Shift+Y / Home", action: t("shortcuts.calendarToday") },
    { key: "calendarHelp", keys: "?", action: t("shortcuts.calendarHelp") },
    { key: "calendarSearch", keys: "Alt+Q", action: t("shortcuts.calendarSearch") },
    { key: "calendarPrint", keys: `${modifier}+P`, action: t("shortcuts.calendarPrint") },
    { key: "joinMeeting", keys: "Alt+Shift+J", action: t("shortcuts.joinMeeting") },
    { key: "joinMeetingCtrl", keys: `${modifier}+J`, action: t("shortcuts.joinMeeting") },
    { key: "cancelMeeting", keys: "Delete", action: t("shortcuts.cancelMeeting") },
    { key: "forwardMeeting", keys: `${modifier}+Alt+F`, action: t("shortcuts.forwardMeeting") },
    { key: "replyMeeting", keys: "Alt+R", action: t("shortcuts.replyMeeting") },
    { key: "replyAllMeeting", keys: "Ctrl+Alt+R", action: t("shortcuts.replyAllMeeting") },
    { key: "sendMeeting", keys: `${modifier}+S`, action: t("shortcuts.sendMeeting") },
    { key: "sendMeetingEnter", keys: `${modifier}+Enter`, action: t("shortcuts.sendMeeting") },
    { key: "discardMeeting", keys: "Esc", action: t("shortcuts.discardMeeting") },
    { key: "startAudio", keys: "Alt+Shift+A", action: t("shortcuts.startAudio") },
    { key: "startVideo", keys: "Alt+Shift+V", action: t("shortcuts.startVideo") },
    ...(inDesktopApp() ? [{ key: "joinFromToast", keys: `${modifier}+Shift+J`, action: t("shortcuts.joinFromToast") },
      { key: "chatFromToast", keys: `${modifier}+Shift+R`, action: t("shortcuts.chatFromToast") }] : []),
    { key: "acceptVideo", keys: inDesktopApp() ? `${modifier}+Shift+A` : "Alt+Shift+A", action: t("shortcuts.acceptVideo") },
    { key: "acceptAudio", keys: inDesktopApp() ? `${modifier}+Shift+S` : "Alt+Shift+S", action: t("shortcuts.acceptAudio") },
    { key: "decline", keys: `${modifier}+Shift+D`, action: t("shortcuts.decline") },
    { key: "speaker", keys: `${modifier}+Shift+U`, action: t("shortcuts.speaker") },
    { key: "shareBar", keys: `${modifier}+Shift+Space`, action: t("shortcuts.shareBar") },
    { key: "share", keys: `${modifier}+Shift+E`, action: t("shortcuts.share") },
    { key: "fullScreen", keys: "F11", action: t("shortcuts.fullScreen") },
    { key: "admit", keys: `${modifier}+Shift+Y`, action: t("shortcuts.admit") },
    { key: "zoomIn", keys: "Alt+Shift++", action: t("shortcuts.zoomIn") },
    { key: "zoomOut", keys: "Alt+Shift+-", action: t("shortcuts.zoomOut") },
    { key: "zoomReset", keys: "Alt+Shift+0", action: t("shortcuts.zoomReset") },
    { key: "pan", keys: "Alt+Shift+↑ ↓ ← →", action: t("shortcuts.pan") },
  ];
  const q = query.trim().toLocaleLowerCase();
  const rows = q ? all.filter((row) => row.action.toLocaleLowerCase().includes(q) || row.keys.toLocaleLowerCase().includes(q)) : all;
  return (
    <Modal open={open} onCancel={onClose} footer={null} title={t("shortcuts.title")} destroyOnHidden>
      <Input.Search allowClear aria-label={t("shortcuts.searchLabel")} placeholder={t("shortcuts.searchLabel")} value={query}
        onChange={(event) => setQuery(event.target.value)} style={{ marginBlockEnd: 8 }} />
      <Table
        locale={{ emptyText: t("shortcuts.none") }}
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
