import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";

/** One of the organisation's meeting themes (T-606): a colour, and whether it has a logo and a brand image. */
export interface MeetingTheme { id: string; name: string; color: string; logo: boolean; image: boolean }

/** A theme ready to show: its images as object URLs. */
export interface ShownTheme { name: string; color: string; logo: string | null; image: string | null }

/** A new theme's starting colour in the admin form (dark enough for white text). */
export const NEW_THEME_COLOR = "#1d4ed8";

export type ThemeImageKind = "logo" | "image";

async function call(method: string, path: string, body?: BodyInit, contentType = "application/octet-stream"): Promise<Response> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  Object.assign(headers, sessionHeaders());
  if (body !== undefined) headers["Content-Type"] = contentType;
  const response = await fetch(config().apiUrl + path, { method, headers, body });
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return response;
}

const data = async <T,>(response: Promise<Response>) => ((await (await response).json()) as { data: T }).data;

export const meetingThemesApi = {
  list: () => data<MeetingTheme[]>(call("GET", "/api/v1/meeting-themes")),
  create: (name: string, color: string) => data<MeetingTheme>(call("POST", "/api/v1/admin/meeting-themes", JSON.stringify({ name, color }), "application/json")),
  remove: async (id: string) => { await call("DELETE", `/api/v1/admin/meeting-themes/${id}`); },
  /** Sets the logo or brand image; no file takes it away. */
  setImage: (id: string, kind: ThemeImageKind, file: File | null) =>
    data<MeetingTheme>(call("PUT", `/api/v1/admin/meeting-themes/${id}/${kind}`, file ?? new Blob([]))),
  /** An image as an object URL (the request carries the session). */
  image: async (id: string, kind: ThemeImageKind) => URL.createObjectURL(await (await call("GET", `/api/v1/meeting-themes/${id}/${kind}`)).blob()),
  /** The theme a meeting's chat shows; null for none. */
  applied: (conversationId: string) => data<MeetingTheme | null>(call("GET", `/api/v1/chats/${conversationId}/meeting-theme`)),
};

/** The theme's colour for buttons and pressed controls (white text on it: the server keeps it dark enough). */
export const themeStyle = (theme: ShownTheme | null): Record<string, string> | undefined =>
  theme ? { "--bc-primary": theme.color, "--bc-onPrimary": "#ffffff" } : undefined;
