import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { DeskMode, deskPlace, desksApi, type Desk } from "../../api/desks";
import { ApiError } from "../../api/errors";
import { PersonSearch } from "./PoliciesAdmin";

const MODES = [[DeskMode.Reservable, "reservable"], [DeskMode.DropIn, "dropIn"], [DeskMode.Assigned, "assigned"], [DeskMode.Unavailable, "unavailable"]] as const;
const EMPTY = { name: "", building: "", floor: "", section: "", features: "", seats: "1", mode: DeskMode.Reservable as number };

/**
 * The organisation's desks (T-1047; Microsoft Learn "Configure desk booking", updated 2026-08-05): a place ("Building > Floor > Section > Desk"),
 * the seats of a pool, and how each is used. The next one added keeps the place of the last.
 */
export function DesksAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const desks = useQuery({ queryKey: ["admin-desks"], queryFn: () => desksApi.list() });
  const [editing, setEditing] = useState<string | null>(null);
  const [form, setForm] = useState(EMPTY);
  const [person, setPerson] = useState<{ id: string; name: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const set = (change: Partial<typeof EMPTY>) => setForm((now) => ({ ...now, ...change }));
  const assigned = form.mode === DeskMode.Assigned;
  const run = async (work: Promise<unknown>) => {
    setError(null);
    try { await work; await queryClient.invalidateQueries({ queryKey: ["admin-desks"] }); return true; } catch (e) {
      setError(e instanceof ApiError && e.title ? e.title : t("error.generic"));
      return false;
    }
  };
  const save = async () => {
    const value = { name: form.name.trim(), building: form.building.trim() || null, floor: form.floor.trim() || null, section: form.section.trim() || null,
      features: form.features.trim() || null, mode: form.mode, assignedTo: assigned ? person?.id ?? null : null, seats: assigned ? 1 : Math.max(1, Math.round(Number(form.seats)) || 1) };
    if (!await run(editing ? desksApi.update(editing, value) : desksApi.add(value))) return;
    setForm((now) => ({ ...EMPTY, building: now.building, floor: now.floor, section: now.section }));
    setPerson(null);
    setEditing(null);
  };
  const edit = (d: Desk) => {
    setEditing(d.id);
    setForm({ name: d.name, building: d.building ?? "", floor: d.floor ?? "", section: d.section ?? "", features: d.features ?? "", seats: String(d.seats), mode: d.mode });
    setPerson(d.assignedTo ? { id: d.assignedTo, name: d.assignedName ?? "" } : null);
  };
  return <section className="bc-admin-section" aria-label={t("admin.desks.title")}>
    <h2>{t("admin.desks.title")}</h2>
    <p className="bc-admin-hint">{t("admin.desks.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">{(desks.data ?? []).map((d) => <li key={d.id}>
      <strong>{d.name}</strong>
      {[deskPlace(d), d.seats > 1 ? t("meeting.roomCapacity", { count: d.seats }) : null, d.features,
        d.mode === DeskMode.Assigned ? t("desk.assignedTo", { name: d.assignedName ?? t("desk.someone") }) : t(`admin.desks.mode.${MODES.find(([mode]) => mode === d.mode)![1]}`)]
        .filter(Boolean).join(" · ")}
      {canEdit && <span className="bc-admin-actions">
        <button type="button" aria-label={t("admin.desks.editNamed", { name: d.name })} onClick={() => edit(d)}>{t("admin.desks.edit")}</button>
        <button type="button" aria-label={t("admin.desks.deleteNamed", { name: d.name })}
          onClick={() => { if (window.confirm(t("admin.desks.confirmDelete", { name: d.name }))) void run(desksApi.remove(d.id)); }}>{t("admin.policies.delete")}</button>
      </span>}
    </li>)}</ul>
    {desks.data?.length === 0 && <p>{t("admin.desks.none")}</p>}
    {canEdit && <form className="bc-admin-form" aria-label={t(editing ? "admin.desks.edit" : "admin.desks.add")} onSubmit={(e) => { e.preventDefault(); void save(); }}>
      <label>{t("admin.desks.name")}<input value={form.name} maxLength={100} onChange={(e) => set({ name: e.target.value })} /></label>
      <label>{t("desk.building")}<input value={form.building} maxLength={100} onChange={(e) => set({ building: e.target.value })} /></label>
      <label>{t("desk.floor")}<input value={form.floor} maxLength={100} onChange={(e) => set({ floor: e.target.value })} /></label>
      <label>{t("admin.desks.section")}<input value={form.section} maxLength={100} onChange={(e) => set({ section: e.target.value })} /></label>
      <label>{t("admin.desks.features")}<input value={form.features} maxLength={300} placeholder={t("admin.desks.featuresExample")} onChange={(e) => set({ features: e.target.value })} /></label>
      <label>{t("admin.desks.use")}<select value={form.mode} onChange={(e) => set({ mode: Number(e.target.value) })}>
        {MODES.map(([mode, key]) => <option key={key} value={mode}>{t(`admin.desks.mode.${key}`)}</option>)}</select></label>
      {!assigned && <label>{t("admin.desks.seats")}<input type="number" min={1} max={1000} value={form.seats} onChange={(e) => set({ seats: e.target.value })} /></label>}
      {assigned && <><PersonSearch label={t("admin.desks.person")} onPick={(p) => setPerson({ id: p.userId, name: p.displayName })} />
        {person && <p>{t("desk.assignedTo", { name: person.name })}</p>}</>}
      <div className="bc-admin-actions">
        <button type="submit" className="bc-primary" disabled={!form.name.trim() || (assigned && !person)}>{t(editing ? "admin.desks.save" : "admin.desks.add")}</button>
        {editing && <button type="button" onClick={() => { setEditing(null); setForm(EMPTY); setPerson(null); }}>{t("admin.policies.cancel")}</button>}
      </div>
    </form>}
  </section>;
}
