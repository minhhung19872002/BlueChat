import i18n from "i18next";
import { config } from "../config";
import { ApiError } from "./client";
import type { CallTicket, LobbyMessage } from "./calls";

/** Where an anonymous guest stands, as numbered by the server (T-178). */
export const GuestState = { NotStarted: 0, Lobby: 1, Admitted: 2, Denied: 3, ConsentRequired: 4, VerificationRequired: 5, CodeSent: 6, CaptchaRequired: 7 } as const;

export interface GuestJoin { pass: string; state: number; title: string; ticket: CallTicket | null;
  /** The meeting's consent message when it asks for consent first (T-495); null: BlueChat's default text. */
  consentMessage?: string | null;
  consentTitle?: string | null;
  /** In the lobby (T-732): the lobby chat sent since I arrived, with each answer (a guest has no live events). */
  lobbyMessages?: LobbyMessage[] | null;
  /** The CAPTCHA to solve when the organiser's policy asks for one (T-758), as a PNG data URL. */
  captchaImage?: string | null;
  /** When let in (T-804): offer the feedback survey once the meeting ends, unless the organisation turned it off. */
  survey?: boolean;
  /** When let in (T-1001): the meeting's chat is mine to read and write while I am in it. */
  chat?: boolean;
  /** In the lobby (T-604): how many are in the meeting and whether the organiser is, when the meeting shows it to everyone. */
  peopleIn?: number | null;
  organizerIn?: boolean | null }

/** The guest's pass for one meeting, kept for this tab only (a reload keeps their place in the lobby). */
const passKey = (code: string) => `bc.guest.${code}`;

/**
 * Joins a meeting without an account (T-178, docs/00 D47): no session cookie, the pass in its own header. Called again while
 * the guest waits; the answer says where they stand and, once let in, carries a call ticket.
 */
export async function guestJoin(code: string, name: string, passcode: string, webinarToken?: string, consent = false,
  /** The address and one-time code when the meeting asks guests to verify (T-605). */
  verify: { email?: string; emailCode?: string; captcha?: string; linkSecret?: string | null } = {}): Promise<GuestJoin> {
  const headers: Record<string, string> = { Accept: "application/json", "Content-Type": "application/json", "Accept-Language": i18n.language || "en" };
  const pass = sessionStorage.getItem(passKey(code));
  if (pass) headers["X-BC-Guest"] = pass;
  const res = await fetch(`${config().apiUrl}/api/v1/guest/meetings/${encodeURIComponent(code)}/join`, {
    method: "POST", headers, body: JSON.stringify({ ...(webinarToken ? { webinarToken } : { name, passcode }), ...(consent ? { consent } : {}),
      ...(verify.email ? { email: verify.email } : {}), ...(verify.emailCode ? { emailCode: verify.emailCode } : {}),
      ...(verify.captcha ? { captcha: verify.captcha } : {}),
      // The secret of the link that was opened (T-1000), instead of the passcode.
      ...(verify.linkSecret ? { linkSecret: verify.linkSecret } : {}),
      // A browser under automation says so (T-515): the meeting may keep it waiting apart or turn it away.
      ...(navigator.webdriver ? { automated: true } : {}) }), credentials: "omit",
  });
  const json = (await res.json().catch(() => null)) as { data?: GuestJoin; code?: string; title?: string } | null;
  if (!res.ok || !json?.data) throw new ApiError(res.status, json?.code ?? `http_${res.status}`, json?.title ?? res.statusText);
  sessionStorage.setItem(passKey(code), json.data.pass);
  return json.data;
}

/** About a minute of the guest's connection to the call (T-242), sent with their pass; a failure is only a lost sample. */
export async function guestReportQuality(code: string, callId: string, summary: import("../media/callHealth").QualitySummary): Promise<void> {
  const pass = sessionStorage.getItem(passKey(code));
  if (!pass) return;
  await fetch(`${config().apiUrl}/api/v1/guest/calls/${callId}/quality`, {
    method: "POST", headers: { "Content-Type": "application/json", "X-BC-Guest": pass }, body: JSON.stringify(summary), credentials: "omit",
  });
}


/** The guest's pass for reading something of the meeting they are in. */
export const guestHeaders = (code: string): Record<string, string> => ({ "X-BC-Guest": sessionStorage.getItem(passKey(code)) ?? "" });

/** The guest's answer to the survey when the meeting ends (T-804), sent with their pass. */
export async function guestRate(code: string, callId: string, rating: 1 | 5, comment: string | null): Promise<void> {
  const pass = sessionStorage.getItem(passKey(code));
  if (!pass) return;
  await fetch(`${config().apiUrl}/api/v1/guest/calls/${callId}/rating`, {
    method: "POST", headers: { "Content-Type": "application/json", "X-BC-Guest": pass }, body: JSON.stringify({ rating, comment }), credentials: "omit",
  });
}

/** A message of the meeting's chat as a guest sees it (T-1001): plain text, no ids of people, files by name only. */
export interface GuestChatMessage { id: string; sequence: number; senderName: string; mine: boolean; guest: boolean; text: string; files: string[];
  sentAt: string; edited: boolean; deleted: boolean }

async function guestChatCall<T>(code: string, callId: string, query: string, init: RequestInit): Promise<T> {
  const res = await fetch(`${config().apiUrl}/api/v1/guest/calls/${callId}/chat${query}`, { ...init, credentials: "omit",
    headers: { Accept: "application/json", "Content-Type": "application/json", "Accept-Language": i18n.language || "en", "X-BC-Guest": sessionStorage.getItem(passKey(code)) ?? "" } });
  const json = (await res.json().catch(() => null)) as { data?: T; code?: string; title?: string } | null;
  if (!res.ok || !json?.data) throw new ApiError(res.status, json?.code ?? `http_${res.status}`, json?.title ?? res.statusText);
  return json.data;
}

/** What is new or changed in the meeting's chat since `after` (T-1001); a guest has no live events, so their page asks. */
export const guestChat = (code: string, callId: string, after: number) =>
  guestChatCall<{ messages: GuestChatMessage[]; cursor: number }>(code, callId, `?after=${after}`, { method: "GET" });

export const guestSend = (code: string, callId: string, clientMessageId: string, text: string) =>
  guestChatCall<GuestChatMessage>(code, callId, "", { method: "POST", body: JSON.stringify({ clientMessageId, text }) });
