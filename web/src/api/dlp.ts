import { ApiError } from "./errors";

/** A file somebody shares breaks a policy that takes a reason (BUG-343): told per file, also inside a transfer's answer. */
export const FILE_REASON_NEEDED = "file_dlp_override_needed";

/** The refusal of a message or a file that goes with a reason. */
export const needsDlpReason = (failure: unknown): failure is ApiError =>
  failure instanceof ApiError && (failure.code === "dlp_override_needed" || failure.code === FILE_REASON_NEEDED);

/** A reason as the server takes it; null when there is none. */
export const dlpReasonOf = (answer: string | null | undefined): string | null => answer?.trim().slice(0, 500) || null;

/**
 * Sends, and when a DLP policy that allows it asks why (422 `dlp_override_needed`, T-254), asks the person and sends once more
 * with their reason; without one it stays unsent and the refusal goes on to the caller.
 */
export async function withDlpReason<T>(send: (reason?: string) => Promise<T>, ask: (title: string) => string | null | undefined): Promise<T> {
  try {
    return await send();
  } catch (failure) {
    const reason = needsDlpReason(failure) ? dlpReasonOf(ask(failure.title)) : null;
    if (!reason) throw failure;
    return send(reason);
  }
}
