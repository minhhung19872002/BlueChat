import { dateFormat } from "../format";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { CallResponse, CallRole, type CallInfo } from "../api/calls";
import { ApiError } from "../api/errors";
import { meetingsApi, type BreakoutState } from "../api/meetings";
import { onEvent } from "../realtime/gateway";

/**
 * Breakout rooms for those who run the meeting (T-168–T-170): create rooms (spread automatically or by hand), move people,
 * open them with an optional timer, announce to every room, close them, and go into any room or back to the main one.
 */
export function BreakoutPanel({ meetingId, call, invitees = [], inConversation = null, onSwitch, onClose, organizer = true, frame = "bc-call-chat" }: {
  meetingId: string;
  /** In the meeting: its call. Before it (T-715, from the calendar): none, and the invitees are who goes where. */
  call?: CallInfo;
  invitees?: { userId: string; displayName: string }[];
  inConversation?: string | null;
  /** Into a room, or (toMain) back to the main meeting. */
  onSwitch?: (conversationId: string, toMain: boolean) => void; onClose: () => void;
  /** The class it is drawn as: beside the call, or the opener's own dialog. */
  frame?: string;
  /** I am an organiser: I appoint breakout room managers (T-714). */
  organizer?: boolean;
}) {
  const { t, i18n } = useTranslation();
  const [state, setState] = useState<BreakoutState | null>(null);
  const [count, setCount] = useState(2);
  const [mode, setMode] = useState<"automatic" | "manual" | "choose">("automatic");
  const automatic = mode === "automatic";
  const create = (n: number) => act(meetingsApi.createBreakouts(meetingId, n, automatic, mode === "choose"));
  const [minutes, setMinutes] = useState("");
  const [text, setText] = useState("");
  const [failed, setFailed] = useState(false);
  // What a CSV file did (T-1022): how many were placed, and the addresses of nobody in the meeting.
  const [imported, setImported] = useState<{ placed: number; notInMeeting: string[] } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let live = true;
    const load = () => void meetingsApi.breakouts(meetingId).then((s) => { if (live) setState(s); }).catch(() => undefined);
    load();
    const off = onEvent((event) => {
      if (event.type === "meeting.breakout" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId) load();
    });
    window.addEventListener("bc:connected", load);
    return () => { live = false; off(); window.removeEventListener("bc:connected", load); };
  }, [meetingId]);

  const act = (promise: Promise<BreakoutState>) => { setFailed(false); setProblem(null); setImported(null); void promise.then(setState).catch(() => setFailed(true)); };
  const importCsv = async (file: File) => {
    setFailed(false); setProblem(null); setImported(null);
    try {
      const result = await meetingsApi.importBreakouts(meetingId, await file.text());
      setState(result.state);
      setImported(result);
    } catch (error) {
      setProblem(error instanceof ApiError && error.message ? error.message : t("qa.failed"));
    }
  };
  const importButton = <button type="button" onClick={() => fileInput.current?.click()}>{t("breakout.importCsv")}</button>;
  const rooms = state?.rooms ?? [];
  const open = rooms.some((r) => r.open);
  // The people of the meeting's room now; those who run it stay out of the rooms.
  const assigned = new Map(rooms.flatMap((r) => r.people.map((p) => [p.userId, r.id] as const)));
  // Those who run the rooms stay out of them: the organisers and the breakout room managers (T-714).
  const managerIds = new Set((state?.managers ?? []).map((m) => m.userId));
  // Before the meeting the invitees stand in for the people in its room (T-715).
  const participants = call?.participants ?? invitees.map((i) => ({ userId: i.userId, displayName: i.displayName, response: CallResponse.Joined, role: CallRole.Attendee }));
  const people = participants.filter((p) => p.response === CallResponse.Joined && p.role !== 0 && p.role !== 3 && !managerIds.has(p.userId));
  // Presenters an organiser may make managers (T-714: "first invite them to the meeting and make them a presenter").
  // In the meeting those who are in it, before it the invited ones (T-976).
  const presenters: { userId: string; displayName?: string | null }[] = call
    ? participants.filter((p) => p.role === CallRole.Presenter && p.response === CallResponse.Joined) : state?.presenters ?? [];
  // "Only one breakout manager can take control of breakout rooms at a time" (T-714): the others see who has it and may take it.
  const waiting = state?.manages === true && state.inControl === false;
  const time = dateFormat(i18n.language, { timeStyle: "short" });

  return (
    <aside className={`${frame} bc-call-breakouts`} aria-label={t("breakout.title")}>
      <header>
        <h2>{t("breakout.title")}</h2>
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      <div className="bc-call-breakouts-body">
        {waiting && <div className="bc-call-breakout-control" role="status">
          <span>{state?.controller ? t("breakout.inControl", { name: state.controller.displayName }) : t("breakout.organizerInControl")}</span>
          <button type="button" className="bc-primary" onClick={() => act(meetingsApi.takeBreakoutControl(meetingId))}>{t("breakout.manageRooms")}</button>
        </div>}
        {organizer && (presenters.length > 0 || managerIds.size > 0) && <fieldset className="bc-call-breakout-managers">
          <legend>{t("breakout.managers")}</legend>
          {[...new Map([...presenters.map((p) => [p.userId, p.displayName ?? ""] as const),
            ...(state?.managers ?? []).map((m) => [m.userId, m.displayName] as const)]).entries()].map(([userId, name]) =>
            <label key={userId}><input type="checkbox" checked={managerIds.has(userId)} onChange={(e) => act(meetingsApi.setBreakoutManagers(meetingId,
              e.target.checked ? [...managerIds, userId] : [...managerIds].filter((id) => id !== userId)))} />{name}</label>)}
        </fieldset>}
        <fieldset className="bc-call-breakout-run" disabled={waiting}>
        {state?.allowed === false && rooms.length === 0 && <p className="bc-call-breakout-note">{t("breakout.notAllowed")}</p>}
        {state && state.allowed !== false && rooms.length === 0 && <form onSubmit={(e) => { e.preventDefault(); create(count); }}>
          <label>{t("breakout.count")}<input type="number" min={1} max={100} value={count} onChange={(e) => setCount(Number(e.target.value) || 1)} /></label>
          <label><input type="radio" name="bc-breakout-mode" checked={mode === "automatic"} onChange={() => setMode("automatic")} />{t("breakout.automatic")}</label>
          <label><input type="radio" name="bc-breakout-mode" checked={mode === "manual"} onChange={() => setMode("manual")} />{t("breakout.manual")}</label>
          <label><input type="radio" name="bc-breakout-mode" checked={mode === "choose"} onChange={() => setMode("choose")} />{t("breakout.selfSelect")}</label>
          <button type="submit" className="bc-primary">{t("breakout.create")}</button>
          {importButton}
          <small className="bc-call-breakout-note">{t("breakout.importHelp")}</small>
        </form>}
        {rooms.length > 0 && <>
          {state?.selfSelect && <p className="bc-call-breakout-note">{t("breakout.peopleChoose")}</p>}
          {!state?.selfSelect && <label className="bc-call-breakout-automove"><input type="checkbox" checked={state?.autoMove !== false}
            onChange={(e) => act(meetingsApi.setBreakoutAutoMove(meetingId, e.target.checked))} />{t("breakout.autoMove")}</label>}
          <ul className="bc-call-breakout-rooms">
            {rooms.map((r) => (
              <li key={r.id}>
                <strong>{t("breakout.room", { name: r.name })}</strong> <small>{r.open ? t("breakout.open") : t("breakout.closed")}</small>
                {r.open && r.closesAt && <small> · {t("breakout.closesAt", { time: time.format(new Date(r.closesAt)) })}</small>}
                <span>{r.people.map((p) => p.displayName).join(", ") || t("breakout.empty")}</span>
                {r.open && onSwitch && inConversation !== r.conversationId && <button type="button" onClick={() => onSwitch?.(r.conversationId, false)}>{t("breakout.join")}</button>}
                <button type="button" aria-label={t("breakout.renameRoom", { name: r.name })} onClick={() => {
                  const name = window.prompt(t("breakout.newName"), r.name)?.trim();
                  if (name && name !== r.name) act(meetingsApi.renameBreakout(meetingId, r.id, name.slice(0, 100)));
                }}>{t("breakout.rename")}</button>
                {/* T-712: "To delete a breakout room, the room must be closed first." */}
                {!r.open && <button type="button" aria-label={t("breakout.deleteRoom", { name: r.name })}
                  onClick={() => act(meetingsApi.deleteBreakout(meetingId, r.id))}>{t("breakout.delete")}</button>}
              </li>
            ))}
          </ul>
          {rooms.length < 100 && <button type="button" onClick={() => act(meetingsApi.addBreakout(meetingId))}>{t("breakout.addRoom")}</button>}
          {state && onSwitch && inConversation !== state.mainConversationId && <button type="button" onClick={() => onSwitch(state.mainConversationId, true)}>{t("breakout.backToMain")}</button>}
          {people.length > 0 && <fieldset className="bc-call-breakout-assign">
            <legend>{t("breakout.assign")}</legend>
            {!state?.selfSelect && <div className="bc-call-breakout-shuffle">
              <button type="button" onClick={() => act(meetingsApi.shuffleBreakouts(meetingId, false))}>{t("breakout.shuffleAll")}</button>
              {people.some((p) => assigned.has(p.userId)) && people.some((p) => !assigned.has(p.userId)) && <button type="button"
                onClick={() => act(meetingsApi.shuffleBreakouts(meetingId, true))}>{t("breakout.shuffleUnassigned")}</button>}
              {importButton}
            </div>}
            {people.map((p) => (
              <label key={p.userId}>{p.displayName ?? ""}
                <select value={assigned.get(p.userId) ?? ""} onChange={(e) => act(meetingsApi.assignBreakout(meetingId, p.userId, e.target.value || null))}>
                  <option value="">{t("breakout.none")}</option>
                  {rooms.map((r) => <option key={r.id} value={r.id}>{t("breakout.room", { name: r.name })}</option>)}
                </select>
              </label>
            ))}
          </fieldset>}
          {/* Rooms open during the meeting; before it they are only set up (T-715). */}
          {!call ? <p className="bc-call-breakout-note">{t("breakout.opensInMeeting")}</p>
          : !open ? <form onSubmit={(e) => { e.preventDefault(); act(meetingsApi.openBreakouts(meetingId, minutes ? Number(minutes) : null)); }}>
            <label>{t("breakout.timer")}<input type="number" min={1} max={240} value={minutes} placeholder={t("breakout.noTimer")}
              onChange={(e) => setMinutes(e.target.value)} /></label>
            <button type="submit" className="bc-primary">{t("breakout.openRooms")}</button>
            <button type="button" onClick={() => create(rooms.length)}>{t("breakout.recreate")}</button>
          </form> : <>
            <form onSubmit={(e) => { e.preventDefault(); if (text.trim()) { act(meetingsApi.announceToBreakouts(meetingId, text.trim())); setText(""); } }}>
              <input aria-label={t("breakout.announce")} placeholder={t("breakout.announce")} value={text} maxLength={1000} onChange={(e) => setText(e.target.value)} />
              <button type="submit" disabled={!text.trim()}>{t("breakout.send")}</button>
            </form>
            <button type="button" className="bc-call-hangup" onClick={() => act(meetingsApi.closeBreakouts(meetingId))}>{t("breakout.closeRooms")}</button>
          </>}
        </>}
        </fieldset>
        <input ref={fileInput} type="file" accept=".csv,text/csv" hidden data-testid="breakout-csv"
          onChange={(e) => { const file = e.target.files?.[0]; e.target.value = ""; if (file) void importCsv(file); }} />
        {imported && <p role="status">{t("breakout.imported", { count: imported.placed })}
          {imported.notInMeeting.length > 0 && <> {t("breakout.importedUnknown", { emails: imported.notInMeeting.join(", ") })}</>}</p>}
        {problem && <p role="alert">{problem}</p>}
        {failed && <p role="alert">{t("qa.failed")}</p>}
      </div>
    </aside>
  );
}
