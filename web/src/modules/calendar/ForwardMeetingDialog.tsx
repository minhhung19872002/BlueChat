import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { meetingsApi, type Meeting } from "../../api/meetings";
import type { Person } from "../../api/types";
import { PeoplePicker } from "../chat/ChatPeople";
import "./CalendarWorkspace.css";

const search = (query: string) => api.people(query);

/**
 * Forward a meeting I was invited to (T-458; Microsoft Support "Invite people to a meeting in Microsoft Teams", read 2026-12-14):
 * "In the To field, enter who you want to forward the event or series to", "Add an optional message", then send. The people come as
 * optional invitees and the organiser is told.
 */
export function ForwardMeetingDialog({ meeting, onClose, onForwarded }: { meeting: Meeting; onClose: () => void; onForwarded: () => void }) {
  const { t } = useTranslation();
  const [people, setPeople] = useState<Person[]>([]);
  const [note, setNote] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [sending, setSending] = useState(false);
  // "forward the event or series" (T-747): an occurrence of a recurring meeting goes alone unless the whole series is chosen.
  const [series, setSeries] = useState(!meeting.occurrenceStart);
  const invited = [meeting.organizerId, ...meeting.invitees.flatMap((i) => (i.userId ? [i.userId] : []))];
  const send = async () => {
    setSending(true);
    setError(null);
    try {
      await meetingsApi.forward(meeting.id, people.map((p) => p.userId), note.trim() || null, series ? null : meeting.occurrenceStart);
      onForwarded();
      onClose();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("meeting.failed"));
      setSending(false);
    }
  };
  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={t("meeting.forwardTitle")} onKeyDown={(event) => {
      if (event.key === "Escape") { event.stopPropagation(); onClose(); }
    }}>
      <h2>{t("meeting.forwardTitle")}</h2>
      <p>{meeting.title}{meeting.recurrence && series ? ` · ${t("meeting.forwardSeries")}` : ""}</p>
      {meeting.recurrence && meeting.occurrenceStart && <fieldset className="bc-meeting-forward-scope"><legend>{t("meeting.forwardScope")}</legend>
        <label><input type="radio" name="bc-forward-scope" checked={!series} onChange={() => setSeries(false)} /> {t("meeting.forwardOccurrence")}</label>
        <label><input type="radio" name="bc-forward-scope" checked={series} onChange={() => setSeries(true)} /> {t("meeting.forwardWholeSeries")}</label>
      </fieldset>}
      <PeoplePicker search={search} chosen={people} onChange={setPeople} exclude={invited} />
      <label>{t("meeting.forwardNote")}
        <textarea value={note} maxLength={500} rows={3} onChange={(event) => setNote(event.target.value)} />
      </label>
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
        <button type="button" className="bc-primary" disabled={people.length === 0 || sending} onClick={() => void send()}>{t("meeting.forwardSend")}</button>
      </div>
    </div>
  );
}
