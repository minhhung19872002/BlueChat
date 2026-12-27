import { useCallback, useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import type { ChannelNote, UserEvent } from "../../api/types";
import { dateFormat } from "../../format";
import { onEvent } from "../../realtime/gateway";
import { ChannelNotePanel } from "../teams/ChannelNotePanel";
import type { MentionItem } from "./RichEditor";

/** Where a page of notes comes from: a meeting (T-173) or a group chat (T-1023). */
export interface NotesSource {
  load: () => Promise<ChannelNote>;
  /** Who can be mentioned (T-982). */
  people: () => Promise<{ userId: string; displayName: string }[]>;
  save: (html: string, baseVersion: number) => Promise<ChannelNote>;
  tick: (itemId: string, checked: boolean) => Promise<ChannelNote>;
  /** Someone else changed this page. */
  changed: (event: UserEvent) => boolean;
}

/** One page several people write: read, edit, tick, and reload when someone else saves. */
export function SharedNotesEditor({ source, label, canEdit, nameOf, saveOnLeave = false }: {
  source: NotesSource; label: string; canEdit: boolean; nameOf: (userId: string) => string;
  /** Text not saved yet is saved when the page is closed, unless someone else changed it meanwhile. */
  saveOnLeave?: boolean;
}) {
  const { i18n } = useTranslation();
  const [note, setNote] = useState<ChannelNote | undefined>(undefined);
  // Answers may come out of order when several items are ticked quickly: the newest version stays.
  const take = useCallback((next: ChannelNote) => { setNote((now) => (now && now.version > next.version ? now : next)); return next; }, []);
  const load = useCallback(() => void source.load().then(take).catch(() => undefined), [source, take]);
  // Read again when editing starts: someone may have been invited meanwhile.
  const [people, setPeople] = useState<MentionItem[]>([]);
  const loadPeople = useCallback(() => void source.people()
    .then((found) => setPeople(found.map((person) => ({ id: person.userId, label: person.displayName })))).catch(() => undefined), [source]);
  useEffect(loadPeople, [loadPeople]);
  useEffect(() => {
    load();
    const off = onEvent((event) => { if (source.changed(event)) load(); });
    window.addEventListener("bc:connected", load);
    return () => { off(); window.removeEventListener("bc:connected", load); };
  }, [source, load]);
  const time = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  return <ChannelNotePanel note={note} loading={note === undefined} canEdit={canEdit} editorLabel={label}
    nameOf={(id) => nameOf(id) || (people.find((person) => person.id === id)?.label ?? "")} formatTime={(iso) => time.format(new Date(iso))}
    onSave={async (html, baseVersion) => { take(await source.save(html, baseVersion)); }} onReload={load}
    onLeave={saveOnLeave ? (html, baseVersion) => void source.save(html, baseVersion).catch(() => undefined) : undefined}
    checklist={{ mentionItems: people, onEdit: loadPeople, latest: () => source.load().then(take),
      onTick: async (itemId, checked) => { take(await source.tick(itemId, checked)); } }} />;
}
