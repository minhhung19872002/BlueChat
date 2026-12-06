import { ApiError } from "./errors";

/**
 * Sends, and when a DLP policy that allows it asks why (422 `dlp_override_needed`, T-254), asks the person and sends once more
 * with their reason; without one it stays unsent and the refusal goes on to the caller.
 */
export async function withDlpReason<T>(send: (reason?: string) => Promise<T>, ask: (title: string) => string | null | undefined): Promise<T> {
  try {
    return await send();
  } catch (failure) {
    const reason = failure instanceof ApiError && failure.code === "dlp_override_needed" ? ask(failure.title)?.trim() : null;
    if (!reason) throw failure;
    return send(reason.slice(0, 500));
  }
}
