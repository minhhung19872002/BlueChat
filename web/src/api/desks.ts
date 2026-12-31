import { request } from "./client";

/** How a desk is used (T-1047), as the server's DeskMode. */
export const DeskMode = { Reservable: 0, DropIn: 1, Assigned: 2, Unavailable: 3 } as const;

/** A desk or a pool of several seats; `free`: the seats nobody reserved in the time asked for. */
export interface Desk {
  id: string; name: string; building: string | null; floor: string | null; section: string | null; features: string | null; mode: number;
  assignedTo: string | null; assignedName: string | null; seats: number; free: number | null;
}
export type DeskInput = Pick<Desk, "name" | "building" | "floor" | "section" | "features" | "mode" | "assignedTo" | "seats">;
export interface DeskReservation {
  id: string; deskId: string; deskName: string; building: string | null; floor: string | null; section: string | null; startAt: string; endAt: string;
}

const query = (values: Record<string, string | undefined>) => {
  const given = new URLSearchParams(Object.entries(values).filter((entry): entry is [string, string] => !!entry[1])).toString();
  return given ? `?${given}` : "";
};

export const desksApi = {
  list: (from?: string, to?: string, reservationId?: string) => request<Desk[]>("GET", `/api/v1/desks${query({ from, to, reservationId })}`),
  mine: (from: string, to: string) => request<DeskReservation[]>("GET", `/api/v1/desk-reservations${query({ from, to })}`),
  reserve: (deskId: string, startAt: string, endAt: string) => request<DeskReservation>("POST", "/api/v1/desk-reservations", { deskId, startAt, endAt }),
  change: (id: string, deskId: string, startAt: string, endAt: string) =>
    request<DeskReservation>("PUT", `/api/v1/desk-reservations/${id}`, { deskId, startAt, endAt }),
  cancel: (id: string) => request<unknown>("DELETE", `/api/v1/desk-reservations/${id}`),
  add: (desk: DeskInput) => request<Desk>("POST", "/api/v1/admin/desks", desk),
  update: (id: string, desk: DeskInput) => request<Desk>("PUT", `/api/v1/admin/desks/${id}`, desk),
  remove: (id: string) => request<unknown>("DELETE", `/api/v1/admin/desks/${id}`),
};

/** Where a desk is: building, floor and section, as far as they are known. */
export const deskPlace = (desk: Pick<Desk, "building" | "floor" | "section">) => [desk.building, desk.floor, desk.section].filter(Boolean).join(" · ");
