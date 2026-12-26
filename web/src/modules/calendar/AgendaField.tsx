import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { meetingsApi, type Meeting } from "../../api/meetings";
import type { ChannelNote } from "../../api/types";
import { applyTicks, tickChanges } from "../chat/checklist";
import { RichEditor, type MentionItem } from "../chat/RichEditor";

/** The agenda being written: its text, and the saved notes it started from when the meeting exists already. */
interface Agenda { html: string; from: ChannelNote | null; people: MentionItem[]; copy: number }

export interface AgendaChange { agendaHtml: string; agendaVersion?: number }

/**
 * The agenda in the scheduling form (T-991, docs/00 D152; Microsoft Support "Take meeting notes in Microsoft Teams", read 2026-12-26: "Plan your
 * meeting and help attendees prepare by adding an agenda that others can see and edit."; "in Details select Add an agenda"; "Participants will
 * receive an event invitation with the meeting notes attached."). It is the meeting's shared notes. Until the form is sent it exists only here.
 */
export function useAgenda(edit: Meeting | undefined) {
  const { t } = useTranslation();
  const [agenda, setAgenda] = useState<Agenda | null>(null);
  const [clash, setClash] = useState(false);
  const [failed, setFailed] = useState(false);
  const copies = useRef(0);
  const open = async () => {
    setFailed(false);
    setClash(false);
    if (!edit) { setAgenda({ html: "", from: null, people: [], copy: copies.current++ }); return; }
    try {
      const [note, people] = await Promise.all([meetingsApi.notes(edit.id), meetingsApi.notePeople(edit.id)]);
      setAgenda({ html: note.html, from: note, people: people.map((person) => ({ id: person.userId, label: person.displayName })), copy: copies.current++ });
    } catch { setFailed(true); }
  };
  const changed = agenda !== null && agenda.html !== (agenda.from?.html ?? "");
  /** Sends the meeting with the agenda. Ticks someone made in the notes meanwhile are taken along; any other change of theirs stops it. */
  const send = async <T,>(call: (change: AgendaChange | null) => Promise<T>): Promise<T> => {
    if (!changed) return call(null);
    if (!agenda.from || !edit) return call({ agendaHtml: agenda.html });
    try {
      return await call({ agendaHtml: agenda.html, agendaVersion: agenda.from.version });
    } catch (failure) {
      if (!(failure instanceof ApiError) || failure.code !== "note_changed") throw failure;
      const now = await meetingsApi.notes(edit.id);
      const ticks = tickChanges(agenda.from.html, now.html);
      if (!ticks) { setClash(true); throw failure; }
      return call({ agendaHtml: applyTicks(agenda.html, ticks), agendaVersion: now.version });
    }
  };
  const field = (people: MentionItem[], outsiders: boolean, onSubmit: () => void) => <div className="bc-meeting-agenda" role="group" aria-label={t("meeting.agenda")}>
    {agenda === null ? <button type="button" onClick={() => void open()}>{t(edit ? "meeting.agendaEdit" : "meeting.agendaAdd")}</button> : <>
      <span>{t("meeting.agenda")}</span>
      <RichEditor key={agenda.copy} label={t("meeting.agenda")} initialHtml={agenda.from?.html ?? ""} showToolbar checklist autoFocus mentionItems={mentionable(edit, agenda.people, people)}
        onChange={(html) => setAgenda((now) => (now ? { ...now, html } : now))} onSubmit={onSubmit} />
      <p className="bc-meeting-hint">{t(edit ? "meeting.agendaEditHint" : "meeting.agendaHint")}{outsiders && ` ${t("meeting.agendaOutside")}`}</p>
      <div className="bc-meeting-actions">
        {clash && <button type="button" onClick={() => void open()}>{t("notes.reload")}</button>}
        <button type="button" onClick={() => { setAgenda(null); setClash(false); }}>{t(edit ? "meeting.agendaUndo" : "meeting.agendaRemove")}</button>
      </div>
    </>}
    {failed && <p role="alert">{t("meeting.agendaFailed")}</p>}
  </div>;
  return { changed, send, field };
}

/** Who can be named: for a meeting that exists, those the server allows and people being added now, unless it keeps its people's names to itself. */
function mentionable(edit: Meeting | undefined, allowed: MentionItem[], chosen: MentionItem[]): MentionItem[] {
  if (!edit) return chosen;
  const known = new Set(allowed.map((person) => person.id));
  const before = new Set(edit.invitees.flatMap((invitee) => (invitee.userId ? [invitee.userId] : [])));
  return [...before].some((id) => !known.has(id)) ? allowed : [...allowed, ...chosen.filter((person) => !known.has(person.id))];
}
