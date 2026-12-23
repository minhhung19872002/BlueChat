import { request } from "./client";

/** A short message from the organisation's administrators, written in BlueAdmin (P-CHAT-18). Plain text throughout. */
export interface OrganisationMessage { id: string; title: string; body: string | null; buttonText: string | null; buttonUrl: string | null; urgent: boolean; endAt: string | null }

export const organisationMessages = () => request<OrganisationMessage[]>("GET", "/api/v1/me/organisation-messages");

/** Administrators see how many people saw, used and closed a message, never who. Lost when it cannot be sent. */
export const reportOrganisationMessage = (id: string, event: "SHOWN" | "CLICKED" | "DISMISSED") =>
  request<boolean>("POST", `/api/v1/me/organisation-messages/${encodeURIComponent(id)}/events`, { event }).then(() => undefined, () => undefined);
