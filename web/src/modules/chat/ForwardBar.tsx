import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { ApiError } from "../../api/errors";
import type { Person } from "../../api/types";
import { useSession } from "../../store/session";
import { MAX_RECIPIENTS, PeoplePicker } from "./ChatPeople";

/** Microsoft: "You can forward up to five messages at a time" (the server enforces the same limit). */
export const MAX_FORWARD = 5;

/** Files one message carries (the server's limit). */
const MAX_FILES = 10;

/** In the list of places: people chosen by name, whether or not there is a chat with them yet (T-1012). */
const PEOPLE = "people";

const search = (query: string) => api.people(query);

export function ForwardBar({ count, targets, onSend, onCancel, label, files = 0 }: {
  count: number;
  /** In place of "n of 5 messages": what goes (one image, T-542). */
  label?: string;
  /** How many attached files go with what is chosen (T-1011). */
  files?: number;
  targets: { id: string; title: string }[];
  onSend: (targetConversationId: string, note: string) => Promise<void>;
  onCancel: () => void;
}) {
  const { t } = useTranslation();
  const [chosen, setChosen] = useState(targets[0]?.id ?? PEOPLE);
  // If the chosen chat stops being a target (the person left it), fall back to the first one still there.
  const target = chosen === PEOPLE || targets.some((item) => item.id === chosen) ? chosen : targets[0]?.id ?? PEOPLE;
  const me = useSession((state) => state.me?.userId);
  const [people, setPeople] = useState<Person[]>([]);
  // The group chat made for these people: trying again after a failure sends to it, and makes no second one.
  const made = useRef<{ key: string; id: string } | null>(null);
  const place = async () => {
    if (target !== PEOPLE) return target;
    const ids = people.map((person) => person.userId);
    if (ids.length === 1) return (await api.directConversation(ids[0]!)).id;
    const key = [...ids].sort().join(",");
    if (made.current?.key !== key) made.current = { key, id: (await api.groupConversation("", ids)).id };
    return made.current.id;
  };
  const ready = target !== PEOPLE || (people.length > 0 && people.length < MAX_RECIPIENTS);
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const send = async () => {
    setBusy(true);
    setFailed(null);
    try { await onSend(await place(), note.trim()); } catch (error) { setFailed(error instanceof ApiError && error.title ? error.title : t("chat.forwardFailed")); } finally { setBusy(false); }
  };
  return (
    <div className="bc-chat-replying bc-forward-bar" role="group" aria-label={t("chat.forward")}>
      <span>{label ?? t("chat.forwardCount", { count, max: MAX_FORWARD })}</span>
      <select aria-label={t("chat.forwardTo")} value={target} onChange={(event) => setChosen(event.target.value)}>
        {targets.map((item) => <option key={item.id} value={item.id}>{item.title}</option>)}
        <option value={PEOPLE}>{t("chat.forwardPeople")}</option>
      </select>
      {target === PEOPLE && <PeoplePicker search={search} chosen={people} onChange={setPeople} exclude={me ? [me] : []} autoFocus={chosen === PEOPLE && targets.length > 0} />}
      <input aria-label={t("chat.forwardNote")} placeholder={t("chat.forwardNote")} value={note} maxLength={2000} onChange={(event) => setNote(event.target.value)} />
      <button type="button" className="bc-chat-action" disabled={busy || count === 0 || !ready || files > MAX_FILES} onClick={() => void send()}>{t("chat.forwardSend")}</button>
      <button type="button" className="bc-chat-action" onClick={onCancel}>{t("chat.cancel")}</button>
      {files > 0 && <small className="bc-forward-files" role={files > MAX_FILES ? "alert" : undefined}>{files > MAX_FILES
        ? t("chat.forwardTooManyFiles", { max: MAX_FILES }) : t("chat.forwardFiles", { count: files })}</small>}
      {failed && <span role="alert" className="bc-composer-error">{failed}</span>}
    </div>
  );
}
