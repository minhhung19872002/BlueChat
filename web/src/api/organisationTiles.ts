import { request } from "./client";

/** One of the organisation's custom app tiles, set by its administrators in BlueAdmin (P-CHAT-15). */
export interface OrganisationTile { id: string; name: string; url: string; description: string | null; iconUrl: string | null }

/** The organisation's tiles; an empty list when there are none, BlueAdmin does not answer, or the person is a guest. */
export const organisationTiles = () => request<OrganisationTile[]>("GET", "/api/v1/me/organisation-tiles");
