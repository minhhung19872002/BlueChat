import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { MeetingOptions } from "../../api/meetings";
import { MAX_PERSONAL_TEMPLATES, meetingTemplatesApi, personalValues, type MeetingTemplate } from "../../api/meetingTemplates";
import "./CalendarWorkspace.css";

const KEY = ["meeting-templates"];

/**
 * "Save as template" in Meeting options (T-753; Microsoft Support "Personal meeting templates in Microsoft Teams", read 2026-12-20): a name,
 * an optional description, then Save. The meeting's options (not its sensitivity label) become a template of my own, or replace one of mine.
 */
export function SaveAsTemplate({ options }: { options: MeetingOptions }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const templates = useQuery({ queryKey: KEY, queryFn: meetingTemplatesApi.list });
  const mine = (templates.data ?? []).filter((item) => item.personal);
  const [open, setOpen] = useState(false);
  const [target, setTarget] = useState("");
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [status, setStatus] = useState<string | null>(null);
  const save = async () => {
    setStatus(null);
    try {
      const existing = mine.find((item) => item.id === target);
      if (existing) await meetingTemplatesApi.updatePersonal(existing.id, name.trim(), description.trim() || null, personalValues(options));
      else await meetingTemplatesApi.createPersonal(name.trim(), description.trim() || null, personalValues(options));
      await queryClient.invalidateQueries({ queryKey: KEY });
      setOpen(false);
      setStatus(t("meetingTemplates.saved"));
    } catch (failure) {
      setStatus(failure instanceof Error ? failure.message : t("meeting.failed"));
    }
  };
  if (!open) {
    return <>
      <button type="button" onClick={() => { setOpen(true); setTarget(""); setName(""); setDescription(""); }}>{t("meetingTemplates.saveAs")}</button>
      {status && <span role="status">{status}</span>}
    </>;
  }
  const full = !target && mine.length >= MAX_PERSONAL_TEMPLATES;
  return <fieldset className="bc-meeting-save-template">
    <legend>{t("meetingTemplates.saveAs")}</legend>
    {mine.length > 0 && <label>{t("meetingTemplates.saveTo")}
      <select value={target} onChange={(event) => {
        const chosen = mine.find((item) => item.id === event.target.value);
        setTarget(event.target.value);
        setName(chosen?.name ?? "");
        setDescription(chosen?.description ?? "");
      }}>
        <option value="">{t("meetingTemplates.newTemplate")}</option>
        {mine.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}
      </select></label>}
    <label>{t("meetingTemplates.name")}<input value={name} maxLength={64} onChange={(event) => setName(event.target.value)} /></label>
    <label>{t("meetingTemplates.description")}<input value={description} maxLength={256} onChange={(event) => setDescription(event.target.value)} /></label>
    <p className="bc-meeting-note">{t("meetingTemplates.noLabel")}</p>
    {full && <p role="alert">{t("meetingTemplates.full", { count: MAX_PERSONAL_TEMPLATES })}</p>}
    {status && <p role="alert">{status}</p>}
    <div className="bc-meeting-actions">
      <button type="button" onClick={() => setOpen(false)}>{t("meeting.cancelEdit")}</button>
      <button type="button" className="bc-primary" disabled={!name.trim() || full} onClick={() => void save()}>{t("meetingTemplates.save")}</button>
    </div>
  </fieldset>;
}

/** "Your templates" (T-753): rename or describe one of mine, or delete it ("Once a template is deleted it can't be recovered"). */
export function PersonalTemplatesDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const templates = useQuery({ queryKey: KEY, queryFn: meetingTemplatesApi.list });
  const mine = (templates.data ?? []).filter((item) => item.personal);
  const [editing, setEditing] = useState<MeetingTemplate | null>(null);
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [deleting, setDeleting] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const run = async (action: () => Promise<unknown>) => {
    setError(null);
    try { await action(); await queryClient.invalidateQueries({ queryKey: KEY }); } catch (failure) { setError(failure instanceof Error ? failure.message : t("meeting.failed")); }
  };
  return <div className="bc-meeting-dialog" role="dialog" aria-label={t("meetingTemplates.yours")}
    onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
    <h2>{t("meetingTemplates.yours")}</h2>
    <p>{t("meetingTemplates.yoursHelp")}</p>
    {templates.isSuccess && mine.length === 0 && <p>{t("meetingTemplates.none")}</p>}
    <ul className="bc-meeting-templates-mine">{mine.map((item) => <li key={item.id}>
      {editing?.id === item.id ? <>
        <label>{t("meetingTemplates.name")}<input value={name} maxLength={64} onChange={(event) => setName(event.target.value)} /></label>
        <label>{t("meetingTemplates.description")}<input value={description} maxLength={256} onChange={(event) => setDescription(event.target.value)} /></label>
        <button type="button" onClick={() => setEditing(null)}>{t("meeting.cancelEdit")}</button>
        <button type="button" className="bc-primary" disabled={!name.trim()} onClick={() => void run(async () => {
          await meetingTemplatesApi.updatePersonal(item.id, name.trim(), description.trim() || null, item.values);
          setEditing(null);
        })}>{t("meetingTemplates.apply")}</button>
      </> : <>
        <strong>{item.name}</strong>{item.description && <small> · {item.description}</small>}
        <button type="button" onClick={() => { setEditing(item); setName(item.name); setDescription(item.description ?? ""); }}
          aria-label={t("meetingTemplates.editOf", { name: item.name })}>{t("meetingTemplates.edit")}</button>
        {deleting === item.id
          ? <><span role="alert">{t("meetingTemplates.deleteConfirm")}</span>
            <button type="button" onClick={() => void run(async () => { await meetingTemplatesApi.removePersonal(item.id); setDeleting(null); })}>{t("meetingTemplates.delete")}</button>
            <button type="button" onClick={() => setDeleting(null)}>{t("meeting.cancelEdit")}</button></>
          : <button type="button" onClick={() => setDeleting(item.id)} aria-label={t("meetingTemplates.deleteOf", { name: item.name })}>{t("meetingTemplates.delete")}</button>}
      </>}
    </li>)}</ul>
    {error && <p role="alert">{error}</p>}
    <div className="bc-meeting-actions"><button type="button" onClick={onClose}>{t("meeting.done")}</button></div>
  </div>;
}
