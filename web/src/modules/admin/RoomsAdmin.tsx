import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { meetingsApi } from "../../api/meetings";

/**
 * The organisation's meeting rooms (T-511; Exchange room mailboxes: a name, a "Capacity", grouped "by building"): people book them when
 * scheduling a meeting and see whether each is free.
 */
export function RoomsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const rooms = useQuery({ queryKey: ["admin-rooms"], queryFn: () => meetingsApi.bookableRooms() });
  const [name, setName] = useState("");
  const [building, setBuilding] = useState("");
  const [capacity, setCapacity] = useState("");
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-rooms"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  return <section className="bc-admin-section" aria-label={t("admin.rooms.title")}>
    <h2>{t("admin.rooms.title")}</h2>
    <p className="bc-admin-hint">{t("admin.rooms.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">
      {(rooms.data ?? []).map((room) => <li key={room.id}>
        <strong>{room.name}</strong>
        {[room.building, room.capacity ? t("meeting.roomCapacity", { count: room.capacity }) : null].filter(Boolean).join(" · ")}
        {canEdit ? <label className="bc-room-release">{t("admin.rooms.release")}
          <select value={room.releaseAfterMinutes ?? ""} aria-label={t("admin.rooms.releaseOf", { name: room.name })}
            onChange={(e) => void run(meetingsApi.setRoomRelease(room.id, e.target.value ? Number(e.target.value) : null)).catch(() => undefined)}>
            <option value="">{t("admin.rooms.releaseNever")}</option>
            {[...new Set([5, 10, 15, 20, 30, 45, 60, room.releaseAfterMinutes ?? 10])].sort((a, b) => a - b)
              .map((minutes) => <option key={minutes} value={minutes}>{t("admin.rooms.releaseAfter", { minutes })}</option>)}
          </select></label>
          : room.releaseAfterMinutes ? <> · {t("admin.rooms.releaseSet", { minutes: room.releaseAfterMinutes })}</> : null}
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => { if (window.confirm(t("admin.rooms.confirmDelete", { name: room.name }))) void run(meetingsApi.removeRoom(room.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {rooms.data?.length === 0 && <p>{t("admin.rooms.none")}</p>}
    {canEdit && <form className="bc-admin-form" aria-label={t("admin.rooms.add")} onSubmit={(event) => {
      event.preventDefault();
      const seats = Number(capacity);
      void run(meetingsApi.addRoom({ name: name.trim(), building: building.trim() || null, capacity: capacity && seats > 0 ? Math.round(seats) : null }))
        .then(() => { setName(""); setBuilding(""); setCapacity(""); }).catch(() => undefined);
    }}>
      <label>{t("admin.rooms.name")}<input value={name} maxLength={100} onChange={(e) => setName(e.target.value)} /></label>
      <label>{t("admin.rooms.building")}<input value={building} maxLength={100} onChange={(e) => setBuilding(e.target.value)} /></label>
      <label>{t("admin.rooms.capacity")}<input type="number" min={1} max={10000} value={capacity} onChange={(e) => setCapacity(e.target.value)} /></label>
      <button type="submit" className="bc-primary" disabled={!name.trim()}>{t("admin.rooms.add")}</button>
    </form>}
  </section>;
}
