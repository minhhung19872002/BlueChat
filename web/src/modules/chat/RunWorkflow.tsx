import { ThunderboltOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { createContext, useContext, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { workflowsApi, type Workflow } from "../../api/workflows";
import { named } from "../../layout/iconTips";
import { intoView } from "./intoView";

/** Where messages are shown: the channel (none in a chat), and how to open the dialog that makes a workflow. Null: workflows are not offered. */
export interface WorkflowPlace { channel?: { teamId: string; channelId: string }; onCreate: () => void }
export const WorkflowPlaceContext = createContext<WorkflowPlace | null>(null);

/**
 * "Run a workflow" on a message (T-914; Microsoft Support "Use Workflows from a message in Teams", read 2026-12-22: choosing the workflow
 * opens a window to review it, Submit runs it, and a new one can be made from there).
 */
export function RunWorkflow(props: RunProps) {
  const place = useContext(WorkflowPlaceContext);
  return place && <RunMenu {...props} place={place} />;
}

interface RunProps { conversationId: string; messageId: string; asText?: boolean }

function RunMenu({ conversationId, messageId, asText = false, place }: RunProps & { place: WorkflowPlace }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [chosen, setChosen] = useState<Workflow | null>(null);
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<{ text: string; failed: boolean } | null>(null);
  // One id until it succeeds: pressing Run again after a lost answer posts once.
  const runId = useRef("");
  const mine = useQuery({ queryKey: ["workflows", "all"], queryFn: workflowsApi.all, enabled: open });
  const forwards = (item: Workflow) => item.forwardConversationId !== null || item.forwardChannelId !== null;
  const list = (mine.data ?? []).filter((item) => item.start === 3 && item.enabled);
  const close = () => { setOpen(false); setChosen(null); };
  const submit = async (item: Workflow) => {
    setBusy(true);
    setNote(null);
    try {
      await workflowsApi.run(item.id, { runId: runId.current, conversationId, messageId, ...place.channel, text });
      setNote({ text: t("workflows.ran", { name: item.name }), failed: false });
      close();
    } catch (e) {
      setNote({ text: e instanceof ApiError && e.title ? e.title : t("error.generic"), failed: true });
    } finally {
      setBusy(false);
    }
  };
  return <span className="bc-remind" onKeyDown={(event) => { if (open && event.key === "Escape") { event.stopPropagation(); close(); } }}>
    <button type="button" className={asText ? undefined : "bc-chat-action"} aria-expanded={open} {...(asText ? {} : named(t("workflows.run")))}
      onClick={() => { setNote(null); if (open) close(); else setOpen(true); }}>{asText ? t("workflows.run") : <ThunderboltOutlined aria-hidden="true" />}</button>
    {open && <span ref={intoView} className="bc-remind-menu bc-run-workflow" role="group" aria-label={t("workflows.run")}>
      {chosen ? <>
        <strong>{chosen.name}</strong>
        <small>{t(forwards(chosen) ? "workflows.runForwards" : "workflows.runReplies")}</small>
        <label><span className="bc-chat-sr">{t(forwards(chosen) ? "workflows.textOptional" : "workflows.text")}</span>
          <textarea autoFocus rows={3} maxLength={4000} value={text} onChange={(event) => setText(event.target.value)} /></label>
        <button type="button" className="bc-chat-action" disabled={busy || (!forwards(chosen) && text.trim() === "")} onClick={() => void submit(chosen)}>{t("workflows.submit")}</button>
      </> : <>
        {mine.isLoading && <small>{t("app.loading")}</small>}
        {mine.isError && <small role="alert">{t("error.generic")}</small>}
        {mine.data && list.length === 0 && <small>{t("workflows.noneToRun")}</small>}
        {list.map((item) => <button key={item.id} type="button" className="bc-chat-action"
          onClick={() => { runId.current = crypto.randomUUID(); setText(item.text); setChosen(item); }}>{item.name}</button>)}
        <button type="button" className="bc-chat-action" onClick={() => { close(); place.onCreate(); }}>{t("workflows.createHere")}</button>
      </>}
    </span>}
    {note && <span className={note.failed ? "bc-composer-error" : "bc-remind-status"} role={note.failed ? "alert" : "status"}>{note.text}</span>}
  </span>;
}
