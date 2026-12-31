import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { DeskMode, deskPlace, desksApi, type Desk, type DeskReservation } from "../../api/desks";
import { useSession } from "../../store/session";
import { formatDateTime } from "../../format";
import { myWorkHours } from "../../presence/myPresence";
import { clockValue, civilDayOf, minuteOfDay, offeredStart, zonedInstant } from "./calendarDates";
import "./CalendarWorkspace.css";
import "./DeskDialog.css";

const DAY = 86_400_000;
const minutesOf = (clock: string) => { const [h, m] = clock.split(":").map(Number); return (h ?? 0) * 60 + (m ?? 0); };
const distinct = (values: (string | null)[]) => [...new Set(values.filter((value): value is string => !!value))].sort();

/**
 * Reserving a desk (T-1047; Microsoft Support "First things to know about bookable desks in Microsoft Teams", read 2026-12-31): the day and time,
 * the building and floor, then one of the desks listed and "Reserve", or a desk or pool by its name. Desks I used lately come first. My
 * reservations to come are below, to move or cancel.
 */
export function DeskDialog({ day, timeZone, onClose }: { day: Date; timeZone: string; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const settings = useSession((s) => s.settings);
  const [startsWork, stopsWork] = myWorkHours();
  const start = offeredStart(day, startsWork, timeZone);
  const [date, setDate] = useState(day.toISOString().slice(0, 10));
  const [from, setFrom] = useState(clockValue(start));
  const [to, setTo] = useState(clockValue(Math.min(24 * 60 - 1, Math.max(stopsWork, start + 60))));
  const [building, setBuilding] = useState("");
  const [floor, setFloor] = useState("");
  const [text, setText] = useState("");
  const [moving, setMoving] = useState<DeskReservation | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<string | null>(null);

  const civil = date ? new Date(`${date}T00:00:00Z`) : null;
  const span = civil && !Number.isNaN(civil.getTime()) && from && to && minutesOf(to) > minutesOf(from)
    ? { from: zonedInstant(civil, minutesOf(from), timeZone).toISOString(), to: zonedInstant(civil, minutesOf(to), timeZone).toISOString() } : null;
  const past = span !== null && Date.parse(span.to) <= Date.now();
  const desks = useQuery({ queryKey: ["desks", span?.from, span?.to, moving?.id], queryFn: () => desksApi.list(span!.from, span!.to, moving?.id), enabled: span !== null });
  // Two months back, for the desks used lately, to as far ahead as one can be reserved.
  const [around] = useState(() => ({ from: new Date(Date.now() - 60 * DAY).toISOString(), to: new Date(Date.now() + 182 * DAY).toISOString() }));
  const mine = useQuery({ queryKey: ["desk-reservations", "around"], queryFn: () => desksApi.mine(around.from, around.to) });
  const coming = (mine.data ?? []).filter((r) => Date.parse(r.endAt) > Date.now());
  const lately = new Set((mine.data ?? []).map((r) => r.deskId));

  const all = desks.data ?? [];
  const floors = distinct(all.filter((d) => !building || d.building === building).map((d) => d.floor));
  const wanted = text.trim().toLocaleLowerCase();
  const shown = all.filter((d) => (!building || d.building === building) && (!floor || d.floor === floor)
    && (!wanted || [d.name, d.section, d.features].some((value) => value?.toLocaleLowerCase().includes(wanted))));
  const open = (d: Desk) => d.mode === DeskMode.Reservable && (d.free ?? 0) > 0;
  const rank = (d: Desk) => (open(d) ? 0 : 2) + (lately.has(d.id) ? 0 : 1);
  const ordered = [...shown].sort((a, b) => rank(a) - rank(b));

  const run = async (work: Promise<unknown>, said: string) => {
    setBusy(true); setError(null); setDone(null);
    try {
      await work;
      setDone(said);
      setMoving(null);
    } catch (failure) { setError(failure instanceof Error && failure.message ? failure.message : t("error.generic")); } finally {
      setBusy(false);
      void queryClient.invalidateQueries({ queryKey: ["desks"] });
      void queryClient.invalidateQueries({ queryKey: ["desk-reservations"] });
    }
  };
  const take = (desk: Desk) => {
    if (!span) return;
    void run(moving ? desksApi.change(moving.id, desk.id, span.from, span.to) : desksApi.reserve(desk.id, span.from, span.to), t("desk.reserved", { name: desk.name }));
  };
  const move = (reservation: DeskReservation) => {
    const [begins, ends] = [new Date(reservation.startAt), new Date(reservation.endAt)];
    setMoving(reservation); setDone(null); setError(null);
    setDate(civilDayOf(begins, timeZone).toISOString().slice(0, 10));
    setFrom(clockValue(minuteOfDay(begins, timeZone)));
    setTo(clockValue(minuteOfDay(ends, timeZone)));
  };
  const state = (d: Desk) => d.mode === DeskMode.Assigned ? t("desk.assignedTo", { name: d.assignedName ?? t("desk.someone") })
    : d.mode === DeskMode.DropIn ? t("desk.dropIn") : d.mode === DeskMode.Unavailable ? t("desk.unavailable")
      : d.seats > 1 ? t("desk.seatsFree", { free: d.free ?? 0, seats: d.seats }) : t(open(d) ? "desk.free" : "desk.taken");

  return <div className="bc-meeting-dialog bc-desk-dialog" role="dialog" aria-label={t("desk.title")} onKeyDown={(e) => { if (e.key === "Escape") { e.stopPropagation(); onClose(); } }}>
    <h2>{t("desk.title")}</h2>
    {moving && <p role="status">{t("desk.changing", { name: moving.deskName })} <button type="button" onClick={() => setMoving(null)}>{t("desk.stopChanging")}</button></p>}
    <div className="bc-desk-when">
      <label>{t("desk.date")}<input type="date" value={date} onChange={(e) => setDate(e.target.value)} /></label>
      <label>{t("desk.from")}<input type="time" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
      <label>{t("desk.to")}<input type="time" value={to} onChange={(e) => setTo(e.target.value)} /></label>
    </div>
    <div className="bc-desk-when">
      <label>{t("desk.building")}<select value={building} onChange={(e) => { setBuilding(e.target.value); setFloor(""); }}>
        <option value="">{t("desk.any")}</option>{distinct(all.map((d) => d.building)).map((b) => <option key={b} value={b}>{b}</option>)}</select></label>
      <label>{t("desk.floor")}<select value={floor} onChange={(e) => setFloor(e.target.value)}>
        <option value="">{t("desk.any")}</option>{floors.map((f) => <option key={f} value={f}>{f}</option>)}</select></label>
      <label>{t("desk.search")}<input type="search" value={text} onChange={(e) => setText(e.target.value)} /></label>
    </div>
    {span === null || past ? <p role="alert">{t("desk.timeWrong")}</p> : null}
    {error && <p role="alert">{error}</p>}
    {done && <p role="status">{done}</p>}
    {desks.isLoading && <p role="status">{t("app.loading")}</p>}
    {desks.isError && <p role="alert">{t("desk.loadFailed")}</p>}
    {desks.data?.length === 0 ? <p>{t("desk.none")}</p> : desks.data && shown.length === 0 && <p>{t("desk.noMatch")}</p>}
    <ul className="bc-desk-list is-choice" aria-label={t("desk.desks")}>{ordered.map((d) => <li key={d.id}>
      <span><strong>{d.name}</strong>{deskPlace(d) && <span>{deskPlace(d)}</span>}{d.features && <span>{d.features}</span>}</span>
      <span className="bc-desk-state">{state(d)}</span>
      {open(d) && <button type="button" className="bc-primary" disabled={busy || past} aria-label={t(moving ? "desk.moveHere" : "desk.reserveNamed", { name: d.name })} onClick={() => take(d)}>
        {t(moving ? "desk.move" : "desk.reserve")}</button>}
    </li>)}</ul>
    {coming.length > 0 && <><h3>{t("desk.mine")}</h3>
      <ul className="bc-desk-list" aria-label={t("desk.mine")}>{coming.map((r) => <li key={r.id}>
        <span><strong>{r.deskName}</strong>{deskPlace(r) && <span>{deskPlace(r)}</span>}
          <span>{t("desk.span", { from: formatDateTime(new Date(r.startAt), i18n.language, settings), to: clockValue(minuteOfDay(new Date(r.endAt), timeZone)) })}</span></span>
        <button type="button" disabled={busy} aria-label={t("desk.changeNamed", { name: r.deskName })} onClick={() => move(r)}>{t("desk.change")}</button>
        <button type="button" disabled={busy} aria-label={t("desk.cancelNamed", { name: r.deskName })}
          onClick={() => { if (window.confirm(t("desk.confirmCancel", { name: r.deskName }))) void run(desksApi.cancel(r.id), t("desk.cancelled", { name: r.deskName })); }}>{t("desk.cancel")}</button>
      </li>)}</ul></>}
    <div className="bc-meeting-actions"><button type="button" onClick={onClose}>{t("desk.close")}</button></div>
  </div>;
}
